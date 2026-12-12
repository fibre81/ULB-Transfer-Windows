using ULBTransfer.Core.Models;
using System.Collections.Concurrent;

namespace ULBTransfer.Core.Services;

public enum ConflictResolution
{
    Overwrite,
    OverwriteIfNewer,
    Skip,
    KeepBoth,
}

/// <summary>
/// Transfer queue: enqueues <see cref="TransferTaskItem"/>s (copy/move, local/remote/remote-to-remote
/// via a private staging directory), runs up to
/// clamp(<see cref="AppPreferences.MaxConcurrentTransfers"/>, 1, 8) transfers in parallel,
/// preserves modification dates on local destinations, optionally verifies integrity
/// by comparing the local SHA-256 with the remote checksum, and raises
/// <see cref="TransferCompleted"/> so the UI can refresh panes. Never logs secrets.
/// </summary>
public sealed class TransferManager
{
    private const int MaxRecursionDepth = 64;

    private readonly ConnectionManager _connectionManager;
    private readonly List<TransferTaskItem> _tasks = new();
    private readonly object _tasksLock = new();
    private readonly object _pumpLock = new();
    private readonly ConcurrentDictionary<Guid, (Guid RunId, CancellationTokenSource Cts)> _activeRuns = new();
    private readonly Dictionary<Guid, DateTime?> _taskSourceDates = new();
    private int _activeCount;

    /// <summary>Raised with (endpoint, parentDirectory) after a transfer completes, so panes can refresh.</summary>
    public event Action<PaneEndpoint, string>? TransferCompleted;

    public TransferManager(ConnectionManager connectionManager)
    {
        _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
    }

    public IReadOnlyList<TransferTaskItem> Tasks
    {
        get { lock (_tasksLock) return _tasks.ToList(); }
    }

    public int ActiveTaskCount
    {
        get { lock (_tasksLock) return _tasks.Count(t => IsActive(t.Status)); }
    }

    public double OverallProgress
    {
        get
        {
            lock (_tasksLock)
            {
                var active = _tasks.Where(t => IsActive(t.Status)).ToList();
                if (active.Count == 0) return 0;
                return active.Sum(ProgressOf) / active.Count;
            }
        }
    }

    private static bool IsActive(TransferStatus status) => status is TransferStatus.Queued or TransferStatus.Running;
    private static bool IsTerminal(TransferStatus status) => status is TransferStatus.Completed or TransferStatus.Failed or TransferStatus.Cancelled;

    private static double ProgressOf(TransferTaskItem t)
    {
        if (t.Status is TransferStatus.Completed) return 1.0;
        return t.TotalBytes > 0 ? Math.Clamp((double)t.TransferredBytes / t.TotalBytes, 0, 1) : 0;
    }

    private static bool IsLocal(PaneEndpoint endpoint) => endpoint is PaneEndpoint.LocalEndpoint;

    // ------------------------------------------------------------------ enqueue

    public void Enqueue(
        IReadOnlyList<FileItem> items,
        PaneEndpoint sourceEndpoint,
        PaneEndpoint destinationEndpoint,
        string destinationDirectory,
        bool move = false,
        IReadOnlyList<FileItem>? existingDestinationItems = null,
        ConflictResolution conflictResolution = ConflictResolution.Overwrite)
    {
        var existingByName = new Dictionary<string, FileItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in existingDestinationItems ?? Array.Empty<FileItem>())
            existingByName[e.Name] = e;
        var reservedNames = new HashSet<string>(existingByName.Keys, StringComparer.OrdinalIgnoreCase);

        var toInsert = new List<TransferTaskItem>();
        foreach (var item in items)
        {
            if (!SecurityValidator.IsSafeSingleEntryName(item.Name))
            {
                ActivityLogStore.Instance.Log(LogLevel.Security, "Transfert", $"Nom de fichier non sûr refusé : {item.Name}");
                continue;
            }
            var finalName = item.Name;
            if (existingByName.TryGetValue(item.Name, out var existing))
            {
                switch (conflictResolution)
                {
                    case ConflictResolution.Skip:
                        ActivityLogStore.Instance.Log(LogLevel.Info, "Transfert", $"Ignoré (existe déjà) : {item.Name}");
                        continue;
                    case ConflictResolution.OverwriteIfNewer:
                        if (item.ModificationDate.HasValue && existing.ModificationDate.HasValue
                            && item.ModificationDate.Value <= existing.ModificationDate.Value)
                        {
                            ActivityLogStore.Instance.Log(LogLevel.Info, "Transfert", $"Ignoré (destination plus récente) : {item.Name}");
                            continue;
                        }
                        break;
                    case ConflictResolution.KeepBoth:
                        finalName = UniqueFileName(item.Name, reservedNames);
                        break;
                }
            }
            reservedNames.Add(finalName);

            string destPath = IsLocal(destinationEndpoint)
                ? Path.Combine(destinationDirectory, finalName)
                : RemotePathHelper.Joining(destinationDirectory, finalName);

            if (IsLocal(destinationEndpoint) && !PathSafety.IsDescendantPath(destPath, destinationDirectory))
            {
                ActivityLogStore.Instance.Log(LogLevel.Security, "Transfert", $"Destination hors du dossier cible refusée : {finalName}");
                continue;
            }

            // Guard: never copy/move an item onto itself or a folder into its own descendant.
            if (Equals(sourceEndpoint, destinationEndpoint))
            {
                if (IsLocal(sourceEndpoint))
                {
                    if (PathSafety.AreSameFile(item.Path, destPath)) continue;
                    if (item.IsDirectory && PathSafety.IsDescendantPath(destPath, item.Path))
                    {
                        ActivityLogStore.Instance.Log(LogLevel.Warning, "Transfert", $"Impossible de copier « {item.Name} » dans lui-même.");
                        continue;
                    }
                }
                else
                {
                    var srcNorm = RemotePathHelper.Normalize(item.Path);
                    var dstNorm = RemotePathHelper.Normalize(destPath);
                    if (srcNorm == dstNorm) continue;
                    if (item.IsDirectory && dstNorm.StartsWith(srcNorm + "/", StringComparison.Ordinal))
                    {
                        ActivityLogStore.Instance.Log(LogLevel.Warning, "Transfert", $"Impossible de copier « {item.Name} » dans un de ses sous-dossiers.");
                        continue;
                    }
                }
            }

            var kind = (IsLocal(sourceEndpoint), IsLocal(destinationEndpoint)) switch
            {
                (true, true) => move ? TransferKind.LocalMove : TransferKind.LocalCopy,
                (true, false) => TransferKind.Upload,
                (false, true) => TransferKind.Download,
                _ => TransferKind.RemoteToRemote,
            };

            var task = new TransferTaskItem
            {
                Id = Guid.NewGuid(),
                Kind = kind,
                FileName = finalName,
                IsDirectory = item.IsDirectory,
                SourceEndpoint = sourceEndpoint,
                SourcePath = item.Path,
                DestinationEndpoint = destinationEndpoint,
                DestinationPath = destPath,
                DeleteSourceAfterCopy = move,
                ResumeOnStart = false,
                TotalBytes = item.Size,
                TransferredBytes = 0,
                SpeedBytesPerSecond = 0,
                Status = new TransferStatus.Queued(),
                StartedAt = null,
                CompletedAt = null,
            };
            lock (_tasksLock)
            {
                _tasks.Insert(0, task);
                _taskSourceDates[task.Id] = item.ModificationDate;
            }
            toInsert.Add(task);
        }

        if (toInsert.Count > 0)
            PumpQueue();
    }

    /// <summary>Builds "name (2).ext", "name (3).ext", … avoiding collisions with <paramref name="existingNames"/> (case-insensitive).</summary>
    public static string UniqueFileName(string baseName, ISet<string> existingNames)
    {
        var ext = Path.GetExtension(baseName);
        var stem = ext.Length > 0 ? baseName[..^ext.Length] : baseName;
        int counter = 2;
        while (true)
        {
            var candidate = ext.Length > 0 ? $"{stem} ({counter}){ext}" : $"{stem} ({counter})";
            if (!existingNames.Contains(candidate)) return candidate;
            counter++;
        }
    }

    // ------------------------------------------------------------------ queue control

    public void Cancel(Guid taskId)
    {
        if (_activeRuns.TryGetValue(taskId, out var run))
            run.Cts.Cancel();
        lock (_tasksLock)
        {
            var idx = _tasks.FindIndex(t => t.Id == taskId);
            if (idx >= 0 && !IsTerminal(_tasks[idx].Status))
            {
                _tasks[idx].Status = new TransferStatus.Cancelled();
                _tasks[idx].CompletedAt = DateTime.UtcNow;
                ActivityLogStore.Instance.Log(LogLevel.Warning, "Transfert", $"Annulé : {_tasks[idx].FileName}");
            }
        }
    }

    public void Retry(Guid taskId, bool resume = false)
    {
        lock (_tasksLock)
        {
            var idx = _tasks.FindIndex(t => t.Id == taskId);
            if (idx < 0) return;
            if (_activeRuns.TryGetValue(taskId, out var run))
                run.Cts.Cancel();
            _tasks[idx].Status = new TransferStatus.Queued();
            _tasks[idx].ResumeOnStart = resume;
            if (!resume) _tasks[idx].TransferredBytes = 0;
            _tasks[idx].SpeedBytesPerSecond = 0;
            _tasks[idx].StartedAt = null;
            _tasks[idx].CompletedAt = null;
            ActivityLogStore.Instance.Log(LogLevel.Info, "Transfert", $"{(resume ? "Reprise" : "Relance")} : {_tasks[idx].FileName}");
        }
        PumpQueue();
    }

    public void ClearFinished()
    {
        lock (_tasksLock)
        {
            _tasks.RemoveAll(t => IsTerminal(t.Status));
            foreach (var id in _taskSourceDates.Keys.ToList())
            {
                if (_tasks.All(t => t.Id != id)) _taskSourceDates.Remove(id);
            }
        }
    }

    private void PumpQueue()
    {
        lock (_pumpLock)
        {
            int maxConcurrent = Math.Clamp(AppPreferences.Load().MaxConcurrentTransfers, 1, 8);
            while (_activeCount < maxConcurrent)
            {
                TransferTaskItem? next = null;
                lock (_tasksLock)
                {
                    int idx = _tasks.FindLastIndex(t => t.Status is TransferStatus.Queued);
                    if (idx < 0) break;
                    next = _tasks[idx];
                    next.Status = new TransferStatus.Running();
                    next.StartedAt = DateTime.UtcNow;
                }
                _activeCount++;

                var runId = Guid.NewGuid();
                var cts = new CancellationTokenSource();
                _activeRuns[next.Id] = (runId, cts);
                var snapshot = next;
                _ = Task.Run(() => ExecuteAsync(snapshot, runId, cts));
            }
        }
    }

    private bool IsCurrentRun(Guid taskId, Guid runId) =>
        _activeRuns.TryGetValue(taskId, out var run) && run.RunId == runId;

    // ------------------------------------------------------------------ execution

    private async Task ExecuteAsync(TransferTaskItem task, Guid runId, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            IFileBackend sourceBackend;
            IFileBackend destBackend;
            try
            {
                sourceBackend = await _connectionManager.EnsureBackendAsync(task.SourceEndpoint, ct: ct).ConfigureAwait(false);
                destBackend = await _connectionManager.EnsureBackendAsync(task.DestinationEndpoint, ct: ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                MarkFailed(task.Id, runId, "Connexion inactive : " + ex.Message);
                return;
            }

            var startTime = DateTime.UtcNow;
            DateTime? sourceDate;
            lock (_tasksLock) _taskSourceDates.TryGetValue(task.Id, out sourceDate);

            var throttle = new ProgressThrottle();
            var progress = new Progress<TransferProgress>(p =>
            {
                if (!throttle.ShouldEmit(p.Transferred, p.Total)) return;
                var elapsed = Math.Max(0.05, (DateTime.UtcNow - startTime).TotalSeconds);
                var speed = p.Transferred / elapsed;
                UpdateProgress(task.Id, runId, p.Transferred, p.Total, speed);
            });

            try
            {
                // Fast path: local move (handles cross-volume moves without blocking the UI thread).
                if (task.Kind == TransferKind.LocalMove)
                {
                    await Task.Run(() =>
                    {
                        if (File.Exists(task.DestinationPath))
                        {
                            if (PathSafety.AreSameFile(task.SourcePath, task.DestinationPath)) return;
                            File.Delete(task.DestinationPath);
                        }
                        else if (Directory.Exists(task.DestinationPath))
                        {
                            Directory.Delete(task.DestinationPath, recursive: true);
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(task.DestinationPath)!);
                        File.Move(task.SourcePath, task.DestinationPath);
                    }, ct).ConfigureAwait(false);
                    MarkCompleted(task, runId);
                    return;
                }

                await TransferRecursivelyAsync(
                    sourceBackend, task.SourcePath, task.IsDirectory, task.TotalBytes,
                    destBackend, task.DestinationPath, task.ResumeOnStart, 0,
                    ct, progress, sourceDate).ConfigureAwait(false);

                if (task.DeleteSourceAfterCopy && !ct.IsCancellationRequested)
                    await sourceBackend.DeleteItemAsync(task.SourcePath, task.IsDirectory, ct).ConfigureAwait(false);

                MarkCompleted(task, runId);
            }
            catch (OperationCanceledException)
            {
                MarkCancelled(task.Id, runId);
            }
            catch (BackendException be) when (be.Kind == BackendErrorKind.Cancelled)
            {
                MarkCancelled(task.Id, runId);
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) MarkCancelled(task.Id, runId);
                else MarkFailed(task.Id, runId, ex.Message);
            }
        }
        finally
        {
            if (IsCurrentRun(task.Id, runId))
                _activeRuns.TryRemove(task.Id, out _);
            Interlocked.Decrement(ref _activeCount);
            cts.Dispose();
            PumpQueue();
        }
    }

    private async Task TransferRecursivelyAsync(
        IFileBackend sourceBackend, string sourcePath, bool isDirectory, long expectedSize,
        IFileBackend destBackend, string destPath, bool resume, int depth,
        CancellationToken ct, IProgress<TransferProgress> progress, DateTime? sourceModificationDate)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > MaxRecursionDepth)
            throw BackendException.OperationFailed("Profondeur maximale de récursion atteinte (lien symbolique circulaire suspecté).");

        if (isDirectory)
        {
            // Tolerate directory-already-exists errors when merging folders.
            try
            {
                await destBackend.CreateDirectoryAsync(destPath, ct).ConfigureAwait(false);
            }
            catch
            {
                // Rethrow only when the directory is truly inaccessible; if it already
                // exists (listing succeeds), the create error is tolerated.
                if (!await CanList(destBackend, destPath, ct).ConfigureAwait(false))
                    throw;
            }

            var children = await sourceBackend.ListDirectoryAsync(sourcePath, ct).ConfigureAwait(false);
            int totalChildren = Math.Max(1, children.Count);
            for (int i = 0; i < children.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var child = children[i];
                if (child.IsSymlink && child.IsDirectory) continue; // never follow directory symlinks
                if (!SecurityValidator.IsSafeSingleEntryName(child.Name))
                {
                    ActivityLogStore.Instance.Log(LogLevel.Security, "Transfert", $"Entrée ignorée (nom non sûr) : {child.Name}");
                    continue;
                }

                string childDest = IsLocal(destBackend.Endpoint)
                    ? Path.Combine(destPath, child.Name)
                    : RemotePathHelper.Joining(destPath, child.Name);

                if (IsLocal(destBackend.Endpoint) && !PathSafety.IsDescendantPath(childDest, destPath))
                {
                    ActivityLogStore.Instance.Log(LogLevel.Security, "Transfert", $"Entrée ignorée (traversée de chemin) : {child.Name}");
                    continue;
                }

                var childProgress = new Progress<TransferProgress>(p => progress.Report(new TransferProgress(i + 1, totalChildren)));
                await TransferRecursivelyAsync(
                    sourceBackend, child.Path, child.IsDirectory, child.Size,
                    destBackend, childDest, resume, depth + 1,
                    ct, childProgress, child.ModificationDate).ConfigureAwait(false);
            }
            return;
        }

        // Single file.
        bool sourceLocal = IsLocal(sourceBackend.Endpoint);
        bool destLocal = IsLocal(destBackend.Endpoint);
        switch (sourceLocal, destLocal)
        {
            case (true, true):
                await destBackend.UploadFileAsync(sourcePath, destPath, resume, sourceModificationDate, ct, progress).ConfigureAwait(false);
                PreserveLocalModificationDate(destPath, sourceModificationDate);
                break;
            case (true, false):
                await destBackend.UploadFileAsync(sourcePath, destPath, resume, sourceModificationDate, ct, progress).ConfigureAwait(false);
                await VerifyTransferIntegrityAsync(sourcePath, destBackend, destPath, "envoi", ct).ConfigureAwait(false);
                break;
            case (false, true):
                await sourceBackend.DownloadFileAsync(sourcePath, destPath, expectedSize, resume, sourceModificationDate, ct, progress).ConfigureAwait(false);
                // Mark-of-the-Web posé avant la restauration de la date pour préserver le mtime.
                Quarantine.MarkOfTheWeb(destPath);
                PreserveLocalModificationDate(destPath, sourceModificationDate);
                await VerifyTransferIntegrityAsync(destPath, sourceBackend, sourcePath, "téléchargement", ct).ConfigureAwait(false);
                break;
            case (false, false):
                {
                    // Server-to-server: stage through a private temp directory (%TEMP% is per-user on Windows).
                    var stageDir = Path.Combine(Path.GetTempPath(), "ulb-stage-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(stageDir);
                    AclHelper.RestrictToCurrentUser(stageDir, isDirectory: true);
                    try
                    {
                        var tempFile = Path.Combine(stageDir, "payload");
                        var downloadProgress = new Progress<TransferProgress>(p =>
                            progress.Report(new TransferProgress(p.Transferred / 2, Math.Max(1, p.Total))));
                        await sourceBackend.DownloadFileAsync(sourcePath, tempFile, expectedSize, false, null, ct, downloadProgress).ConfigureAwait(false);

                        var uploadProgress = new Progress<TransferProgress>(p =>
                        {
                            var half = Math.Max(1, p.Total) / 2;
                            progress.Report(new TransferProgress(half + p.Transferred / 2, Math.Max(1, p.Total)));
                        });
                        await destBackend.UploadFileAsync(tempFile, destPath, false, sourceModificationDate, ct, uploadProgress).ConfigureAwait(false);

                        await VerifyTransferIntegrityAsync(tempFile, destBackend, destPath, "envoi", ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        try { Directory.Delete(stageDir, recursive: true); } catch { /* best effort */ }
                    }
                    break;
                }
        }
    }

    private static async Task<bool> CanList(IFileBackend backend, string path, CancellationToken ct)
    {
        try
        {
            await backend.ListDirectoryAsync(path, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void PreserveLocalModificationDate(string localPath, DateTime? date)
    {
        if (!AppPreferences.Load().PreserveModificationDates || !date.HasValue) return;
        try { File.SetLastWriteTimeUtc(localPath, date.Value.ToUniversalTime()); } catch { /* best effort */ }
    }

    /// <summary>
    /// When <see cref="AppPreferences.VerifyTransfers"/> is enabled, compares the local SHA-256
    /// with the checksum reported by the remote backend. A mismatch fails the task with
    /// "vérification d'intégrité échouée". Backends that cannot provide a remote checksum
    /// (WebDAV) are skipped.
    /// </summary>
    private static async Task VerifyTransferIntegrityAsync(string localPath, IFileBackend remoteBackend, string remotePath, string direction, CancellationToken ct)
    {
        if (!AppPreferences.Load().VerifyTransfers) return;
        var remoteHash = await remoteBackend.GetRemoteChecksumAsync(remotePath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(remoteHash)) return;

        var local = await ChecksumService.ComputeAsync(localPath).ConfigureAwait(false);
        if (ChecksumService.MatchesExpected(remoteHash, local) == null)
        {
            if (direction == "téléchargement")
            {
                // Supprime le fichier téléchargé corrompu/altéré pour éviter qu'il ne soit ouvert.
                try { if (File.Exists(localPath)) File.Delete(localPath); } catch { /* best effort */ }
            }
            ActivityLogStore.Instance.Log(LogLevel.Error, "Transfert",
                $"Vérification d'intégrité échouée ({direction}) : {Path.GetFileName(localPath)} — empreinte distante {remoteHash} ≠ empreinte locale.");
            throw BackendException.TransferFailed($"vérification d'intégrité échouée ({direction}) pour {Path.GetFileName(localPath)}");
        }
        ActivityLogStore.Instance.Log(LogLevel.Info, "Transfert", $"Intégrité vérifiée ({direction}) : {Path.GetFileName(localPath)}");
    }

    // ------------------------------------------------------------------ status updates

    private void UpdateProgress(Guid taskId, Guid runId, long transferred, long total, double speed)
    {
        if (!IsCurrentRun(taskId, runId)) return;
        lock (_tasksLock)
        {
            var idx = _tasks.FindIndex(t => t.Id == taskId);
            if (idx < 0) return;
            _tasks[idx].TransferredBytes = transferred;
            if (total > 0) _tasks[idx].TotalBytes = total;
            _tasks[idx].SpeedBytesPerSecond = speed;
        }
    }

    private void MarkCompleted(TransferTaskItem task, Guid runId)
    {
        if (!IsCurrentRun(task.Id, runId)) return;
        lock (_tasksLock)
        {
            var idx = _tasks.FindIndex(t => t.Id == task.Id);
            if (idx < 0) return;
            _tasks[idx].Status = new TransferStatus.Completed();
            _tasks[idx].TransferredBytes = Math.Max(_tasks[idx].TotalBytes, _tasks[idx].TransferredBytes);
            _tasks[idx].CompletedAt = DateTime.UtcNow;
            ActivityLogStore.Instance.Log(LogLevel.Success, "Transfert", $"Terminé : {_tasks[idx].FileName} → {task.DestinationEndpoint.DisplayName}");
        }

        var destParent = IsLocal(task.DestinationEndpoint)
            ? Path.GetDirectoryName(task.DestinationPath) ?? task.DestinationPath
            : RemotePathHelper.Parent(task.DestinationPath);
        TransferCompleted?.Invoke(task.DestinationEndpoint, destParent);

        if (task.DeleteSourceAfterCopy || task.Kind == TransferKind.LocalMove)
        {
            var srcParent = IsLocal(task.SourceEndpoint)
                ? Path.GetDirectoryName(task.SourcePath) ?? task.SourcePath
                : RemotePathHelper.Parent(task.SourcePath);
            TransferCompleted?.Invoke(task.SourceEndpoint, srcParent);
        }
    }

    private void MarkFailed(Guid taskId, Guid runId, string message)
    {
        if (!IsCurrentRun(taskId, runId)) return;
        lock (_tasksLock)
        {
            var idx = _tasks.FindIndex(t => t.Id == taskId);
            if (idx < 0) return;
            _tasks[idx].Status = new TransferStatus.Failed(message);
            _tasks[idx].CompletedAt = DateTime.UtcNow;
            ActivityLogStore.Instance.Log(LogLevel.Error, "Transfert", $"Échec ({_tasks[idx].FileName}) : {message}");
        }
    }

    private void MarkCancelled(Guid taskId, Guid runId)
    {
        if (!IsCurrentRun(taskId, runId)) return;
        lock (_tasksLock)
        {
            var idx = _tasks.FindIndex(t => t.Id == taskId);
            if (idx < 0) return;
            _tasks[idx].Status = new TransferStatus.Cancelled();
            _tasks[idx].CompletedAt = DateTime.UtcNow;
        }
    }

    /// <summary>Throttles progress pushes to ~10 per second so fast local transfers don't flood the UI.</summary>
    private sealed class ProgressThrottle
    {
        private readonly object _gate = new();
        private long _lastPushTicks;

        public bool ShouldEmit(long transferred, long total)
        {
            if (transferred == 0 || (total > 0 && transferred >= total)) return true;
            lock (_gate)
            {
                var now = DateTime.UtcNow.Ticks;
                if (now - _lastPushTicks >= (long)(0.09 * TimeSpan.TicksPerSecond))
                {
                    _lastPushTicks = now;
                    return true;
                }
                return false;
            }
        }
    }
}

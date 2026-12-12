using ULBTransfer.Core.Models;
using System.Security.Cryptography;

namespace ULBTransfer.Core.Services;

public sealed class RemoteEditSession
{
    public Guid Id { get; init; }
    public string FileName { get; init; } = "";
    public string RemotePath { get; init; } = "";
    public PaneEndpoint Endpoint { get; init; } = PaneEndpoint.Local;
    public string LocalPath { get; init; } = "";
    public string LastHash { get; set; } = "";
    public DateTime? LastModifiedDate { get; set; }
    public long LastFileSize { get; set; }
    public DateTime? LastSavedAt { get; set; }
    public bool IsUploading { get; set; }
    public int UploadCount { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// Remote file editing: downloads the remote file into a private staging directory
/// (%TEMP%\\ulb-edit-&lt;guid&gt;, per-user on Windows), flags it with Mark of the Web
/// before opening, watches it with a <see cref="FileSystemWatcher"/> (plus a slow poll
/// as a fallback) and re-uploads it automatically whenever its content hash changes.
/// </summary>
public sealed class RemoteEditManager : IDisposable
{
    private readonly ConnectionManager _connectionManager;
    private readonly string _stagingDir;
    private readonly List<RemoteEditSession> _sessions = new();
    private readonly object _lock = new();
    private readonly FileSystemWatcher? _watcher;
    private readonly System.Threading.Timer _pollTimer;
    private readonly HashSet<string> _startingKeys = new();
    private int _polling;

    /// <summary>Raised with (endpoint, parentDirectory, fileName) after an automatic re-upload.</summary>
    public event Action<PaneEndpoint, string, string>? FileUploaded;

    public RemoteEditManager(ConnectionManager connectionManager)
    {
        _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
        _stagingDir = Path.Combine(Path.GetTempPath(), "ulb-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_stagingDir);
        AclHelper.RestrictToCurrentUser(_stagingDir, isDirectory: true);

        _watcher = new FileSystemWatcher(_stagingDir)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            IncludeSubdirectories = true,
            EnableRaisingEvents = true,
        };
        _watcher.Changed += (_, _) => SchedulePoll();
        _watcher.Created += (_, _) => SchedulePoll();
        _watcher.Renamed += (_, _) => SchedulePoll();

        _pollTimer = new System.Threading.Timer(_ => SchedulePoll(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public IReadOnlyList<RemoteEditSession> Sessions
    {
        get { lock (_lock) return _sessions.ToList(); }
    }

    public async Task<RemoteEditSession> StartEditingAsync(FileItem item, PaneEndpoint endpoint, CancellationToken ct = default)
    {
        if (endpoint is not PaneEndpoint.RemoteEndpoint)
            throw BackendException.OperationFailed("L'édition distante ne concerne que les fichiers distants.");
        if (item.IsDirectory)
            throw BackendException.OperationFailed("Impossible d'éditer un dossier.");
        if (!SecurityValidator.IsSafeSingleEntryName(item.Name))
            throw BackendException.OperationFailed($"Nom de fichier non sûr : {item.Name}");

        lock (_lock)
        {
            var existing = _sessions.FirstOrDefault(s => s.Endpoint.Equals(endpoint) && s.RemotePath == item.Path);
            if (existing != null) return existing;
        }

        var backend = await _connectionManager.EnsureBackendAsync(endpoint, ct: ct).ConfigureAwait(false);

        var startKey = KeyOf(endpoint, item.Path);
        lock (_lock)
        {
            if (_startingKeys.Contains(startKey)) throw BackendException.OperationFailed("Téléchargement déjà en cours.");
            _startingKeys.Add(startKey);
        }
        try
        {
            var sessionId = Guid.NewGuid();
            var sessionDir = Path.Combine(_stagingDir, sessionId.ToString("N")[..8]);
            Directory.CreateDirectory(sessionDir);
            AclHelper.RestrictToCurrentUser(sessionDir, isDirectory: true);
            var localPath = Path.Combine(sessionDir, item.Name);
            if (!PathSafety.IsDescendantPath(localPath, sessionDir))
                throw BackendException.OperationFailed($"Chemin local non sûr : {item.Name}");

            await backend.DownloadFileAsync(item.Path, localPath, item.Size, false, null, ct, null).ConfigureAwait(false);

            // Remote content is untrusted: Mark of the Web before the file is opened.
            Quarantine.MarkOfTheWeb(localPath);

            var info = new FileInfo(localPath);
            var hash = await ComputeStreamingSha256Async(localPath, ct).ConfigureAwait(false) ?? "";

            var session = new RemoteEditSession
            {
                Id = sessionId,
                FileName = item.Name,
                RemotePath = item.Path,
                Endpoint = endpoint,
                LocalPath = localPath,
                LastHash = hash,
                LastModifiedDate = info.LastWriteTimeUtc,
                LastFileSize = info.Length,
                LastSavedAt = null,
                IsUploading = false,
                UploadCount = 0,
                LastError = null,
            };
            lock (_lock) _sessions.Add(session);
            ActivityLogStore.Instance.Log(LogLevel.Info, "Édition", $"Édition distante démarrée pour « {item.Name} » (renvoi automatique activé).");
            return session;
        }
        finally
        {
            lock (_lock) _startingKeys.Remove(startKey);
        }
    }

    public void StopSession(Guid sessionId)
    {
        RemoteEditSession? removed = null;
        lock (_lock)
        {
            var idx = _sessions.FindIndex(s => s.Id == sessionId);
            if (idx >= 0)
            {
                removed = _sessions[idx];
                _sessions.RemoveAt(idx);
            }
        }
        if (removed != null)
        {
            try { Directory.Delete(Path.GetDirectoryName(removed.LocalPath)!, recursive: true); } catch { /* best effort */ }
        }
    }

    public void CleanupAll()
    {
        lock (_lock) _sessions.Clear();
        try { if (Directory.Exists(_stagingDir)) Directory.Delete(_stagingDir, recursive: true); } catch { /* best effort */ }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _pollTimer.Dispose();
        CleanupAll();
    }

    private static string KeyOf(PaneEndpoint endpoint, string remotePath) =>
        endpoint is PaneEndpoint.RemoteEndpoint r
            ? r.Profile.Id.ToString("N") + ":" + remotePath
            : "local:" + remotePath;

    private void SchedulePoll()
    {
        if (Interlocked.CompareExchange(ref _polling, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(400).ConfigureAwait(false); } catch { /* best effort */ }
            try { await PollEditedFilesAsync().ConfigureAwait(false); }
            catch { /* a failing poll must never kill the watcher */ }
            finally { Interlocked.Exchange(ref _polling, 0); }
        });
    }

    private async Task PollEditedFilesAsync()
    {
        List<RemoteEditSession> snapshot;
        lock (_lock) snapshot = _sessions.ToList();

        foreach (var session in snapshot)
        {
            RemoteEditSession current;
            lock (_lock)
            {
                var idx = _sessions.FindIndex(s => s.Id == session.Id);
                if (idx < 0) continue;
                current = _sessions[idx];
                if (current.IsUploading) continue;
            }
            if (!File.Exists(current.LocalPath)) continue;

            var info = new FileInfo(current.LocalPath);
            // Cheap metadata pre-check before hashing.
            if (info.LastWriteTimeUtc == current.LastModifiedDate && info.Length == current.LastFileSize)
                continue;

            var newHash = await ComputeStreamingSha256Async(current.LocalPath, CancellationToken.None).ConfigureAwait(false);
            if (newHash == null) continue;

            lock (_lock)
            {
                var idx = _sessions.FindIndex(s => s.Id == session.Id);
                if (idx < 0) continue;
                if (newHash == _sessions[idx].LastHash)
                {
                    _sessions[idx].LastModifiedDate = info.LastWriteTimeUtc;
                    _sessions[idx].LastFileSize = info.Length;
                    continue;
                }
                _sessions[idx].IsUploading = true;
                _sessions[idx].LastError = null;
            }

            try
            {
                var backend = await _connectionManager.EnsureBackendAsync(current.Endpoint).ConfigureAwait(false);
                var sourceDate = File.GetLastWriteTimeUtc(current.LocalPath);
                await backend.UploadFileAsync(current.LocalPath, current.RemotePath, false, sourceDate, CancellationToken.None, null).ConfigureAwait(false);

                lock (_lock)
                {
                    var idx = _sessions.FindIndex(s => s.Id == session.Id);
                    if (idx >= 0)
                    {
                        _sessions[idx].LastHash = newHash;
                        _sessions[idx].LastModifiedDate = info.LastWriteTimeUtc;
                        _sessions[idx].LastFileSize = info.Length;
                        _sessions[idx].LastSavedAt = DateTime.UtcNow;
                        _sessions[idx].UploadCount++;
                        _sessions[idx].IsUploading = false;
                    }
                }
                ActivityLogStore.Instance.Log(LogLevel.Success, "Édition", $"Sauvegarde renvoyée automatiquement : {current.RemotePath}");
                FileUploaded?.Invoke(current.Endpoint, RemotePathHelper.Parent(current.RemotePath), current.FileName);
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    var idx = _sessions.FindIndex(s => s.Id == session.Id);
                    if (idx >= 0)
                    {
                        _sessions[idx].IsUploading = false;
                        _sessions[idx].LastError = ex.Message;
                    }
                }
                ActivityLogStore.Instance.Log(LogLevel.Error, "Édition", $"Échec du renvoi de {current.FileName} : {ex.Message}");
            }
        }
    }

    private static async Task<string?> ComputeStreamingSha256Async(string path, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }
}

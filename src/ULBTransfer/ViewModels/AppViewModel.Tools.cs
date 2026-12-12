using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ULBTransfer.ViewModels;

/// <summary>Power tools: folder sync, recursive search, diff, checksums, git,
/// multi-rename, archives. Calls into the Core services (FolderSyncService,
/// RecursiveSearchService, FileDiffService, ChecksumService, GitService,
/// MultiRenameEngine, ArchiveService).</summary>
public partial class AppViewModel
{
    // ---------- Folder sync ----------

    public async Task OpenFolderSyncAsync()
    {
        try
        {
            var left = (Endpoint: ActiveTab.Endpoint, Path: ActiveTab.CurrentPath);
            var right = (Endpoint: InactiveTab.Endpoint, Path: InactiveTab.CurrentPath);
            var leftBackend = await ConnectionManager.EnsureBackendAsync(left.Endpoint);
            var rightBackend = await ConnectionManager.EnsureBackendAsync(right.Endpoint);
            var plan = await FolderSyncService.ComputeRecursivePlanAsync(
                leftBackend, left.Path, rightBackend, right.Path, SyncDirection.LtrMirror);
            _syncPlan = plan;
            _syncLeft = left;
            _syncRight = right;
            SyncRows = new ObservableCollection<SyncRow>(plan.Select(ToSyncRow));
            ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.FolderSync;
        }
        catch (Exception error)
        {
            Toast(L.Fmt("Toast.SyncFailed", error.Message), ToastKind.Error);
        }
    }

    private static SyncRow ToSyncRow(SyncPlanAction action)
    {
        var kindText = action.Kind switch
        {
            SyncActionKind.CopyLeftToRight => L.Get("Sync.CopyLeftToRight"),
            SyncActionKind.CopyRightToLeft => L.Get("Sync.CopyRightToLeft"),
            SyncActionKind.DeleteOnRight => L.Get("Sync.DeleteRight"),
            SyncActionKind.UpdateLeftToRight => L.Get("Sync.CopyLeftToRight"),
            SyncActionKind.UpdateRightToLeft => L.Get("Sync.CopyRightToLeft"),
            _ => action.Kind.ToString(),
        };
        var item = action.LeftItem ?? action.RightItem;
        return new SyncRow
        {
            RelativePath = action.RelativePath,
            KindText = kindText,
            SizeText = item is null ? "" : Format.Bytes(item.Size),
            IsIncluded = action.IsIncluded,
        };
    }

    /// <summary>Applies the checked sync rows: copies/moves via the transfer queue,
    /// deletions directly through the backends.</summary>
    public async Task ApplySyncPlanAsync()
    {
        var leftBackend = await ConnectionManager.EnsureBackendAsync(_syncLeft.Endpoint);
        var rightBackend = await ConnectionManager.EnsureBackendAsync(_syncRight.Endpoint);
        var rowByPath = SyncRows.ToDictionary(r => r.RelativePath);
        var copiesLeftToRight = new Dictionary<string, List<FileItem>>(StringComparer.Ordinal);
        var copiesRightToLeft = new Dictionary<string, List<FileItem>>(StringComparer.Ordinal);
        var deletions = new List<(IFileBackend Backend, FileItem Item)>();

        static void AddToGroup(Dictionary<string, List<FileItem>> groups, string relDir, FileItem item)
        {
            if (!groups.TryGetValue(relDir, out var list))
            {
                list = new List<FileItem>();
                groups[relDir] = list;
            }
            list.Add(item);
        }

        static string ResolveSubDir(PaneEndpoint endpoint, string rootPath, string relDir)
        {
            if (string.IsNullOrEmpty(relDir)) return rootPath;
            var result = rootPath;
            foreach (var part in relDir.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!SecurityValidator.IsSafeSingleEntryName(part))
                    throw new ArgumentException($"Sous-dossier non sûr : {part}");
                result = Paths.Combine(endpoint, result, part);
            }
            if (!Paths.IsRemote(endpoint) && !PathSafety.IsDescendantPath(result, rootPath))
                throw new ArgumentException($"Sous-dossier hors de la cible : {relDir}");
            return result;
        }

        for (var i = 0; i < _syncPlan.Count; i++)
        {
            var action = _syncPlan[i];
            if (!rowByPath[action.RelativePath].IsIncluded) continue;
            switch (action.Kind)
            {
                case SyncActionKind.CopyLeftToRight when action.LeftItem is not null:
                case SyncActionKind.UpdateLeftToRight when action.LeftItem is not null:
                    AddToGroup(copiesLeftToRight, action.DestinationParentRelativeDir, action.LeftItem);
                    break;
                case SyncActionKind.CopyRightToLeft when action.RightItem is not null:
                case SyncActionKind.UpdateRightToLeft when action.RightItem is not null:
                    AddToGroup(copiesRightToLeft, action.DestinationParentRelativeDir, action.RightItem);
                    break;
                case SyncActionKind.DeleteOnRight when action.RightItem is not null:
                    deletions.Add((rightBackend, action.RightItem));
                    break;
            }
        }

        foreach (var (relDir, items) in copiesLeftToRight)
        {
            var destDir = ResolveSubDir(_syncRight.Endpoint, _syncRight.Path, relDir);
            TransferManager.Enqueue(items, _syncLeft.Endpoint, _syncRight.Endpoint,
                destDir, move: false, Array.Empty<FileItem>(), ConflictResolution.Overwrite);
        }
        foreach (var (relDir, items) in copiesRightToLeft)
        {
            var destDir = ResolveSubDir(_syncLeft.Endpoint, _syncLeft.Path, relDir);
            TransferManager.Enqueue(items, _syncRight.Endpoint, _syncLeft.Endpoint,
                destDir, move: false, Array.Empty<FileItem>(), ConflictResolution.Overwrite);
        }

        var failures = 0;
        foreach (var (backend, item) in deletions)
        {
            try { await backend.DeleteItemAsync(item.Path, item.IsDirectory); }
            catch { failures++; }
        }
        if (failures > 0)
            Toast(L.Fmt("Toast.SyncDeleteFailures", failures), ToastKind.Warning);

        ShowTransferQueue = true;
        ActiveSheet = null;
        await Task.WhenAll(ActiveTab.ReloadAsync(), InactiveTab.ReloadAsync());
    }

    // ---------- Recursive search ----------

    public async Task RunSearchAsync(string query, bool useRegex, bool includeHidden, bool includeDirectories)
    {
        if (_searchTab is null) return;
        SearchResults.Clear();
        SearchStatus = L.Get("Search.Running");
        try
        {
            var backend = await ConnectionManager.EnsureBackendAsync(_searchTab.Endpoint);
            var criteria = new SearchCriteria
            {
                Query = query,
                UseRegex = useRegex,
                IncludeHidden = includeHidden,
                IncludeDirectories = includeDirectories,
                MaxDepth = 10,
                MaxResults = 500,
            };
            var count = await RecursiveSearchService.SearchAsync(backend, _searchTab.CurrentPath, criteria,
                result => _dispatcher.TryEnqueue(() =>
                {
                    if (SearchResults.Count >= criteria.MaxResults) return;
                    SearchResults.Add(new SearchResultRow
                    {
                        Name = result.Item.Name,
                        Path = Paths.Combine(_searchTab.Endpoint, result.ParentDirectory, result.Item.Name),
                        Endpoint = _searchTab.Endpoint,
                        Size = result.Item.Size,
                        IsDirectory = result.Item.IsDirectory,
                    });
                }));
            SearchStatus = L.Fmt("Search.Done", count);
        }
        catch (Exception error)
        {
            SearchStatus = L.Fmt("Search.Failed", error.Message);
        }
    }

    /// <summary>Navigates the searched pane to the result's folder and selects the item.</summary>
    public async Task RevealSearchResultAsync(SearchResultRow? row)
    {
        if (row is null || _searchTab is null) return;
        var parent = Paths.Parent(row.Endpoint, row.Path) ?? _searchTab.CurrentPath;
        _searchTab.Navigate(parent);
        await Task.Delay(400); // let the listing land
        var match = _searchTab.Items.FirstOrDefault(i => i.Path == row.Path);
        if (match is not null)
        {
            _searchTab.SelectedIDs.Clear();
            _searchTab.SelectedIDs.Add(match.Id);
            _searchTab.OnSelectionChanged();
        }
        ActiveSheet = null;
    }

    // ---------- File diff ----------

    public async Task CompareSelectedLeftAndRightAsync()
    {
        var left = LeftPane.ActiveTab.SelectedItems.FirstOrDefault();
        var right = RightPane.ActiveTab.SelectedItems.FirstOrDefault();
        if (left is null || right is null || left.IsDirectory || right.IsDirectory)
        {
            Toast(L.Get("Toast.DiffNeedsTwoFiles"), ToastKind.Warning);
            return;
        }
        try
        {
            var leftText = await ReadTextForDiffAsync(left, LeftPane.ActiveTab.Endpoint);
            var rightText = await ReadTextForDiffAsync(right, RightPane.ActiveTab.Endpoint);
            var result = FileDiffService.ComputeDiff(leftText, left.Name, rightText, right.Name);
            DiffRows = new ObservableCollection<DiffRow>(result.Lines.Select(line => new DiffRow
            {
                Text = line.Text,
                LineNumbers = $"{line.LeftLineNumber?.ToString() ?? " "} / {line.RightLineNumber?.ToString() ?? " "}",
                Kind = line.Kind switch
                {
                    DiffLineKind.Added => "added",
                    DiffLineKind.Removed => "removed",
                    _ => "context",
                },
            }));
            DiffSummary = result.IsIdentical
                ? L.Get("Diff.Identical")
                : L.Fmt("Diff.Summary", result.RemovedCount, result.AddedCount);
            ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.FileDiff;
        }
        catch (Exception error)
        {
            Toast(L.Fmt("Toast.DiffFailed", error.Message), ToastKind.Error);
        }
    }

    private async Task<string> ReadTextForDiffAsync(FileItem item, PaneEndpoint endpoint)
    {
        const int MaxDiffChars = 5_000_000;
        if (!Paths.IsRemote(endpoint))
            return await ReadTextCappedAsync(item.Path, MaxDiffChars);
        if (!SecurityValidator.IsSafeSingleEntryName(item.Name))
            throw new ArgumentException($"Nom de fichier non sûr : {item.Name}");
        var cacheDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"ulb-diff-{Guid.NewGuid():N}"));
        AclHelper.RestrictToCurrentUser(cacheDir.FullName, isDirectory: true);
        try
        {
            var local = Path.Combine(cacheDir.FullName, item.Name);
            if (!PathSafety.IsDescendantPath(local, cacheDir.FullName))
                throw new ArgumentException($"Chemin non sûr : {item.Name}");
            var backend = await ConnectionManager.EnsureBackendAsync(endpoint);
            await backend.DownloadFileAsync(item.Path, local, item.Size, resume: false, remoteModificationDate: null, ct: CancellationToken.None);
            Quarantine.MarkOfTheWeb(local);
            return await ReadTextCappedAsync(local, MaxDiffChars);
        }
        finally
        {
            try { Directory.Delete(cacheDir.FullName, recursive: true); } catch { /* best effort */ }
        }
    }

    // ---------- Checksums ----------

    public async Task OpenChecksumsAsync()
    {
        var items = ActiveTab.SelectedItems.ToList();
        if (items.Count == 0) { Toast(L.Get("Toast.NoSelection"), ToastKind.Warning); return; }
        ChecksumRows.Clear();
        ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.Checksums;
        foreach (var item in items)
        {
            var row = new ChecksumRow { Name = item.Name, Path = item.Path, IsRemote = Paths.IsRemote(ActiveTab.Endpoint) };
            ChecksumRows.Add(row);
            _ = ComputeChecksumRowAsync(item, ActiveTab.Endpoint, row);
        }
    }

    private async Task ComputeChecksumRowAsync(FileItem item, PaneEndpoint endpoint, ChecksumRow row)
    {
        string? tempDirToClean = null;
        try
        {
            string localPath;
            string? remoteChecksum = null;
            if (!Paths.IsRemote(endpoint))
            {
                localPath = item.Path;
            }
            else
            {
                if (!SecurityValidator.IsSafeSingleEntryName(item.Name))
                    throw new ArgumentException($"Nom de fichier non sûr : {item.Name}");
                var backend = await ConnectionManager.EnsureBackendAsync(endpoint);
                remoteChecksum = await backend.GetRemoteChecksumAsync(item.Path);
                var cacheDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"ulb-sum-{Guid.NewGuid():N}"));
                tempDirToClean = cacheDir.FullName;
                AclHelper.RestrictToCurrentUser(cacheDir.FullName, isDirectory: true);
                localPath = Path.Combine(cacheDir.FullName, item.Name);
                if (!PathSafety.IsDescendantPath(localPath, cacheDir.FullName))
                    throw new ArgumentException($"Chemin non sûr : {item.Name}");
                await backend.DownloadFileAsync(item.Path, localPath, item.Size, resume: false, remoteModificationDate: null, ct: CancellationToken.None);
                Quarantine.MarkOfTheWeb(localPath);
            }
            var sums = await ChecksumService.ComputeAsync(localPath);
            _dispatcher.TryEnqueue(() =>
            {
                row.Md5 = sums.Md5;
                row.Sha1 = sums.Sha1;
                row.Sha256 = sums.Sha256;
                row.Sha512 = sums.Sha512;
                row.ByteCount = sums.ByteCount;
                row.RemoteChecksum = remoteChecksum ?? "";
                row.MatchText = string.IsNullOrEmpty(remoteChecksum)
                    ? L.Get("Checksums.NoRemote")
                    : string.Equals(remoteChecksum, sums.Sha256, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(remoteChecksum, sums.Sha1, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(remoteChecksum, sums.Md5, StringComparison.OrdinalIgnoreCase)
                        ? L.Get("Checksums.Match")
                        : L.Get("Checksums.Mismatch");
            });
        }
        catch (Exception error)
        {
            _dispatcher.TryEnqueue(() => row.MatchText = L.Fmt("Checksums.Error", error.Message));
        }
        finally
        {
            if (tempDirToClean is not null)
            {
                try { Directory.Delete(tempDirToClean, recursive: true); } catch { /* best effort */ }
            }
        }
    }

    // ---------- Git panel ----------

    public async Task OpenGitPanelAsync()
    {
        var tab = ActiveTab;
        if (Paths.IsRemote(tab.Endpoint))
        {
            Toast(L.Get("Toast.GitLocalOnly"), ToastKind.Warning);
            return;
        }
        GitState = new GitPanelState { Message = L.Get("Git.Loading") };
        ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.GitPanel;
        await RefreshGitPanelAsync(tab.CurrentPath);
    }

    public async Task RefreshGitPanelAsync(string? path = null)
    {
        var directory = path ?? ActiveTab.CurrentPath;
        try
        {
            var summary = await GitService.QuickSummaryAsync(directory);
            if (summary is null)
            {
                GitState.IsRepo = false;
                GitState.Message = L.Get("Git.NotARepo");
                return;
            }
            GitState.IsRepo = true;
            GitState.Branch = summary.Branch;
            GitState.DirtyCount = summary.ChangedCount;
            GitState.Message = L.Fmt("Git.Summary", summary.RepoRoot, summary.Branch, summary.ChangedCount);
        }
        catch (Exception error)
        {
            GitState.Message = L.Fmt("Git.Failed", error.Message);
        }
    }

    // ---------- Multi-rename ----------

    public async Task OpenMultiRenameAsync()
    {
        var items = ActiveTab.SelectedItems.ToList();
        if (items.Count == 0) { Toast(L.Get("Toast.NoSelection"), ToastKind.Warning); return; }
        var existingNames = new HashSet<string>(
            ActiveTab.Items.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
        MultiRenameOptions = new MultiRenameOptions();
        await RefreshMultiRenamePreviewAsync(items, existingNames);
        ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.MultiRename;
    }

    public async Task RefreshMultiRenamePreviewAsync(IReadOnlyList<FileItem>? items = null, HashSet<string>? existingNames = null)
    {
        items ??= ActiveTab.SelectedItems.ToList();
        existingNames ??= new HashSet<string>(ActiveTab.Items.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
        var result = MultiRenameEngine.PreviewDetailed(items, MultiRenameOptions, existingNames);
        MultiRenameRows = new ObservableCollection<MultiRenameRow>(result.Rows.Select(r => new MultiRenameRow
        {
            OriginalName = r.Item.Name,
            NewName = r.ProposedName + (string.IsNullOrEmpty(r.ValidationError) ? "" : $"  (!!) {r.ValidationError}"),
        }));
    }

    /// <summary>Applies the preview: renames each item to its proposed name.</summary>
    public async Task ApplyMultiRenameAsync()
    {
        var tab = ActiveTab;
        var backend = await ConnectionManager.EnsureBackendAsync(tab.Endpoint);
        var items = tab.SelectedItems.ToList();
        var result = MultiRenameEngine.PreviewDetailed(items, MultiRenameOptions,
            new HashSet<string>(tab.Items.Select(i => i.Name), StringComparer.OrdinalIgnoreCase));
        var failures = 0;
        foreach (var row in result.Rows)
        {
            if (!string.IsNullOrEmpty(row.ValidationError) || row.ProposedName == row.Item.Name) continue;
            try
            {
                var parent = Paths.Parent(tab.Endpoint, row.Item.Path) ?? tab.CurrentPath;
                await backend.RenameItemAsync(row.Item.Path, Paths.Combine(tab.Endpoint, parent, row.ProposedName));
            }
            catch { failures++; }
        }
        if (failures > 0) Toast(L.Fmt("Toast.RenameFailures", failures), ToastKind.Warning);
        ActiveSheet = null;
        await tab.ReloadAsync();
    }

    // ---------- Archives ----------

    public async Task LoadArchiveEntriesAsync(FileItem archive)
    {
        ArchiveEntries.Clear();
        try
        {
            var entries = await ArchiveService.ListEntriesAsync(archive.Path);
            foreach (var entry in entries)
            {
                ArchiveEntries.Add(new ArchiveEntryRow
                {
                    Name = entry.Path + (entry.IsDirectory ? "/" : "") + (entry.IsUnsafe ? $"  (!!) {entry.UnsafeReason}" : ""),
                    IsDirectory = entry.IsDirectory,
                });
            }
        }
        catch (Exception error)
        {
            Toast(L.Fmt("Toast.ArchiveFailed", error.Message), ToastKind.Error);
        }
    }

    /// <summary>Extracts the archive into the opposite pane when local, else next to the archive.</summary>
    public async Task ExtractArchiveAsync()
    {
        if (ArchiveTarget is null) return;
        try
        {
            var destination = InactiveTab.Endpoint is PaneEndpoint.LocalEndpoint && Directory.Exists(InactiveTab.CurrentPath)
                ? InactiveTab.CurrentPath
                : Path.GetDirectoryName(ArchiveTarget.Path) ?? Path.GetTempPath();
            await ArchiveService.ExtractSafelyAsync(ArchiveTarget.Path, destination);
            Toast(L.Fmt("Toast.ArchiveExtracted", destination), ToastKind.Success);
            ActiveSheet = null;
            await Task.WhenAll(ActiveTab.ReloadAsync(), InactiveTab.ReloadAsync());
        }
        catch (Exception error)
        {
            Toast(L.Fmt("Toast.ArchiveFailed", error.Message), ToastKind.Error);
        }
    }

    /// <summary>Compresses the selected local files into an archive in the opposite pane.</summary>
    public async Task CompressSelectedAsync(string format)
    {
        var tab = ActiveTab;
        if (Paths.IsRemote(tab.Endpoint))
        {
            Toast(L.Get("Toast.CompressLocalOnly"), ToastKind.Warning);
            return;
        }
        var items = tab.SelectedItems.ToList();
        if (items.Count == 0) return;
        var formatEnum = format == "tar.gz" ? ArchiveFormat.TarGz : ArchiveFormat.Zip;
        var extension = formatEnum == ArchiveFormat.Zip ? ".zip" : ".tar.gz";
        var baseName = items.Count == 1 ? Path.GetFileNameWithoutExtension(items[0].Name) : Path.GetFileName(tab.CurrentPath.TrimEnd(Path.DirectorySeparatorChar)) ?? "archive";
        var destination = InactiveTab.Endpoint is PaneEndpoint.LocalEndpoint && Directory.Exists(InactiveTab.CurrentPath)
            ? Path.Combine(InactiveTab.CurrentPath, baseName + extension)
            : Path.Combine(tab.CurrentPath, baseName + extension);
        try
        {
            await ArchiveService.CompressAsync(items, destination, formatEnum);
            Toast(L.Fmt("Toast.ArchiveCreated", destination), ToastKind.Success);
            await Task.WhenAll(tab.ReloadAsync(), InactiveTab.ReloadAsync());
        }
        catch (Exception error)
        {
            Toast(L.Fmt("Toast.ArchiveFailed", error.Message), ToastKind.Error);
        }
    }
}

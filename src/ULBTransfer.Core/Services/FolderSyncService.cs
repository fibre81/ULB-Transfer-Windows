using ULBTransfer.Core.Models;
namespace ULBTransfer.Core.Services;

public enum SyncDirection
{
    LtrUpdate,
    LtrMirror,
    RtlUpdate,
    Bidirectional,
}

public enum SyncActionKind
{
    CopyLeftToRight,
    UpdateLeftToRight,
    CopyRightToLeft,
    UpdateRightToLeft,
    DeleteOnRight,
    TypeConflict,
}

public sealed record SyncPlanAction(
    string RelativePath,
    SyncActionKind Kind,
    FileItem? LeftItem,
    FileItem? RightItem,
    string DestinationParentRelativeDir = "",
    bool IsIncluded = true)
{
    public bool IsDirectory => LeftItem?.IsDirectory ?? RightItem?.IsDirectory ?? false;
}

/// <summary>
/// Folder synchronization planner. <see cref="ComputePlan"/> compares one directory level;
/// <see cref="ComputeRecursivePlanAsync"/> walks both backends down shared subdirectories
/// (maxDepth 12, symlinked directories skipped to avoid cycles).
/// </summary>
public static class FolderSyncService
{
    public static readonly string[] DefaultExclusions = { ".DS_Store", ".git", "node_modules", "Thumbs.db" };

    public static List<SyncPlanAction> ComputePlan(
        IReadOnlyList<FileItem> leftItems,
        IReadOnlyList<FileItem> rightItems,
        SyncDirection direction,
        IReadOnlyList<string>? exclusions = null,
        string relativePrefix = "")
    {
        var excluded = new HashSet<string>(
            (exclusions ?? DefaultExclusions).Select(e => e.Trim()).Where(e => e.Length > 0),
            StringComparer.Ordinal);

        var leftMap = new Dictionary<string, FileItem>(StringComparer.Ordinal);
        foreach (var l in leftItems) if (!excluded.Contains(l.Name)) leftMap[l.Name] = l;
        var rightMap = new Dictionary<string, FileItem>(StringComparer.Ordinal);
        foreach (var r in rightItems) if (!excluded.Contains(r.Name)) rightMap[r.Name] = r;

        var allNames = leftMap.Keys.Union(rightMap.Keys)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var actions = new List<SyncPlanAction>();
        foreach (var name in allNames)
        {
            leftMap.TryGetValue(name, out var l);
            rightMap.TryGetValue(name, out var r);
            var relPath = relativePrefix.Length == 0 ? name : relativePrefix + "/" + name;

            if (l != null && r != null && l.IsDirectory != r.IsDirectory)
            {
                actions.Add(new SyncPlanAction(relPath, SyncActionKind.TypeConflict, l, r, relativePrefix, IsIncluded: false));
                continue;
            }

            switch (direction)
            {
                case SyncDirection.LtrUpdate:
                    if (l != null && r == null)
                        actions.Add(new SyncPlanAction(relPath, SyncActionKind.CopyLeftToRight, l, null, relativePrefix));
                    else if (l != null && r != null && IsDifferent(l, r, requireNewer: true))
                        actions.Add(new SyncPlanAction(relPath, SyncActionKind.UpdateLeftToRight, l, r, relativePrefix));
                    break;

                case SyncDirection.LtrMirror:
                    if (l != null && r == null)
                        actions.Add(new SyncPlanAction(relPath, SyncActionKind.CopyLeftToRight, l, null, relativePrefix));
                    else if (l != null && r != null && IsDifferent(l, r, requireNewer: false))
                        actions.Add(new SyncPlanAction(relPath, SyncActionKind.UpdateLeftToRight, l, r, relativePrefix));
                    else if (l == null && r != null)
                        actions.Add(new SyncPlanAction(relPath, SyncActionKind.DeleteOnRight, null, r, relativePrefix));
                    break;

                case SyncDirection.RtlUpdate:
                    if (r != null && l == null)
                        actions.Add(new SyncPlanAction(relPath, SyncActionKind.CopyRightToLeft, null, r, relativePrefix));
                    else if (l != null && r != null && IsDifferent(r, l, requireNewer: true))
                        actions.Add(new SyncPlanAction(relPath, SyncActionKind.UpdateRightToLeft, l, r, relativePrefix));
                    break;

                case SyncDirection.Bidirectional:
                    if (l != null && r == null)
                        actions.Add(new SyncPlanAction(relPath, SyncActionKind.CopyLeftToRight, l, null, relativePrefix));
                    else if (l == null && r != null)
                        actions.Add(new SyncPlanAction(relPath, SyncActionKind.CopyRightToLeft, null, r, relativePrefix));
                    else if (l != null && r != null && !l.IsDirectory && !r.IsDirectory)
                    {
                        var ld = l.ModificationDate ?? DateTime.MinValue;
                        var rd = r.ModificationDate ?? DateTime.MinValue;
                        if (Math.Abs((ld - rd).TotalSeconds) > 2.0)
                        {
                            actions.Add(ld > rd
                                ? new SyncPlanAction(relPath, SyncActionKind.UpdateLeftToRight, l, r, relativePrefix)
                                : new SyncPlanAction(relPath, SyncActionKind.UpdateRightToLeft, l, r, relativePrefix));
                        }
                        else if (l.Size != r.Size)
                        {
                            actions.Add(new SyncPlanAction(relPath, SyncActionKind.UpdateLeftToRight, l, r, relativePrefix));
                        }
                    }
                    break;
            }
        }
        return actions;
    }

    public static async Task<List<SyncPlanAction>> ComputeRecursivePlanAsync(
        IFileBackend leftBackend,
        string leftRoot,
        IFileBackend rightBackend,
        string rightRoot,
        SyncDirection direction,
        IReadOnlyList<string>? exclusions = null,
        int maxDepth = 12,
        CancellationToken ct = default)
    {
        return await WalkPairAsync(leftBackend, leftRoot, rightBackend, rightRoot, direction, exclusions ?? DefaultExclusions, "", 0, maxDepth, ct).ConfigureAwait(false);
    }

    private static async Task<List<SyncPlanAction>> WalkPairAsync(
        IFileBackend leftBackend, string leftDir,
        IFileBackend rightBackend, string rightDir,
        SyncDirection direction, IReadOnlyList<string> exclusions,
        string relativePrefix, int depth, int maxDepth, CancellationToken ct)
    {
        if (depth > maxDepth) return new List<SyncPlanAction>();
        ct.ThrowIfCancellationRequested();

        var leftTask = leftBackend.ListDirectoryAsync(leftDir, ct);
        var rightTask = rightBackend.ListDirectoryAsync(rightDir, ct);
        var leftItems = await leftTask.ConfigureAwait(false);
        var rightItems = await rightTask.ConfigureAwait(false);

        var actions = ComputePlan(leftItems, rightItems, direction, exclusions, relativePrefix);

        var excluded = new HashSet<string>(exclusions.Select(e => e.Trim()).Where(e => e.Length > 0), StringComparer.Ordinal);
        var leftDirs = leftItems.Where(i => i.IsDirectory && !i.IsSymlink && !excluded.Contains(i.Name))
            .GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var rightDirs = rightItems.Where(i => i.IsDirectory && !i.IsSymlink && !excluded.Contains(i.Name))
            .GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var sharedDirs = leftDirs.Keys.Intersect(rightDirs.Keys)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var dirName in sharedDirs)
        {
            var subPrefix = relativePrefix.Length == 0 ? dirName : relativePrefix + "/" + dirName;
            var subActions = await WalkPairAsync(
                leftBackend, leftDirs[dirName].Path,
                rightBackend, rightDirs[dirName].Path,
                direction, exclusions, subPrefix, depth + 1, maxDepth, ct).ConfigureAwait(false);
            actions.AddRange(subActions);
        }
        return actions;
    }

    private static bool IsDifferent(FileItem source, FileItem target, bool requireNewer)
    {
        if (source.IsDirectory || target.IsDirectory) return false;
        var sd = source.ModificationDate ?? DateTime.MinValue;
        var td = target.ModificationDate ?? DateTime.MinValue;
        if (requireNewer)
        {
            if ((sd - td).TotalSeconds > 2.0) return true;
            return source.Size != target.Size && sd >= td;
        }
        if (source.Size != target.Size) return true;
        return Math.Abs((sd - td).TotalSeconds) > 2.0;
    }
}

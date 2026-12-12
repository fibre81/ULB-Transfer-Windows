using ULBTransfer.Core.Models;
using System.Text.RegularExpressions;

namespace ULBTransfer.Core.Services;

public sealed class SearchCriteria
{
    public string Query { get; set; } = "";
    public bool UseRegex { get; set; }
    public bool IncludeHidden { get; set; }
    public bool IncludeDirectories { get; set; } = true;
    public long? MinSizeBytes { get; set; }
    public long? MaxSizeBytes { get; set; }
    public int MaxDepth { get; set; } = 8;
    public int MaxResults { get; set; } = 300;
}

public sealed record SearchResultItem(FileItem Item, string ParentDirectory)
{
    public string Id => Item.Id;
}

/// <summary>
/// Recursive search over any <see cref="IFileBackend"/>: name query (substring or .NET
/// regex, case-insensitive), hidden filter, size range, depth and result caps.
/// Directory symlinks are never followed.
/// </summary>
public static class RecursiveSearchService
{
    public static async Task<int> SearchAsync(
        IFileBackend backend,
        string rootPath,
        SearchCriteria criteria,
        Action<SearchResultItem> onMatch,
        CancellationToken ct = default)
    {
        Regex? regex = null;
        if (criteria.UseRegex && criteria.Query.Trim().Length > 0)
        {
            try { regex = new Regex(criteria.Query, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)); }
            catch { regex = null; }
        }

        int found = 0;

        bool Matches(FileItem item)
        {
            if (!criteria.IncludeHidden && item.IsHidden) return false;
            if (item.IsDirectory && !criteria.IncludeDirectories) return false;
            if (!item.IsDirectory)
            {
                if (criteria.MinSizeBytes.HasValue && item.Size < criteria.MinSizeBytes.Value) return false;
                if (criteria.MaxSizeBytes.HasValue && item.Size > criteria.MaxSizeBytes.Value) return false;
            }
            var q = criteria.Query.Trim();
            if (q.Length == 0) return true;
            if (criteria.UseRegex)
                return regex != null && regex.IsMatch(item.Name);
            return item.Name.Contains(q, StringComparison.OrdinalIgnoreCase);
        }

        async Task WalkAsync(string dir, int depth)
        {
            if (ct.IsCancellationRequested || depth > criteria.MaxDepth || found >= criteria.MaxResults) return;
            IReadOnlyList<FileItem> items;
            try
            {
                items = await backend.ListDirectoryAsync(dir, ct).ConfigureAwait(false);
            }
            catch
            {
                return; // unreadable directory: skip
            }

            foreach (var item in items)
            {
                if (ct.IsCancellationRequested || found >= criteria.MaxResults) return;
                if (!criteria.IncludeHidden && item.IsHidden) continue;

                if (Matches(item))
                {
                    found++;
                    onMatch(new SearchResultItem(item, dir));
                }

                if (item.IsDirectory && !item.IsSymlink && depth < criteria.MaxDepth)
                    await WalkAsync(item.Path, depth + 1).ConfigureAwait(false);
            }
        }

        await WalkAsync(rootPath, 0).ConfigureAwait(false);
        return found;
    }
}

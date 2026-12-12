using ULBTransfer.Core.Models;
namespace ULBTransfer.Core.Services;

public enum DiffLineKind
{
    Context,
    Added,
    Removed,
}

public sealed record DiffLine(DiffLineKind Kind, int? LeftLineNumber, int? RightLineNumber, string Text);

public sealed record FileDiffResult(
    string LeftTitle,
    string RightTitle,
    IReadOnlyList<DiffLine> Lines,
    int AddedCount,
    int RemovedCount)
{
    public bool IsIdentical => AddedCount == 0 && RemovedCount == 0;
}

/// <summary>
/// Simple line-based diff (LCS via dynamic programming on the trimmed middle section,
/// with common prefix/suffix elision so large files stay fast). For very large inputs
/// the DP is skipped and the differing middle is emitted as remove+add.
/// </summary>
public static class FileDiffService
{
    private const int MaxDpCells = 4_000_000;

    public static FileDiffResult ComputeDiff(string leftText, string leftTitle, string rightText, string rightTitle)
    {
        var leftLines = SplitLines(leftText);
        var rightLines = SplitLines(rightText);

        // Trim common prefix / suffix.
        int prefix = 0;
        while (prefix < leftLines.Length && prefix < rightLines.Length && leftLines[prefix] == rightLines[prefix])
            prefix++;
        int suffix = 0;
        while (suffix < leftLines.Length - prefix && suffix < rightLines.Length - prefix
               && leftLines[leftLines.Length - 1 - suffix] == rightLines[rightLines.Length - 1 - suffix])
            suffix++;

        var leftMid = leftLines.Skip(prefix).Take(leftLines.Length - prefix - suffix).ToArray();
        var rightMid = rightLines.Skip(prefix).Take(rightLines.Length - prefix - suffix).ToArray();

        var (removed, inserted) = ComputeMiddleDiff(leftMid, rightMid);

        var lines = new List<DiffLine>(prefix + leftMid.Length + rightMid.Length + suffix);
        int li = 0, ri = 0;
        int added = 0, removedCount = 0;

        void Emit(DiffLineKind kind, string text, int? l, int? r)
        {
            lines.Add(new DiffLine(kind, l, r, text));
            if (kind == DiffLineKind.Added) added++;
            else if (kind == DiffLineKind.Removed) removedCount++;
        }

        for (int i = 0; i < prefix; i++)
            Emit(DiffLineKind.Context, leftLines[i], i + 1, i + 1);

        li = 0;
        ri = 0;
        while (li < leftMid.Length || ri < rightMid.Length)
        {
            if (li < leftMid.Length && removed.Contains(li))
            {
                Emit(DiffLineKind.Removed, leftMid[li], prefix + li + 1, null);
                li++;
            }
            else if (ri < rightMid.Length && inserted.TryGetValue(ri, out var text))
            {
                Emit(DiffLineKind.Added, text, null, prefix + ri + 1);
                ri++;
            }
            else if (li < leftMid.Length && ri < rightMid.Length)
            {
                Emit(DiffLineKind.Context, leftMid[li], prefix + li + 1, prefix + ri + 1);
                li++;
                ri++;
            }
            else if (li < leftMid.Length)
            {
                Emit(DiffLineKind.Removed, leftMid[li], prefix + li + 1, null);
                li++;
            }
            else
            {
                Emit(DiffLineKind.Added, rightMid[ri], null, prefix + ri + 1);
                ri++;
            }
        }

        for (int i = 0; i < suffix; i++)
        {
            int lIdx = leftLines.Length - suffix + i;
            int rIdx = rightLines.Length - suffix + i;
            Emit(DiffLineKind.Context, leftLines[lIdx], lIdx + 1, rIdx + 1);
        }

        return new FileDiffResult(leftTitle, rightTitle, lines, added, removedCount);
    }

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    /// <summary>Returns (set of removed indices in left, map of inserted index → text in right) for the differing middle.</summary>
    private static (HashSet<int> Removed, Dictionary<int, string> Inserted) ComputeMiddleDiff(string[] left, string[] right)
    {
        var removed = new HashSet<int>();
        var inserted = new Dictionary<int, string>();

        int n = left.Length, m = right.Length;
        if (n == 0)
        {
            for (int j = 0; j < m; j++) inserted[j] = right[j];
            return (removed, inserted);
        }
        if (m == 0)
        {
            for (int i = 0; i < n; i++) removed.Add(i);
            return (removed, inserted);
        }

        if ((long)n * m > MaxDpCells)
        {
            // Too large for DP: report the whole middle as remove+add.
            for (int i = 0; i < n; i++) removed.Add(i);
            for (int j = 0; j < m; j++) inserted[j] = right[j];
            return (removed, inserted);
        }

        // LCS length table.
        var dp = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                dp[i, j] = left[i] == right[j]
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (left[x] == right[y]) { x++; y++; }
            else if (dp[x + 1, y] >= dp[x, y + 1]) { removed.Add(x); x++; }
            else { inserted[y] = right[y]; y++; }
        }
        while (x < n) { removed.Add(x); x++; }
        while (y < m) { inserted[y] = right[y]; y++; }

        return (removed, inserted);
    }
}

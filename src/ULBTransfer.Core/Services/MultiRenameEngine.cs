using ULBTransfer.Core.Models;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ULBTransfer.Core.Services;

public enum RenameCaseTransform
{
    Unchanged,
    Lowercase,
    Uppercase,
    Capitalized,
}

public enum RenameSequencePosition
{
    None,
    Prefix,
    Suffix,
}

public sealed class MultiRenameOptions
{
    public string SearchText { get; set; } = "";
    public string ReplaceText { get; set; } = "";
    public bool UseRegex { get; set; }
    public bool CaseSensitive { get; set; }
    public string Prefix { get; set; } = "";
    public string Suffix { get; set; } = "";
    public RenameCaseTransform CaseTransform { get; set; } = RenameCaseTransform.Unchanged;
    public RenameSequencePosition SequencePosition { get; set; } = RenameSequencePosition.None;
    public int SequenceStart { get; set; } = 1;
    public int SequencePadding { get; set; } = 2;
    public string SequenceSeparator { get; set; } = "_";
    public bool PreserveExtension { get; set; } = true;
}

public sealed record MultiRenamePreviewRow(string Id, FileItem Item, string ProposedName, string? ValidationError)
{
    public bool HasChanged => ProposedName != Item.Name;
}

public sealed record MultiRenamePreviewResult(IReadOnlyList<MultiRenamePreviewRow> Rows, string? RegexError);

/// <summary>
/// Batch rename engine: search/replace (plain or regex), case transform, prefix/suffix and
/// numbering sequence. <see cref="PreviewDetailed"/> also validates each proposed name
/// (safe single entry name, no duplicates in the batch, no collision with unselected
/// existing folder entries).
/// </summary>
public static class MultiRenameEngine
{
    public static IReadOnlyList<MultiRenamePreviewRow> Preview(
        IReadOnlyList<FileItem> items,
        MultiRenameOptions options,
        ISet<string>? existingFolderNames = null) =>
        PreviewDetailed(items, options, existingFolderNames).Rows;

    public static MultiRenamePreviewResult PreviewDetailed(
        IReadOnlyList<FileItem> items,
        MultiRenameOptions options,
        ISet<string>? existingFolderNames = null)
    {
        Regex? compiled = null;
        string? regexError = null;
        if (options.UseRegex && options.SearchText.Length > 0)
        {
            try
            {
                var regexOptions = options.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
                compiled = new Regex(options.SearchText, regexOptions, TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                regexError = "Expression régulière invalide : " + ex.Message;
            }
        }

        var selectedLower = new HashSet<string>(items.Select(i => i.Name.ToLowerInvariant()));
        var unselectedExistingLower = new HashSet<string>(
            (existingFolderNames ?? new HashSet<string>()).Select(n => n.ToLowerInvariant()));
        foreach (var s in selectedLower) unselectedExistingLower.Remove(s);

        var proposed = new string[items.Count];
        for (int i = 0; i < items.Count; i++)
            proposed[i] = Transform(items[i], i, options, compiled);

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in proposed)
            counts[name] = counts.TryGetValue(name, out var c) ? c + 1 : 1;

        var rows = new List<MultiRenamePreviewRow>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var name = proposed[i];
            string? error = null;
            if (!SecurityValidator.IsSafeSingleEntryName(name))
                error = "Nom invalide";
            else if (counts[name] > 1)
                error = "Doublon dans le lot";
            else if (!string.Equals(name, items[i].Name, StringComparison.OrdinalIgnoreCase)
                     && unselectedExistingLower.Contains(name.ToLowerInvariant()))
                error = "Existe déjà dans le dossier";
            rows.Add(new MultiRenamePreviewRow(items[i].Id, items[i], name, error));
        }

        return new MultiRenamePreviewResult(rows, regexError);
    }

    private static string Transform(FileItem item, int index, MultiRenameOptions options, Regex? regex)
    {
        var original = item.Name;
        bool splitExt = options.PreserveExtension && !item.IsDirectory;
        var ext = splitExt ? Path.GetExtension(original) : "";
        var stem = splitExt && ext.Length > 0 ? Path.GetFileNameWithoutExtension(original) : original;

        if (options.SearchText.Length > 0)
        {
            if (options.UseRegex)
            {
                if (regex != null)
                    stem = regex.Replace(stem, options.ReplaceText);
            }
            else
            {
                stem = options.CaseSensitive
                    ? stem.Replace(options.SearchText, options.ReplaceText, StringComparison.Ordinal)
                    : ReplaceCaseInsensitive(stem, options.SearchText, options.ReplaceText);
            }
        }

        stem = options.CaseTransform switch
        {
            RenameCaseTransform.Lowercase => stem.ToLowerInvariant(),
            RenameCaseTransform.Uppercase => stem.ToUpperInvariant(),
            RenameCaseTransform.Capitalized => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(stem.ToLowerInvariant()),
            _ => stem,
        };

        stem = options.Prefix + stem + options.Suffix;

        if (options.SequencePosition != RenameSequencePosition.None)
        {
            int number = options.SequenceStart + index;
            int pad = Math.Clamp(options.SequencePadding, 1, 6);
            var formatted = number.ToString("D" + pad, CultureInfo.InvariantCulture);
            stem = options.SequencePosition == RenameSequencePosition.Prefix
                ? formatted + options.SequenceSeparator + stem
                : stem + options.SequenceSeparator + formatted;
        }

        return splitExt && ext.Length > 0 ? stem + ext : stem;
    }

    private static string ReplaceCaseInsensitive(string input, string search, string replacement)
    {
        if (search.Length == 0) return input;
        var sb = new System.Text.StringBuilder(input.Length);
        int pos = 0;
        while (pos <= input.Length - search.Length)
        {
            if (string.Compare(input, pos, search, 0, search.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                sb.Append(replacement);
                pos += search.Length;
            }
            else
            {
                sb.Append(input[pos]);
                pos++;
            }
        }
        sb.Append(input, pos, input.Length - pos);
        return sb.ToString();
    }
}

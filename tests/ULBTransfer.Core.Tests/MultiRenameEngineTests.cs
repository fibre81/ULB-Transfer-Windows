using ULBTransfer.Core.Models;
using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class MultiRenameEngineTests
{
    private static FileItem Item(string name) => new() { Name = name, Path = "/d/" + name };

    [Fact]
    public void PreviewDetailed_SimpleReplace()
    {
        var items = new[] { Item("rapport.pdf"), Item("notes.txt") };
        var result = MultiRenameEngine.PreviewDetailed(items, new MultiRenameOptions { SearchText = "rapport", ReplaceText = "final" }, null);
        Assert.Null(result.RegexError);
        Assert.Equal("final.pdf", result.Rows[0].ProposedName);
        Assert.Null(result.Rows[0].ValidationError);
    }

    [Fact]
    public void PreviewDetailed_DetectsDuplicatesAndExisting()
    {
        var items = new[] { Item("a.txt"), Item("b.txt") };
        var result = MultiRenameEngine.PreviewDetailed(
            items,
            new MultiRenameOptions { SearchText = "a", ReplaceText = "b" }, // a.txt -> b.txt collides with existing b.txt
            new HashSet<string> { "c.txt" });
        Assert.NotNull(result.Rows[0].ValidationError); // duplicate in batch or existing
    }

    [Fact]
    public void PreviewDetailed_RejectsUnsafeNames()
    {
        var items = new[] { Item("a.txt") };
        var result = MultiRenameEngine.PreviewDetailed(items, new MultiRenameOptions { Prefix = "../" }, null);
        Assert.NotNull(result.Rows[0].ValidationError);
    }

    [Fact]
    public void PreviewDetailed_InvalidRegex_ReportsErrorWithoutThrowing()
    {
        var items = new[] { Item("a.txt") };
        var result = MultiRenameEngine.PreviewDetailed(items, new MultiRenameOptions { UseRegex = true, SearchText = "(" }, null);
        Assert.NotNull(result.RegexError);
    }
}

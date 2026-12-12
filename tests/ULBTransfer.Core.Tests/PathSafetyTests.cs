using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class PathSafetyTests : IDisposable
{
    private readonly string _root;

    public PathSafetyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ulb-ps-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void IsDescendantPath_DetectsTraversal()
    {
        var child = Path.Combine(_root, "sub", "file.txt");
        Assert.True(PathSafety.IsDescendantPath(child, _root));
        Assert.True(PathSafety.IsDescendantPath(_root, _root)); // base itself counts as inside
        Assert.False(PathSafety.IsDescendantPath(Path.Combine(_root, "..", "elsewhere.txt"), _root));
        Assert.False(PathSafety.IsDescendantPath(_root + "-sibling", _root));
    }

    [Fact]
    public void AreSameFile_ComparesCanonicalPaths()
    {
        var a = Path.Combine(_root, "a.txt");
        File.WriteAllText(a, "x");
        var b = Path.Combine(_root, "sub", "..", "a.txt");
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        Assert.True(PathSafety.AreSameFile(a, b));
        var c = Path.Combine(_root, "c.txt");
        File.WriteAllText(c, "y");
        Assert.False(PathSafety.AreSameFile(a, c));
    }
}

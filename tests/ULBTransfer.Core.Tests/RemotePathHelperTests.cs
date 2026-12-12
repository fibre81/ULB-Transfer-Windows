using ULBTransfer.Core.Models;

namespace ULBTransfer.Core.Tests;

public class RemotePathHelperTests
{
    [Theory]
    [InlineData("", "/")]
    [InlineData("/", "/")]
    [InlineData("/a/b/../c/./d/", "/a/c/d")]
    [InlineData("/a//b", "/a/b")]
    [InlineData("/../../etc", "/etc")]
    public void Normalize_Works(string input, string expected) =>
        Assert.Equal(expected, RemotePathHelper.Normalize(input));

    [Fact]
    public void Joining_Works()
    {
        Assert.Equal("/docs", RemotePathHelper.Joining("/", "docs"));
        Assert.Equal("/home/user/rapport 2026.pdf", RemotePathHelper.Joining("/home/user", "rapport 2026.pdf"));
        Assert.Equal("/home/etc", RemotePathHelper.Joining("/home/user", "../etc"));
    }

    [Fact]
    public void ParentAndLastComponent_Work()
    {
        Assert.Equal("/home/user", RemotePathHelper.Parent("/home/user/docs"));
        Assert.Equal("/", RemotePathHelper.Parent("/docs"));
        Assert.Equal("/", RemotePathHelper.Parent("/"));
        Assert.Equal("file.txt", RemotePathHelper.LastComponent("/a/b/file.txt"));
    }
}

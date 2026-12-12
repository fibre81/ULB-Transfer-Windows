using System.IO.Compression;
using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class ArchiveServiceTests : IDisposable
{
    private readonly string _dir;

    public ArchiveServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ulb-arc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Theory]
    [InlineData("/etc/passwd", true)]
    [InlineData("\\\\server\\share", true)]
    [InlineData("a/../../evil.sh", true)]
    [InlineData("a\\..\\evil.sh", true)]
    [InlineData("docs/file.txt:Zone.Identifier", true)]
    [InlineData("docs/CON.txt", true)]
    [InlineData("ok/file.txt", false)]
    [InlineData("file.txt", false)]
    public void IsZipSlipUnsafe_DetectsTraversal(string entry, bool expected) =>
        Assert.Equal(expected, ArchiveService.IsZipSlipUnsafe(entry));

    [Fact]
    public async Task ListEntriesAsync_FlagsTraversalAndSymlinks()
    {
        var zipPath = Path.Combine(_dir, "evil.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            zip.CreateEntry("ok.txt");
            zip.CreateEntry("../evil.txt");
            var sym = zip.CreateEntry("link");
            sym.ExternalAttributes = unchecked((int)0xA1FF0000); // Unix symlink mode 0xA1FF << 16
        }

        var entries = await ArchiveService.ListEntriesAsync(zipPath);
        var ok = entries.Single(e => e.Path == "ok.txt");
        Assert.False(ok.IsUnsafe);
        Assert.True(entries.Single(e => e.Path == "../evil.txt").IsUnsafe);
        Assert.True(entries.Single(e => e.Path == "link").IsSymlink);
        Assert.True(entries.Single(e => e.Path == "link").IsUnsafe);
    }

    [Fact]
    public async Task ExtractSafelyAsync_RefusesUnsafeArchive()
    {
        var zipPath = Path.Combine(_dir, "evil.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            zip.CreateEntry("../evil.txt");
        }
        var dest = Path.Combine(_dir, "out");
        await Assert.ThrowsAsync<BackendException>(() => ArchiveService.ExtractSafelyAsync(zipPath, dest));
        Assert.False(File.Exists(Path.Combine(_dir, "evil.txt")));
    }

    [Fact]
    public async Task ExtractSafelyAsync_ExtractsCleanArchive()
    {
        var zipPath = Path.Combine(_dir, "clean.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("docs/hello.txt");
            using var w = new StreamWriter(e.Open());
            w.Write("bonjour");
        }
        var dest = Path.Combine(_dir, "out");
        await ArchiveService.ExtractSafelyAsync(zipPath, dest);
        Assert.Equal("bonjour", await File.ReadAllTextAsync(Path.Combine(dest, "docs", "hello.txt")));
    }

    [Fact]
    public void ParseTarVerboseLines_FailClosedOnSpecialDevicesAndMalformedLines()
    {
        var tarOutput = "crw-r--r-- 0 root root 1, 3 Jan 01 00:00 dev/null\n" +
                        "prw-r--r-- 0 root root 0 Jan 01 00:00 myfifo\n" +
                        "malformed_short\n";
        var entries = ArchiveService.ParseTarVerboseLines(tarOutput);
        Assert.Equal(3, entries.Count);
        Assert.All(entries, e => Assert.True(e.IsUnsafe));
    }
}

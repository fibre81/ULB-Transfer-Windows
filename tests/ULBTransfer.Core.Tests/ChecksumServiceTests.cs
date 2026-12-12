using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class ChecksumServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ulb-ck-" + Guid.NewGuid().ToString("N"));

    public ChecksumServiceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public async Task ComputeAsync_KnownSha256()
    {
        var f = Path.Combine(_dir, "hello.txt");
        await File.WriteAllTextAsync(f, "hello");
        var sums = await ChecksumService.ComputeAsync(f);
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", sums.Sha256);
        Assert.Equal(5, sums.ByteCount);
        Assert.Equal("SHA-256", ChecksumService.MatchesExpected(sums.Sha256, sums));
        Assert.Null(ChecksumService.MatchesExpected("deadbeef", sums));
        Assert.Null(ChecksumService.MatchesExpected("", sums));
    }
}

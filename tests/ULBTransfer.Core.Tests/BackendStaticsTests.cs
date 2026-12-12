using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class BackendStaticsTests
{
    [Fact]
    public void MfmtString_IsUtcCompact()
    {
        var d = new DateTime(2026, 12, 4, 12, 30, 15, DateTimeKind.Utc);
        Assert.Equal("20261204123015", FtpBackend.MfmtString(d));
        // Local time must be converted to UTC
        var local = new DateTime(2026, 12, 4, 13, 30, 15, DateTimeKind.Local);
        Assert.Equal(local.ToUniversalTime().ToString("yyyyMMddHHmmss"), FtpBackend.MfmtString(local));
    }

    [Fact]
    public void ParseXSHA1Response_ExtractsHexDigest()
    {
        var sha1 = new string('a', 40);
        var sha256 = new string('b', 64);
        Assert.Equal(sha1, FtpBackend.ParseXSHA1Response($"213 XSHA1 = {sha1}"));
        Assert.Equal(sha256, FtpBackend.ParseXSHA1Response($"XSHA256 {sha256} ok"));
        Assert.Null(FtpBackend.ParseXSHA1Response("no hash here"));
        Assert.Null(FtpBackend.ParseXSHA1Response(""));
    }

    [Fact]
    public void ParseSha256SumLine_ExtractsHash()
    {
        var hash = new string('c', 64);
        Assert.Equal(hash, SftpBackend.ParseSha256SumLine($"{hash}  /srv/data/file.bin\n"));
        Assert.Null(SftpBackend.ParseSha256SumLine("too short"));
        Assert.Null(SftpBackend.ParseSha256SumLine(""));
    }

    [Fact]
    public void PosixQuote_EscapesSingleQuotes()
    {
        Assert.Equal("'a'\\''b'", SftpBackend.PosixQuote("a'b"));
        Assert.Equal("'/srv/data/rapport final.pdf'", SftpBackend.PosixQuote("/srv/data/rapport final.pdf"));
    }
}

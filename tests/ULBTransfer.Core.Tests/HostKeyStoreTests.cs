using System.Security.Cryptography;
using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class HostKeyStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _knownHosts;

    public HostKeyStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ulb-kh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _knownHosts = Path.Combine(_dir, "known_hosts");
        HostKeyStore.KnownHostsPathOverride = _knownHosts;
    }

    public void Dispose()
    {
        HostKeyStore.KnownHostsPathOverride = null;
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static byte[] Key(byte seed)
    {
        var k = new byte[32];
        for (var i = 0; i < k.Length; i++) k[i] = (byte)(seed + i);
        return k;
    }

    [Fact]
    public void Verify_UnknownWhenNoKnownHosts()
    {
        Assert.Equal(HostKeyDecision.Unknown, HostKeyStore.Verify("testhost", 22, Key(1), "ssh-ed25519"));
    }

    [Fact]
    public void Verify_TrustedMismatchUnknown_PlainEntries()
    {
        var key = Key(1);
        File.WriteAllText(_knownHosts, $"testhost ssh-ed25519 {Convert.ToBase64String(key)}\n");

        Assert.Equal(HostKeyDecision.Trusted, HostKeyStore.Verify("testhost", 22, key, "ssh-ed25519"));
        Assert.Equal(HostKeyDecision.Mismatch, HostKeyStore.Verify("testhost", 22, Key(9), "ssh-ed25519"));
        Assert.Equal(HostKeyDecision.Unknown, HostKeyStore.Verify("otherhost", 22, key, "ssh-ed25519"));
    }

    [Fact]
    public void Verify_NonDefaultPort_UsesBracketedToken()
    {
        var key = Key(2);
        File.WriteAllText(_knownHosts, $"[testhost]:2222 ssh-ed25519 {Convert.ToBase64String(key)}\n");
        Assert.Equal(HostKeyDecision.Trusted, HostKeyStore.Verify("testhost", 2222, key, "ssh-ed25519"));
        Assert.Equal(HostKeyDecision.Unknown, HostKeyStore.Verify("testhost", 22, key, "ssh-ed25519"));
    }

    [Fact]
    public void Verify_SupportsHashedEntries()
    {
        var key = Key(3);
        var token = HostKeyStore.HostLookupToken("hhost", 22);
        var salt = new byte[] { 1, 2, 3, 4 };
        using var hmac = new HMACSHA1(salt);
        var hashed = Convert.ToBase64String(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(token)));
        var line = $"|1|{Convert.ToBase64String(salt)}|{hashed} ssh-ed25519 {Convert.ToBase64String(key)}";
        File.WriteAllText(_knownHosts, line + "\n");
        Assert.Equal(HostKeyDecision.Trusted, HostKeyStore.Verify("hhost", 22, key, "ssh-ed25519"));
        Assert.Equal(HostKeyDecision.Mismatch, HostKeyStore.Verify("hhost", 22, Key(7), "ssh-ed25519"));
    }

    [Fact]
    public void FingerprintSha256_Format()
    {
        var key = Key(4);
        var fp = HostKeyStore.FingerprintSha256(key);
        Assert.StartsWith("SHA256:", fp);
        var expected = "SHA256:" + Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=');
        Assert.Equal(expected, fp);
    }
}

using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class ActivityLogStoreTests
{
    [Fact]
    public void RedactSecrets_MasksFtpPass()
    {
        var outp = ActivityLogStore.RedactSecrets("PASS MySuperSecret99");
        Assert.Contains("••••••", outp);
        Assert.DoesNotContain("MySuperSecret99", outp);

        var spaced = ActivityLogStore.RedactSecrets("PASS my secret with spaces\r\n230 OK");
        Assert.DoesNotContain("secret", spaced);
        Assert.DoesNotContain("spaces", spaced);
        Assert.Contains("230 OK", spaced);
    }

    [Fact]
    public void RedactSecrets_MasksAuthorizationHeader()
    {
        var outp = ActivityLogStore.RedactSecrets("Authorization: Basic dXNlcjpwYXNz");
        Assert.Contains("••••••", outp);
        Assert.DoesNotContain("dXNlcjpwYXNz", outp);

        var proxy = ActivityLogStore.RedactSecrets("Proxy-Authorization: Bearer tok_secret_123");
        Assert.DoesNotContain("tok_secret_123", proxy);
        Assert.Contains("••••••", proxy);
    }

    [Fact]
    public void RedactSecrets_MasksUrlCredentials()
    {
        var outp = ActivityLogStore.RedactSecrets("ftp://admin:hunter2@ftp.ulb.be/data");
        Assert.DoesNotContain("hunter2", outp);
        Assert.Contains("ftp://admin:", outp);
        Assert.Contains("@ftp.ulb.be", outp);
    }

    [Fact]
    public void Log_StoresRedactedEntryAndExports()
    {
        var store = ActivityLogStore.Shared;
        store.Log(LogLevel.Info, "Test", "Connexion à PASS topsecret123");
        var exported = store.ExportText();
        Assert.DoesNotContain("topsecret123", exported);
        Assert.Contains("••••••", exported);
    }
}

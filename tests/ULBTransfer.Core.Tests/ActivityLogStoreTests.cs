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
    }

    [Fact]
    public void RedactSecrets_MasksAuthorizationHeader()
    {
        var outp = ActivityLogStore.RedactSecrets("Authorization: Basic dXNlcjpwYXNz");
        Assert.Contains("••••••", outp);
        Assert.DoesNotContain("dXNlcjpwYXNz", outp);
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

using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class WebDavRedirectPolicyTests
{
    [Fact]
    public void SameOrigin_KeepsCredentials()
    {
        Assert.True(WebDavBackend.WebDavRedirectPolicy.IsSameOrigin(
            new Uri("https://dav.ulb.be/files/a.txt"), "dav.ulb.be", "https", 443));
        Assert.True(WebDavBackend.WebDavRedirectPolicy.IsSameOrigin(
            new Uri("https://dav.ulb.be:443/files/a.txt"), "DAV.ULB.BE", "https", 443));
    }

    [Fact]
    public void SchemeDowngrade_StripsCredentials()
    {
        // https://dav.ulb.be -> http://dav.ulb.be (same host): must NOT keep Authorization
        Assert.False(WebDavBackend.WebDavRedirectPolicy.IsSameOrigin(
            new Uri("http://dav.ulb.be/files/a.txt"), "dav.ulb.be", "https", 443));
    }

    [Fact]
    public void CrossHostOrPortOrNil_StripsCredentials()
    {
        Assert.False(WebDavBackend.WebDavRedirectPolicy.IsSameOrigin(
            new Uri("https://evil.example/a.txt"), "dav.ulb.be", "https", 443));
        Assert.False(WebDavBackend.WebDavRedirectPolicy.IsSameOrigin(
            new Uri("https://dav.ulb.be:8443/a.txt"), "dav.ulb.be", "https", 443));
        Assert.False(WebDavBackend.WebDavRedirectPolicy.IsSameOrigin(null, "dav.ulb.be", "https", 443));
    }
}

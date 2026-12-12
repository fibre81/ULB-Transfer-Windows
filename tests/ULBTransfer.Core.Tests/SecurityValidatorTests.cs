using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class SecurityValidatorTests
{
    [Fact]
    public void ValidateHost_AcceptsValidHosts()
    {
        Assert.Equal("sftp.ulb.be", SecurityValidator.ValidateHost("sftp.ulb.be"));
        Assert.Equal("192.168.1.10", SecurityValidator.ValidateHost("192.168.1.10"));
        Assert.Equal("::1", SecurityValidator.ValidateHost("::1"));
        Assert.Equal("sftp.ulb.be", SecurityValidator.ValidateHost("  sftp.ulb.be  "));
    }

    [Theory]
    [InlineData("-oProxyCommand=id")]
    [InlineData("example.com; rm -rf /")]
    [InlineData("host\nmalicious")]
    [InlineData("evil.com#fragment")]
    [InlineData("evil.com?query=1")]
    [InlineData("evil.com:8080")]
    [InlineData("")]
    [InlineData("a..b")]
    public void ValidateHost_RejectsDangerousHosts(string host)
    {
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidateHost(host));
    }

    [Fact]
    public void ValidateUsername_BlocksInjection()
    {
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidateUsername("-admin"));
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidateUsername("user?x"));
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidateUsername("user\npass"));
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidateUsername("user&calc"));
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidateUsername("user|id"));
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidateUsername("user\"quote"));
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidateUsername("user name"));
        Assert.Equal("", SecurityValidator.ValidateUsername(""));
        Assert.Equal("choukri", SecurityValidator.ValidateUsername("choukri"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(70000)]
    public void ValidatePort_RejectsOutOfRange(int port) =>
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidatePort(port));

    [Theory]
    [InlineData(1)]
    [InlineData(22)]
    [InlineData(65535)]
    public void ValidatePort_AcceptsValid(int port) => Assert.Equal(port, SecurityValidator.ValidatePort(port));

    [Fact]
    public void ValidateFtpCommandArgument_BlocksCrlfInjection()
    {
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidateFtpCommandArgument("MKD ok\r\nDELE /etc/hosts"));
        Assert.Throws<ArgumentException>(() => SecurityValidator.ValidateFtpCommandArgument("MKD a\0b"));
        SecurityValidator.ValidateFtpCommandArgument("MKD /home/user/dossier"); // no throw
    }

    [Theory]
    [InlineData("..", false)]
    [InlineData(".", false)]
    [InlineData("../secret", false)]
    [InlineData("sub/file.txt", false)]
    [InlineData("a\\b.txt", false)]
    [InlineData("file.txt:Zone.Identifier", false)]
    [InlineData("CON", false)]
    [InlineData("nul.txt", false)]
    [InlineData("COM1", false)]
    [InlineData("", false)]
    [InlineData("rapport final (2).pdf", true)]
    [InlineData("notes.txt", true)]
    public void IsSafeSingleEntryName_FiltersTraversal(string name, bool expected) =>
        Assert.Equal(expected, SecurityValidator.IsSafeSingleEntryName(name));
}

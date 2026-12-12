using System.Text.Json.Serialization;

namespace ULBTransfer.Core.Models;

/// <summary>
/// Protocols de transfert supportés (miroir de l'enum Swift TransferProtocol).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<TransferProtocol>))]
public enum TransferProtocol
{
    Local,
    Sftp,
    Ftp,
    FtpsExplicit,
    FtpsImplicit,
    WebDav,
    WebDavs
}

public static class TransferProtocolExtensions
{
    public static int DefaultPort(this TransferProtocol protocol) => protocol switch
    {
        TransferProtocol.Local => 0,
        TransferProtocol.Sftp => 22,
        TransferProtocol.Ftp or TransferProtocol.FtpsExplicit => 21,
        TransferProtocol.FtpsImplicit => 990,
        TransferProtocol.WebDavs => 443,
        TransferProtocol.WebDav => 80,
        _ => 0
    };

    /// Tout sauf FTP et WebDAV (plain) — Local compte comme "chiffré" (pas de réseau).
    public static bool IsEncrypted(this TransferProtocol protocol) =>
        protocol is not (TransferProtocol.Ftp or TransferProtocol.WebDav);

    public static bool SupportsTlsOptions(this TransferProtocol protocol) =>
        protocol is TransferProtocol.FtpsExplicit or TransferProtocol.FtpsImplicit or TransferProtocol.WebDavs;

    public static bool IsRemote(this TransferProtocol protocol) => protocol != TransferProtocol.Local;

    public static string ShortLabel(this TransferProtocol protocol) => protocol switch
    {
        TransferProtocol.Local => "LOCAL",
        TransferProtocol.Sftp => "SFTP",
        TransferProtocol.Ftp => "FTP",
        TransferProtocol.FtpsExplicit or TransferProtocol.FtpsImplicit => "FTPS",
        TransferProtocol.WebDavs => "DAVS",
        TransferProtocol.WebDav => "DAV",
        _ => string.Empty
    };
}

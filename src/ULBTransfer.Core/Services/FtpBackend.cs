using ULBTransfer.Core.Models;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using FluentFTP;
using FluentFTP.Exceptions;

namespace ULBTransfer.Core.Services;

/// <summary>
/// FTP/FTPS backend built on FluentFTP 49. Explicit/implicit TLS per protocol,
/// strict certificate validation unless <see cref="ConnectionProfile.AllowInsecureTls"/>,
/// TLS 1.2 minimum on encrypted connections, optional client certificate (mutual TLS)
/// and HTTP/SOCKS5 proxy. Remote checksums via XSHA1 with XCRC fallback, remote
/// timestamp preservation via MFMT after upload.
/// </summary>
public sealed class FtpBackend : IFileBackend
{
    private readonly ConnectionProfile _profile;
    private readonly string _password;
    private readonly string _clientCertificatePassphrase;
    private FtpClient? _client;
    private X509Certificate2? _clientCert;

    public PaneEndpoint Endpoint { get; }
    public string DefaultDirectory { get; private set; } = "/";

    public FtpBackend(ConnectionProfile profile, string password, string clientCertificatePassphrase = "")
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _password = password ?? "";
        _clientCertificatePassphrase = clientCertificatePassphrase ?? "";
        Endpoint = new PaneEndpoint.RemoteEndpoint(profile);
    }

    private FtpClient Client => _client ?? throw BackendException.ConnectionFailed("Session FTP non connectée.");

    // ------------------------------------------------------------------ connect

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        SecurityValidator.ValidateHost(_profile.Host);
        SecurityValidator.ValidatePort(_profile.Port);

        var username = _profile.Username;
        var password = _password;
        if (_profile.AuthMethod == AuthMethod.Anonymous)
        {
            if (string.IsNullOrEmpty(username)) username = "anonymous";
            if (string.IsNullOrEmpty(password)) password = "anonymous@ulb.be";
        }
        SecurityValidator.ValidateUsername(username);

        bool encrypted = _profile.Protocol is TransferProtocol.FtpsExplicit or TransferProtocol.FtpsImplicit;

        // FluentFTP 49 : ctor (host, user, pass, port, config = null, logger = null).
        var client = new FtpClient(_profile.Host, username, password, _profile.Port)
        {
            Config =
            {
                EncryptionMode = _profile.Protocol switch
                {
                    TransferProtocol.FtpsExplicit => FtpEncryptionMode.Explicit,
                    TransferProtocol.FtpsImplicit => FtpEncryptionMode.Implicit,
                    _ => FtpEncryptionMode.None,
                },
                ValidateAnyCertificate = _profile.AllowInsecureTls,
                DataConnectionEncryption = encrypted,
                SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ConnectTimeout = 15_000,
                ReadTimeout = 30_000,
                DataConnectionConnectTimeout = 15_000,
                DataConnectionReadTimeout = 30_000,
            },
        };

        if (!string.IsNullOrWhiteSpace(_profile.ClientCertificatePath))
        {
            try
            {
                _clientCert?.Dispose();
                _clientCert = X509CertificateLoader.LoadPkcs12FromFile(
                    _profile.ClientCertificatePath, _clientCertificatePassphrase, X509KeyStorageFlags.UserKeySet);
                client.Config.ClientCertificates.Add(_clientCert);
            }
            catch (Exception ex)
            {
                throw BackendException.AuthenticationFailed("Certificat client illisible : " + ex.Message);
            }
        }

        var prefs = AppPreferences.Load();
        if (prefs.ProxyEnabled && !string.IsNullOrWhiteSpace(prefs.ProxyHost))
        {
            // Fail-closed : FluentFTP 49 ne supporte pas les proxys sur FtpClient ; ne pas
            // contourner silencieusement le proxy configuré par l'utilisateur.
            ActivityLogStore.Instance.Log(LogLevel.Error, "FTP",
                $"Connexion bloquée : le proxy {prefs.ProxyType}://{prefs.ProxyHost}:{prefs.ProxyPort} n'est pas supporté en FTP/FTPS (FluentFTP 49).");
            try { client.Dispose(); } catch { /* best effort */ }
            throw BackendException.ConnectionFailed(
                "Le proxy configuré n'est pas supporté en FTP/FTPS (connexion directe refusée par sécurité). Utilisez SFTP/WebDAV ou désactivez le proxy.");
        }

        if (prefs.BandwidthLimitKBps > 0)
        {
            // FluentFTP 49 : limites en octets/s (uint) sur FtpConfig, 0 = illimité.
            var bytesPerSec = (uint)(prefs.BandwidthLimitKBps * 1024L);
            client.Config.DownloadRateLimit = bytesPerSec;
            client.Config.UploadRateLimit = bytesPerSec;
        }

        try
        {
            await Task.Run(() => client.Connect(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException and not OperationCanceledException)
        {
            try { client.Dispose(); } catch { /* best effort */ }
            throw TranslateConnectError(ex);
        }

        _client = client;

        string workingDir;
        try { workingDir = await Task.Run(() => client.GetWorkingDirectory(), ct).ConfigureAwait(false); }
        catch { workingDir = "/"; }

        DefaultDirectory = string.IsNullOrWhiteSpace(_profile.InitialPath)
            ? (string.IsNullOrEmpty(workingDir) ? "/" : RemotePathHelper.Normalize(workingDir))
            : RemotePathHelper.Normalize(_profile.InitialPath);
    }

    private static BackendException TranslateConnectError(Exception ex)
    {
        var msg = ex.Message ?? "";
        if (msg.Contains("530", StringComparison.Ordinal) || msg.Contains("532", StringComparison.Ordinal)
            || msg.Contains("auth", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("login", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("password", StringComparison.OrdinalIgnoreCase))
            return BackendException.AuthenticationFailed(msg);
        return BackendException.ConnectionFailed(msg);
    }

    private BackendException Translate(Exception ex, string path) => ex switch
    {
        OperationCanceledException => BackendException.Cancelled("Opération annulée."),
        FtpCommandException f when f.Message.Contains("550", StringComparison.Ordinal) => BackendException.NotFound(path),
        FtpCommandException f when f.Message.Contains("permission", StringComparison.OrdinalIgnoreCase)
            => BackendException.PermissionDenied(path),
        FtpCommandException f => BackendException.OperationFailed(f.Message),
        _ => BackendException.OperationFailed(ex.Message),
    };

    public Task DisconnectAsync()
    {
        var client = _client;
        _client = null;
        if (client != null)
        {
            try { if (client.IsConnected) client.Disconnect(); } catch { /* best effort */ }
            try { client.Dispose(); } catch { /* best effort */ }
        }
        try { _clientCert?.Dispose(); } catch { /* best effort */ }
        _clientCert = null;
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ listing / fs ops

    public async Task<IReadOnlyList<FileItem>> ListDirectoryAsync(string path, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        SecurityValidator.ValidateFtpCommandArgument(norm);
        FtpListItem[] items;
        try
        {
            // FtpListOption.Auto tries MLSD (machine readable) first and falls back to LIST.
            items = await Task.Run(() => Client.GetListing(norm, FtpListOption.AllFiles), ct).ConfigureAwait(false);
        }
        catch (FtpCommandException)
        {
            items = await Task.Run(() => Client.GetListing(norm, FtpListOption.ForceList | FtpListOption.AllFiles), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }

        var result = new List<FileItem>(items.Length);
        foreach (var it in items)
        {
            if (it.Name is "." or "..") continue;
            if (!SecurityValidator.IsSafeSingleEntryName(it.Name)) continue;

            bool isDir = it.Type == FtpObjectType.Directory;
            bool isLink = it.Type == FtpObjectType.Link;
            // FluentFTP 49 : FtpListItem expose Chmod (int), pas UnixMode.
            int? posix = it.Chmod >= 0 ? it.Chmod & 0x1FF : null;

            result.Add(new FileItem
            {
                Name = it.Name,
                Path = RemotePathHelper.Joining(norm, it.Name),
                IsDirectory = isDir,
                IsSymlink = isLink,
                SymlinkTarget = isLink ? it.LinkTarget : null,
                Size = isDir ? 0 : it.Size,
                ModificationDate = it.Modified == default ? null : it.Modified,
                PermissionsString = posix.HasValue ? SftpBackend.PosixModeToString(posix.Value) : "",
                PosixPermissions = posix,
                Owner = it.RawOwner ?? "",
                Group = it.RawGroup ?? "",
                IsHidden = it.Name.StartsWith('.'),
            });
        }
        return result;
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        SecurityValidator.ValidateFtpCommandArgument(norm);
        try
        {
            await Task.Run(() =>
            {
                var current = "";
                foreach (var part in norm.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    current += "/" + part;
                    if (!Client.DirectoryExists(current))
                        Client.CreateDirectory(current);
                }
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }
    }

    public async Task DeleteItemAsync(string path, bool isDirectory, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        SecurityValidator.ValidateFtpCommandArgument(norm);
        try
        {
            await Task.Run(() => DeleteRecursive(norm, isDirectory), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }
    }

    private void DeleteRecursive(string path, bool isDirectory)
    {
        if (!isDirectory)
        {
            Client.DeleteFile(path);
            return;
        }
        foreach (var child in Client.GetListing(path, FtpListOption.AllFiles))
        {
            if (child.Name is "." or "..") continue;
            if (!SecurityValidator.IsSafeSingleEntryName(child.Name)) continue;
            var childPath = RemotePathHelper.Joining(path, child.Name);
            SecurityValidator.ValidateFtpCommandArgument(childPath);
            if (child.Type == FtpObjectType.Directory)
                DeleteRecursive(childPath, true);
            else
                Client.DeleteFile(childPath);
        }
        Client.DeleteDirectory(path, FtpListOption.Auto);
    }

    public async Task RenameItemAsync(string oldPath, string newPath, CancellationToken ct = default)
    {
        var oldNorm = RemotePathHelper.Normalize(oldPath);
        var newNorm = RemotePathHelper.Normalize(newPath);
        SecurityValidator.ValidateFtpCommandArgument(oldNorm);
        SecurityValidator.ValidateFtpCommandArgument(newNorm);
        try
        {
            await Task.Run(() => Client.Rename(oldNorm, newNorm), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, oldNorm);
        }
    }

    public async Task ChangePermissionsAsync(string path, int posixMode, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        var octal = Convert.ToString(posixMode & 0x1FF, 8).PadLeft(3, '0');
        SecurityValidator.ValidateFtpCommandArgument(norm);
        try
        {
            var reply = await Task.Run(() => Client.Execute($"SITE CHMOD {octal} {norm}"), ct).ConfigureAwait(false);
            if (!reply.Success)
                throw BackendException.PermissionDenied($"SITE CHMOD refusé ({reply.Code}) : {reply.Message}");
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }
    }

    // ------------------------------------------------------------------ transfers

    public async Task DownloadFileAsync(string remotePath, string localPath, long expectedSize, bool resume, DateTime? remoteModificationDate, CancellationToken ct, IProgress<TransferProgress>? progress = null)
    {
        var norm = RemotePathHelper.Normalize(remotePath);
        SecurityValidator.ValidateFtpCommandArgument(norm);
        var dir = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var existsMode = resume ? FtpLocalExists.Resume : FtpLocalExists.Overwrite;
        // FtpProgress n'a pas de taille totale en v49 : on utilise la taille attendue
        // (ou le volume déjà transféré si elle est inconnue).
        Action<FtpProgress>? ftpProgress = progress == null
            ? null
            : p => progress.Report(new TransferProgress(p.TransferredBytes, expectedSize > 0 ? expectedSize : p.TransferredBytes));

        FtpStatus status;
        try
        {
            // FluentFTP 49 : FtpClient (sync) n'a pas de DownloadFileAsync — on wrappe le
            // DownloadFile synchrone (retourne FtpStatus) dans Task.Run.
            status = await Task.Run(() => Client.DownloadFile(localPath, norm, existsMode, FtpVerify.None, ftpProgress), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }
        if (status != FtpStatus.Success)
            throw BackendException.TransferFailed("Téléchargement FTP échoué : " + norm);

        Quarantine.MarkOfTheWeb(localPath);

        if (remoteModificationDate.HasValue)
        {
            try { File.SetLastWriteTimeUtc(localPath, remoteModificationDate.Value.ToUniversalTime()); } catch { /* best effort */ }
        }
    }

    public async Task UploadFileAsync(string localPath, string remotePath, bool resume, DateTime? sourceModificationDate, CancellationToken ct, IProgress<TransferProgress>? progress = null)
    {
        var norm = RemotePathHelper.Normalize(remotePath);
        SecurityValidator.ValidateFtpCommandArgument(norm);
        var existsMode = resume ? FtpRemoteExists.Resume : FtpRemoteExists.Overwrite;
        var localSize = new FileInfo(localPath).Length;
        // FtpProgress n'a pas de taille totale en v49 : la taille locale fait foi.
        Action<FtpProgress>? ftpProgress = progress == null
            ? null
            : p => progress.Report(new TransferProgress(p.TransferredBytes, localSize));

        FtpStatus status;
        try
        {
            // FluentFTP 49 : pas d'UploadFileAsync sur FtpClient (sync) — version sync dans Task.Run.
            status = await Task.Run(() => Client.UploadFile(localPath, norm, existsMode, false, FtpVerify.None, ftpProgress), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }
        if (status != FtpStatus.Success)
            throw BackendException.TransferFailed("Envoi FTP échoué : " + norm);

        if (sourceModificationDate.HasValue)
        {
            var mfmt = MfmtString(sourceModificationDate.Value);
            SecurityValidator.ValidateFtpCommandArgument(norm);
            try
            {
                await Task.Run(() => Client.Execute($"MFMT {mfmt} {norm}"), ct).ConfigureAwait(false);
            }
            catch { /* best effort : la date distante n'est pas conservée */ }
        }
    }

    /// <summary>MFMT timestamp format: yyyyMMddHHmmss in UTC. Testable.</summary>
    public static string MfmtString(DateTime date) => date.ToUniversalTime().ToString("yyyyMMddHHmmss");

    // ------------------------------------------------------------------ checksum

    public async Task<string?> GetRemoteChecksumAsync(string path, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        foreach (var verb in new[] { "XSHA1", "XCRC" })
        {
            SecurityValidator.ValidateFtpCommandArgument(norm);
            FtpReply reply;
            try
            {
                reply = await Task.Run(() => Client.Execute($"{verb} {norm}"), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not BackendException)
            {
                throw Translate(ex, norm);
            }
            if (reply.Success)
            {
                var hash = ParseXSHA1Response(reply.Message);
                if (hash != null) return hash;
            }
        }
        return null;
    }

    /// <summary>
    /// Extracts a hex digest from an FTP reply buffer, preferring SHA-256 (64 chars),
    /// then SHA-1 (40, XSHA1), MD5 (32) and CRC32 (8, XCRC). Testable.
    /// </summary>
    public static string? ParseXSHA1Response(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = Regex.Match(text, "(?<![0-9a-fA-F])([0-9a-fA-F]{64}|[0-9a-fA-F]{40}|[0-9a-fA-F]{32}|[0-9a-fA-F]{8})(?![0-9a-fA-F])");
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }
}

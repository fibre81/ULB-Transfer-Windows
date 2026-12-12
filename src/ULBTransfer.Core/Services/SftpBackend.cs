using ULBTransfer.Core.Models;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace ULBTransfer.Core.Services;

/// <summary>
/// SFTP backend built on SSH.NET (<see cref="SshClient"/> + <see cref="SftpClient"/>).
/// The password never leaves the process: it is passed in-memory to
/// <see cref="PasswordAuthenticationMethod"/> and never written to disk,
/// the environment or a command line.
/// Host keys are verified against <see cref="HostKeyStore"/>; unknown or mismatching
/// keys are escalated to the UI through <see cref="HostKeyVerifier"/>.
/// </summary>
public sealed class SftpBackend : IFileBackend
{
    private const int CopyBufferSize = 256 * 1024;

    private readonly ConnectionProfile _profile;
    private readonly string _password;
    private readonly string _keyPassphrase;
    private readonly object _lifecycleLock = new();
    private SshClient? _ssh;
    private SftpClient? _sftp;
    private volatile bool _hostKeyRefused;
    private byte[]? _verifiedHostKey;

    /// <summary>UI hook asked to accept an unknown/mismatching host key. Return true to trust it.</summary>
    public Func<HostKeyChallenge, Task<bool>>? HostKeyVerifier { get; set; }

    public PaneEndpoint Endpoint { get; }
    public string DefaultDirectory { get; private set; } = "/";

    public SftpBackend(ConnectionProfile profile, string password, string keyPassphrase = "")
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _password = password ?? "";
        _keyPassphrase = keyPassphrase ?? "";
        Endpoint = new PaneEndpoint.RemoteEndpoint(profile);
    }

    private SshClient Ssh => _ssh ?? throw BackendException.ConnectionFailed("Session SSH non connectée.");
    private SftpClient Sftp => _sftp ?? throw BackendException.ConnectionFailed("Session SFTP non connectée.");

    // ------------------------------------------------------------------ connect

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        SecurityValidator.ValidateHost(_profile.Host);
        SecurityValidator.ValidatePort(_profile.Port);
        SecurityValidator.ValidateUsername(_profile.Username);

        var authMethods = new List<AuthenticationMethod>();
        switch (_profile.AuthMethod)
        {
            case AuthMethod.SshKey:
                if (string.IsNullOrWhiteSpace(_profile.SshKeyPath))
                    throw BackendException.AuthenticationFailed("Aucun fichier de clé privée n'est renseigné.");
                authMethods.Add(new PrivateKeyAuthenticationMethod(
                    _profile.Username, new PrivateKeyFile(_profile.SshKeyPath, _keyPassphrase)));
                if (!string.IsNullOrEmpty(_password))
                    authMethods.Add(new PasswordAuthenticationMethod(_profile.Username, _password));
                break;
            case AuthMethod.Anonymous:
                authMethods.Add(new PasswordAuthenticationMethod(
                    string.IsNullOrEmpty(_profile.Username) ? "anonymous" : _profile.Username, _password));
                break;
            default:
                authMethods.Add(new PasswordAuthenticationMethod(_profile.Username, _password));
                break;
        }

        var prefs = AppPreferences.Load();
        // SSH.NET 2024 : les propriétés ProxyType/ProxyHost/ProxyPort de ConnectionInfo sont read-only ;
        // le proxy se passe UNIQUEMENT via le constructeur surchargé.
        ConnectionInfo connectionInfo;
        if (prefs.ProxyEnabled && !string.IsNullOrWhiteSpace(prefs.ProxyHost))
        {
            SecurityValidator.ValidateHost(prefs.ProxyHost);
            SecurityValidator.ValidatePort(prefs.ProxyPort);
            var proxyType = string.Equals(prefs.ProxyType, "socks5", StringComparison.OrdinalIgnoreCase)
                ? ProxyTypes.Socks5
                : ProxyTypes.Http;
            connectionInfo = new ConnectionInfo(
                _profile.Host, _profile.Port, _profile.Username,
                proxyType, prefs.ProxyHost, prefs.ProxyPort, proxyUsername: null, proxyPassword: null,
                authMethods.ToArray())
            {
                Timeout = TimeSpan.FromSeconds(15),
            };
        }
        else
        {
            connectionInfo = new ConnectionInfo(_profile.Host, _profile.Port, _profile.Username, authMethods.ToArray())
            {
                Timeout = TimeSpan.FromSeconds(15),
            };
        }

        _hostKeyRefused = false;
        _verifiedHostKey = null;
        var ssh = new SshClient(connectionInfo);
        ssh.HostKeyReceived += OnHostKeyReceived;
        var sftp = new SftpClient(connectionInfo);
        // SftpClient ouvre une seconde connexion SSH : vérifier aussi sa clé d'hôte (anti-MITM).
        sftp.HostKeyReceived += OnSftpHostKeyReceived;
        try
        {
            await Task.Run(() => ssh.Connect(), ct).ConfigureAwait(false);
            await Task.Run(() => sftp.Connect(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException and not OperationCanceledException)
        {
            ssh.HostKeyReceived -= OnHostKeyReceived;
            sftp.HostKeyReceived -= OnSftpHostKeyReceived;
            try { ssh.Dispose(); } catch { /* best effort */ }
            try { sftp.Dispose(); } catch { /* best effort */ }
            if (_hostKeyRefused)
                throw BackendException.AuthenticationFailed("clé d'hôte refusée");
            throw TranslateConnectError(ex);
        }

        string defaultDir;
        try
        {
            var initial = string.IsNullOrWhiteSpace(_profile.InitialPath)
                ? null
                : RemotePathHelper.Normalize(_profile.InitialPath);
            var home = initial ?? await Task.Run(() => sftp.WorkingDirectory, ct).ConfigureAwait(false);
            defaultDir = string.IsNullOrEmpty(home) || home == "." ? "/" : RemotePathHelper.Normalize(home);
        }
        catch
        {
            defaultDir = string.IsNullOrWhiteSpace(_profile.InitialPath) ? "/" : RemotePathHelper.Normalize(_profile.InitialPath);
        }

        lock (_lifecycleLock)
        {
            _ssh = ssh;
            _sftp = sftp;
            DefaultDirectory = defaultDir;
        }
    }

    private void OnHostKeyReceived(object? sender, HostKeyEventArgs e)
    {
        try
        {
            // HostKeyEventArgs n'expose pas Host/Port en SSH.NET 2024 : on prend le profil.
            var decision = HostKeyStore.Verify(_profile.Host, _profile.Port, e.HostKey, e.HostKeyName);
            if (decision == HostKeyDecision.Trusted)
            {
                _verifiedHostKey = (byte[])e.HostKey.Clone();
                e.CanTrust = true;
                return;
            }

            var isMismatch = decision == HostKeyDecision.Mismatch;
            var challenge = new HostKeyChallenge
            {
                Host = _profile.Host,
                Port = _profile.Port,
                FingerprintSha256 = HostKeyStore.FingerprintSha256(e.HostKey),
                KeyType = e.HostKeyName,
                HostKey = e.HostKey,
                IsMismatch = isMismatch,
                PreviousFingerprint = isMismatch ? HostKeyStore.GetPreviousFingerprint(_profile.Host, _profile.Port) : null,
            };

            bool accept = false;
            var verifier = HostKeyVerifier;
            if (verifier != null)
                accept = verifier(challenge).GetAwaiter().GetResult();

            if (accept)
            {
                HostKeyStore.Trust(challenge);
                _verifiedHostKey = (byte[])e.HostKey.Clone();
                e.CanTrust = true;
            }
            else
            {
                _hostKeyRefused = true;
                e.CanTrust = false;
            }
        }
        catch
        {
            _hostKeyRefused = true;
            e.CanTrust = false;
        }
    }

    private void OnSftpHostKeyReceived(object? sender, HostKeyEventArgs e)
    {
        var expected = _verifiedHostKey;
        if (expected != null && e.HostKey.AsSpan().SequenceEqual(expected))
        {
            e.CanTrust = true;
            return;
        }
        _hostKeyRefused = true;
        e.CanTrust = false;
    }

    private static BackendException TranslateConnectError(Exception ex) => ex switch
    {
        SshAuthenticationException a => BackendException.AuthenticationFailed(a.Message),
        SshConnectionException c => BackendException.ConnectionFailed(c.Message),
        SshOperationTimeoutException t => BackendException.ConnectionFailed("Délai de connexion dépassé : " + t.Message),
        _ => BackendException.ConnectionFailed(ex.Message),
    };

    private BackendException Translate(Exception ex, string path) => ex switch
    {
        OperationCanceledException => BackendException.Cancelled("Opération annulée."),
        SftpPathNotFoundException => BackendException.NotFound(path),
        SshException s when s.Message.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
            => BackendException.PermissionDenied(path),
        SshException s => BackendException.OperationFailed(s.Message),
        _ => BackendException.OperationFailed(ex.Message),
    };

    public Task DisconnectAsync()
    {
        lock (_lifecycleLock)
        {
            try { if (_sftp is { IsConnected: true }) _sftp.Disconnect(); } catch { /* best effort */ }
            try { _sftp?.Dispose(); } catch { /* best effort */ }
            try { if (_ssh is { IsConnected: true }) _ssh.Disconnect(); } catch { /* best effort */ }
            try { _ssh?.Dispose(); } catch { /* best effort */ }
            _sftp = null;
            _ssh = null;
        }
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ listing / fs ops

    public async Task<IReadOnlyList<FileItem>> ListDirectoryAsync(string path, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        IReadOnlyList<Renci.SshNet.Sftp.ISftpFile> entries;
        try
        {
            entries = await Task.Run(() => Sftp.ListDirectory(norm).ToList(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }

        var result = new List<FileItem>(entries.Count);
        foreach (var f in entries)
        {
            if (f.Name is "." or "..") continue;
            if (!SecurityValidator.IsSafeSingleEntryName(f.Name)) continue;

            var attrs = f.Attributes;
            // SSH.NET 2024 : SftpFileAttributes.Permissions est internal ; on reconstruit le
            // mode POSIX depuis les 9 bits publics (Owner/Group/Others x Read/Write/Execute).
            int mode = 0;
            if (attrs.OwnerCanRead) mode |= 0x100;
            if (attrs.OwnerCanWrite) mode |= 0x80;
            if (attrs.OwnerCanExecute) mode |= 0x40;
            if (attrs.GroupCanRead) mode |= 0x20;
            if (attrs.GroupCanWrite) mode |= 0x10;
            if (attrs.GroupCanExecute) mode |= 0x08;
            if (attrs.OthersCanRead) mode |= 0x04;
            if (attrs.OthersCanWrite) mode |= 0x02;
            if (attrs.OthersCanExecute) mode |= 0x01;
            int? posix = mode & 0x1FF;
            string permString = PosixModeToString(mode);

            var itemPath = RemotePathHelper.Joining(norm, f.Name);
            string? linkTarget = null;
            if (f.IsSymbolicLink)
            {
                // SSH.NET 2024 n'a pas SftpClient.ReadLink : on résout la cible via le canal
                // exec (readlink), comme pour les sommes de contrôle. Échec => null.
                try
                {
                    linkTarget = await Task.Run(() =>
                    {
                        using var cmd = Ssh.RunCommand("readlink -- " + PosixQuote(itemPath));
                        cmd.Execute();
                        return cmd.ExitStatus == 0 && !string.IsNullOrWhiteSpace(cmd.Result)
                            ? cmd.Result.Trim()
                            : null;
                    }, ct).ConfigureAwait(false);
                }
                catch { /* best effort */ }
            }

            result.Add(new FileItem
            {
                Name = f.Name,
                Path = itemPath,
                IsDirectory = f.IsDirectory,
                IsSymlink = f.IsSymbolicLink,
                SymlinkTarget = linkTarget,
                Size = f.IsDirectory ? 0 : attrs.Size,
                ModificationDate = attrs.LastWriteTimeUtc,
                PermissionsString = permString,
                PosixPermissions = posix,
                Owner = attrs.UserId.ToString(),
                Group = attrs.GroupId.ToString(),
                IsHidden = f.Name.StartsWith('.'),
            });
        }
        return result;
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        try
        {
            await Task.Run(() =>
            {
                var current = "";
                foreach (var part in norm.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    current += "/" + part;
                    if (!Sftp.Exists(current))
                        Sftp.CreateDirectory(current);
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
            Sftp.Delete(path);
            return;
        }
        foreach (var f in Sftp.ListDirectory(path))
        {
            if (f.Name is "." or "..") continue;
            if (!SecurityValidator.IsSafeSingleEntryName(f.Name)) continue;
            var childPath = RemotePathHelper.Joining(path, f.Name);
            if (f.IsDirectory && !f.IsSymbolicLink)
                DeleteRecursive(childPath, true);
            else
                Sftp.Delete(childPath);
        }
        Sftp.DeleteDirectory(path);
    }

    public async Task RenameItemAsync(string oldPath, string newPath, CancellationToken ct = default)
    {
        var oldNorm = RemotePathHelper.Normalize(oldPath);
        var newNorm = RemotePathHelper.Normalize(newPath);
        try
        {
            await Task.Run(() => Sftp.RenameFile(oldNorm, newNorm), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, oldNorm);
        }
    }

    public async Task ChangePermissionsAsync(string path, int posixMode, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        try
        {
            await Task.Run(() => Sftp.ChangePermissions(norm, (short)(posixMode & 0xFFF)), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }
    }

    // ------------------------------------------------------------------ transfers

    private Stream Throttle(Stream stream)
    {
        var kb = AppPreferences.Load().BandwidthLimitKBps;
        return kb > 0 ? new RateLimitedStream(stream, (long)kb * 1024) : stream;
    }

    public async Task DownloadFileAsync(string remotePath, string localPath, long expectedSize, bool resume, DateTime? remoteModificationDate, CancellationToken ct, IProgress<TransferProgress>? progress = null)
    {
        var norm = RemotePathHelper.Normalize(remotePath);
        var dir = Path.GetDirectoryName(localPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        long offset = 0;
        if (resume && File.Exists(localPath))
        {
            var len = new FileInfo(localPath).Length;
            if (expectedSize > 0 && len >= expectedSize)
            {
                progress?.Report(new TransferProgress(expectedSize, expectedSize));
                ApplyRemoteDate(localPath, remoteModificationDate);
                return;
            }
            if (len > 0) offset = len;
        }

        SftpFileStream remote;
        try
        {
            remote = await Task.Run(() => Sftp.OpenRead(norm), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }

        try
        {
            long total = expectedSize > 0 ? expectedSize : remote.Length;
            if (offset > 0)
                await Task.Run(() => remote.Seek(offset, SeekOrigin.Begin), ct).ConfigureAwait(false);

            var fileMode = offset > 0 ? FileMode.OpenOrCreate : FileMode.Create;
            await using var local = new FileStream(localPath, fileMode, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous);
            if (offset > 0) local.Seek(offset, SeekOrigin.Begin);

            Stream limited = Throttle(remote);
            var buffer = new byte[CopyBufferSize];
            long transferred = offset;
            int read;
            while ((read = await limited.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                transferred += read;
                progress?.Report(new TransferProgress(transferred, total));
            }
            await local.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            remote.Dispose();
        }

        Quarantine.MarkOfTheWeb(localPath);
        ApplyRemoteDate(localPath, remoteModificationDate);
    }

    public async Task UploadFileAsync(string localPath, string remotePath, bool resume, DateTime? sourceModificationDate, CancellationToken ct, IProgress<TransferProgress>? progress = null)
    {
        var norm = RemotePathHelper.Normalize(remotePath);
        var localSize = new FileInfo(localPath).Length;

        long offset = 0;
        if (resume)
        {
            try
            {
                var remoteSize = await Task.Run(() => Sftp.GetAttributes(norm).Size, ct).ConfigureAwait(false);
                if (remoteSize > 0 && remoteSize < localSize) offset = remoteSize;
            }
            catch { /* file absent côté serveur : upload complet */ }
        }

        await using var local = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (offset > 0) local.Seek(offset, SeekOrigin.Begin);

        SftpFileStream remote;
        try
        {
            var remoteMode = offset > 0 ? FileMode.OpenOrCreate : FileMode.Create;
            remote = await Task.Run(() => Sftp.Open(norm, remoteMode, FileAccess.Write), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }

        try
        {
            if (offset > 0)
                await Task.Run(() => remote.Seek(offset, SeekOrigin.Begin), ct).ConfigureAwait(false);

            Stream limited = Throttle(remote);
            var buffer = new byte[CopyBufferSize];
            long transferred = offset;
            int read;
            while ((read = await local.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                await limited.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                transferred += read;
                progress?.Report(new TransferProgress(transferred, localSize));
            }
        }
        finally
        {
            remote.Dispose();
        }

        if (sourceModificationDate.HasValue)
        {
            var utc = sourceModificationDate.Value.ToUniversalTime();
            var applied = false;
            try
            {
                await Task.Run(() => Sftp.SetLastWriteTimeUtc(norm, utc), ct).ConfigureAwait(false);
                applied = true;
            }
            catch { /* certains serveurs ne supportent pas SSH_FXP_SETSTAT sur l'heure : fallback touch */ }
            if (!applied)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        using var cmd = Ssh.RunCommand("touch -d @" + new DateTimeOffset(utc).ToUnixTimeSeconds() + " -- " + PosixQuote(norm));
                        cmd.Execute();
                    }, ct).ConfigureAwait(false);
                }
                catch { /* best effort */ }
            }
        }
    }

    private static void ApplyRemoteDate(string localPath, DateTime? remoteModificationDate)
    {
        if (remoteModificationDate.HasValue)
        {
            try { File.SetLastWriteTimeUtc(localPath, remoteModificationDate.Value.ToUniversalTime()); } catch { /* best effort */ }
        }
    }

    // ------------------------------------------------------------------ checksum

    public async Task<string?> GetRemoteChecksumAsync(string path, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        // The path is single-quoted POSIX-side because the server executes this
        // through its own shell ("exec" channel), never through a local shell.
        var command = "sha256sum -- " + PosixQuote(norm);
        try
        {
            var (exitStatus, stdout, _) = await Task.Run(() =>
            {
                using var cmd = Ssh.RunCommand(command);
                cmd.Execute();
                return (cmd.ExitStatus, cmd.Result, cmd.Error);
            }, ct).ConfigureAwait(false);
            return exitStatus == 0 ? ParseSha256SumLine(stdout) : null;
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw Translate(ex, norm);
        }
    }

    /// <summary>Parses the first line of `sha256sum` output ("&lt;64 hex chars&gt;  &lt;path&gt;"). Testable.</summary>
    public static string? ParseSha256SumLine(string output)
    {
        if (string.IsNullOrEmpty(output)) return null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 64) continue;
            var hex = line.Substring(0, 64);
            bool allHex = true;
            foreach (var c in hex)
            {
                if (!Uri.IsHexDigit(c)) { allHex = false; break; }
            }
            if (allHex) return hex.ToLowerInvariant();
        }
        return null;
    }

    /// <summary>POSIX single-quote escaping: ' → '\'' .</summary>
    public static string PosixQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    internal static string PosixModeToString(int mode)
    {
        var chars = new char[9];
        chars[0] = (mode & 0x100) != 0 ? 'r' : '-';
        chars[1] = (mode & 0x80) != 0 ? 'w' : '-';
        chars[2] = (mode & 0x40) != 0 ? 'x' : '-';
        chars[3] = (mode & 0x20) != 0 ? 'r' : '-';
        chars[4] = (mode & 0x10) != 0 ? 'w' : '-';
        chars[5] = (mode & 0x8) != 0 ? 'x' : '-';
        chars[6] = (mode & 0x4) != 0 ? 'r' : '-';
        chars[7] = (mode & 0x2) != 0 ? 'w' : '-';
        chars[8] = (mode & 0x1) != 0 ? 'x' : '-';
        return new string(chars);
    }
}

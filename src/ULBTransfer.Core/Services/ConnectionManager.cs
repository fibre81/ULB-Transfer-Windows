using ULBTransfer.Core.Models;
using System.Collections.Concurrent;

namespace ULBTransfer.Core.Services;

/// <summary>
/// Keeps one <see cref="IFileBackend"/> per remote connection profile, holds session
/// passwords in memory only (persisted to <see cref="CredentialStore"/> only when the
/// user asked for it), and auto-reconnects with exponential backoff when
/// <see cref="AppPreferences.AutoReconnect"/> is enabled. Never logs secrets.
/// </summary>
public sealed class ConnectionManager
{
    // Singleton partagé du backend local (LocalFileBackend n'expose pas de Shared : on le garde ici).
    private static readonly IFileBackend LocalBackend = new LocalFileBackend();

    private readonly ConcurrentDictionary<Guid, IFileBackend> _backends = new();
    private readonly ConcurrentDictionary<Guid, string> _sessionPasswords = new();
    private readonly ConcurrentDictionary<Guid, Task<IFileBackend>> _inFlight = new();
    private readonly List<ConnectionProfile> _activeProfiles = new();
    private readonly object _profilesLock = new();

    /// <summary>UI hook used by <see cref="SftpBackend"/> to validate unknown/mismatching host keys.</summary>
    public Func<HostKeyChallenge, Task<bool>>? HostKeyVerifier { get; set; }

    public IReadOnlyList<ConnectionProfile> ActiveProfiles
    {
        get { lock (_profilesLock) return _activeProfiles.ToList(); }
    }

    public IFileBackend? BackendFor(PaneEndpoint endpoint) => endpoint switch
    {
        PaneEndpoint.LocalEndpoint => LocalBackend,
        PaneEndpoint.RemoteEndpoint remote => _backends.TryGetValue(remote.Profile.Id, out var backend) ? backend : null,
        _ => null,
    };

    /// <summary>Test seam (InternalsVisibleTo tests): registers a fake backend for a remote profile.</summary>
    internal void RegisterBackendForTesting(IFileBackend backend)
    {
        if (backend.Endpoint is PaneEndpoint.RemoteEndpoint remote)
            _backends[remote.Profile.Id] = backend;
    }

    public async Task<IFileBackend> ConnectAsync(ConnectionProfile profile, string? password, bool savePasswordToKeychain, CancellationToken ct = default)
    {
        string resolvedPassword;
        if (!string.IsNullOrEmpty(password))
        {
            resolvedPassword = password;
            _sessionPasswords[profile.Id] = password;
            if (savePasswordToKeychain)
                CredentialStore.SavePassword(profile.Id, password);
        }
        else if (_sessionPasswords.TryGetValue(profile.Id, out var cached))
        {
            resolvedPassword = cached;
        }
        else if (CredentialStore.LoadPassword(profile.Id) is { } stored)
        {
            resolvedPassword = stored;
            _sessionPasswords[profile.Id] = stored;
        }
        else
        {
            resolvedPassword = "";
        }

        if (_backends.TryGetValue(profile.Id, out var existing))
            return existing;

        // Deduplicate concurrent connection attempts for the same profile.
        if (_inFlight.TryGetValue(profile.Id, out var inFlight))
            return await inFlight.WaitAsync(ct).ConfigureAwait(false);

        SecurityValidator.ValidateHost(profile.Host);
        SecurityValidator.ValidatePort(profile.Port);
        SecurityValidator.ValidateUsername(profile.Username);

        var certificatePassphrase = CredentialStore.LoadCertificatePassphrase(profile.Id) ?? "";

        IFileBackend backend = profile.Protocol switch
        {
            // En mode SshKey, le secret saisi déchiffre la clé privée et ne doit jamais être
            // envoyé comme mot de passe SSH sur le réseau.
            TransferProtocol.Sftp when profile.AuthMethod == AuthMethod.SshKey
                => new SftpBackend(profile, password: "", keyPassphrase: resolvedPassword) { HostKeyVerifier = HostKeyVerifier },
            TransferProtocol.Sftp => new SftpBackend(profile, resolvedPassword) { HostKeyVerifier = HostKeyVerifier },
            TransferProtocol.Ftp or TransferProtocol.FtpsExplicit or TransferProtocol.FtpsImplicit
                => new FtpBackend(profile, resolvedPassword, certificatePassphrase),
            TransferProtocol.WebDav or TransferProtocol.WebDavs
                => new WebDavBackend(profile, resolvedPassword, certificatePassphrase),
            _ => LocalBackend,
        };

        var warning = profile.AllowInsecureTls
            || profile.Protocol is TransferProtocol.Ftp or TransferProtocol.WebDav;
        ActivityLogStore.Instance.Log(
            warning ? LogLevel.Warning : LogLevel.Security,
            profile.Protocol.ToString(),
            $"Connexion à {profile.Host}:{profile.Port}…");

        var task = Task.Run(async () =>
        {
            await backend.ConnectAsync(ct).ConfigureAwait(false);
            return backend;
        }, ct);
        _inFlight[profile.Id] = task;

        try
        {
            var connected = await task.WaitAsync(ct).ConfigureAwait(false);
            _inFlight.TryRemove(profile.Id, out _);
            _backends[profile.Id] = connected;
            lock (_profilesLock)
            {
                if (!_activeProfiles.Any(p => p.Id == profile.Id))
                    _activeProfiles.Add(profile);
            }
            ActivityLogStore.Instance.Log(LogLevel.Success, profile.Protocol.ToString(), $"Connecté à {profile.Host}:{profile.Port}.");
            return connected;
        }
        catch (Exception ex)
        {
            _inFlight.TryRemove(profile.Id, out _);
            try { await backend.DisconnectAsync().ConfigureAwait(false); } catch { /* best effort */ }
            ActivityLogStore.Instance.Log(LogLevel.Error, profile.Protocol.ToString(), $"Échec de connexion à {profile.Host}:{profile.Port} : {ex.Message}");
            throw;
        }
    }

    public async Task DisconnectAsync(Guid connectionId)
    {
        if (_inFlight.TryRemove(connectionId, out var inFlight))
        {
            try { await inFlight.WaitAsync(CancellationToken.None).ConfigureAwait(false); } catch { /* cancelled or failed */ }
        }
        if (_backends.TryRemove(connectionId, out var backend))
        {
            try { await backend.DisconnectAsync().ConfigureAwait(false); } catch { /* best effort */ }
        }
        _sessionPasswords.TryRemove(connectionId, out _);
        lock (_profilesLock) _activeProfiles.RemoveAll(p => p.Id == connectionId);
    }

    public async Task DisconnectAllAsync()
    {
        var all = _backends.Values.ToList();
        _backends.Clear();
        _inFlight.Clear();
        lock (_profilesLock) _activeProfiles.Clear();
        _sessionPasswords.Clear();
        foreach (var backend in all)
        {
            try { await backend.DisconnectAsync().ConfigureAwait(false); } catch { /* best effort */ }
        }
    }

    public string CachedPassword(Guid connectionId) =>
        _sessionPasswords.TryGetValue(connectionId, out var mem)
            ? mem
            : CredentialStore.LoadPassword(connectionId) ?? "";

    /// <summary>
    /// Returns the backend for an endpoint, reconnecting automatically (exponential backoff
    /// 1, 2, 4, 8, 16s capped at 30s) when missing and <see cref="AppPreferences.AutoReconnect"/>
    /// is enabled. Local endpoints always return the shared local backend.
    /// </summary>
    public async Task<IFileBackend> EnsureBackendAsync(PaneEndpoint endpoint, int maxAttempts = 5, CancellationToken ct = default)
    {
        if (BackendFor(endpoint) is { } existing)
            return existing;
        if (endpoint is not PaneEndpoint.RemoteEndpoint remote)
            return LocalBackend;

        var profile = remote.Profile;
        var autoReconnect = AppPreferences.Load().AutoReconnect;
        Exception? lastError = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                return await ConnectAsync(profile, CachedPassword(profile.Id), savePasswordToKeychain: false, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                if (!autoReconnect || attempt >= maxAttempts) break;
                int delaySeconds = Math.Min(30, 1 << (attempt - 1)); // 1, 2, 4, 8, 16s
                ActivityLogStore.Instance.Log(
                    LogLevel.Warning,
                    profile.Protocol.ToString(),
                    $"Reconnexion automatique à {profile.Host} dans {delaySeconds}s (tentative {attempt}/{maxAttempts})…");
                try { await Task.Delay(TimeSpan.FromSeconds(delaySeconds), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
            }
        }
        throw lastError ?? BackendException.ConnectionFailed($"Reconnexion impossible après {maxAttempts} tentatives.");
    }
}

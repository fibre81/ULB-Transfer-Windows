using ULBTransfer.Core.Models;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;

namespace ULBTransfer.Core.Services;

/// <summary>
/// WebDAV / WebDAVS backend on a raw <see cref="HttpClient"/> (PROPFIND / MKCOL / DELETE /
/// MOVE / GET / PUT). TLS 1.2+ enforced; certificate validation is strict unless
/// <see cref="ConnectionProfile.AllowInsecureTls"/>, in which case the certificate is
/// accepted only when the request host matches the profile host. Optional PKCS#12
/// client certificate for mutual TLS. On redirects, the Authorization header is
/// stripped whenever the target is not same-origin (see <see cref="WebDavRedirectPolicy"/>).
/// WebDAV cannot report a remote checksum: <see cref="GetRemoteChecksumAsync"/> returns null.
/// </summary>
public sealed class WebDavBackend : IFileBackend
{
    private const int CopyBufferSize = 256 * 1024;
    private static readonly XNamespace Dav = "DAV:";

    private readonly ConnectionProfile _profile;
    private readonly string _password;
    private readonly string _clientCertificatePassphrase;
    private readonly string _scheme;
    private HttpClient? _http;
    private X509Certificate2? _clientCert;
    private Uri _baseUri = new("http://localhost/");

    public PaneEndpoint Endpoint { get; }
    public string DefaultDirectory { get; private set; } = "/";

    public WebDavBackend(ConnectionProfile profile, string password, string clientCertificatePassphrase = "")
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _password = password ?? "";
        _clientCertificatePassphrase = clientCertificatePassphrase ?? "";
        _scheme = profile.Protocol == TransferProtocol.WebDavs ? "https" : "http";
        Endpoint = new PaneEndpoint.RemoteEndpoint(profile);
    }

    private HttpClient Http => _http ?? throw BackendException.ConnectionFailed("Session WebDAV non connectée.");

    /// <summary>Flags a downloaded file with Mark of the Web (Zone.Identifier) so Windows SmartScreen/Gatekeeper-equivalent prompts before opening it.</summary>
    public static void MarkDownloadedFileForQuarantine(string localPath) => Quarantine.MarkOfTheWeb(localPath);

    // ------------------------------------------------------------------ connect

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        SecurityValidator.ValidateHost(_profile.Host);
        SecurityValidator.ValidatePort(_profile.Port);
        SecurityValidator.ValidateUsername(_profile.Username);

        var hostForUrl = SecurityValidator.UrlHostString(SecurityValidator.ValidateHost(_profile.Host));
        _baseUri = new Uri($"{_scheme}://{hostForUrl}:{_profile.Port}/");

        var socks = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, // redirects are followed manually by the strip handler
            UseProxy = false,
            SslOptions =
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            },
        };
        if (_profile.AllowInsecureTls)
        {
            // Accept any certificate ONLY when the TLS handshake targets the expected profile host:
            // on SocketsHttpHandler, sender is SslStream (never HttpRequestMessage).
            var expectedHost = SecurityValidator.ValidateHost(_profile.Host);
            socks.SslOptions.RemoteCertificateValidationCallback = (sender, _, _, errors) =>
            {
                if (errors == SslPolicyErrors.None) return true;
                return sender is SslStream ssl
                    && !string.IsNullOrEmpty(ssl.TargetHostName)
                    && string.Equals(ssl.TargetHostName, expectedHost, StringComparison.OrdinalIgnoreCase);
            };
        }
        if (!string.IsNullOrWhiteSpace(_profile.ClientCertificatePath))
        {
            try
            {
                _clientCert?.Dispose();
                _clientCert = X509CertificateLoader.LoadPkcs12FromFile(
                    _profile.ClientCertificatePath, _clientCertificatePassphrase, X509KeyStorageFlags.UserKeySet);
                socks.SslOptions.ClientCertificates ??= new X509CertificateCollection();
                socks.SslOptions.ClientCertificates.Add(_clientCert);
            }
            catch (Exception ex)
            {
                throw BackendException.AuthenticationFailed("Certificat client illisible : " + ex.Message);
            }
        }

        var prefs = AppPreferences.Load();
        if (prefs.ProxyEnabled && !string.IsNullOrWhiteSpace(prefs.ProxyHost))
        {
            SecurityValidator.ValidateHost(prefs.ProxyHost);
            SecurityValidator.ValidatePort(prefs.ProxyPort);
            var proxyScheme = string.Equals(prefs.ProxyType, "socks5", StringComparison.OrdinalIgnoreCase) ? "socks5" : "http";
            socks.Proxy = new WebProxy($"{proxyScheme}://{prefs.ProxyHost}:{prefs.ProxyPort}");
            socks.UseProxy = true;
        }

        var strip = new StripAuthOnCrossOriginRedirectHandler(_profile.Host, _scheme, _profile.Port)
        {
            InnerHandler = socks,
        };
        _http = new HttpClient(strip) { Timeout = Timeout.InfiniteTimeSpan };

        // Probe with a Depth:0 PROPFIND to validate credentials and resolve the default directory.
        var initial = string.IsNullOrWhiteSpace(_profile.InitialPath) ? "/" : RemotePathHelper.Normalize(_profile.InitialPath);
        try
        {
            using var probe = NewRequest(new HttpMethod("PROPFIND"), initial);
            probe.Headers.Add("Depth", "0");
            probe.Content = new StringContent(PropfindBody, Encoding.UTF8, "application/xml");
            using var resp = await _http.SendAsync(probe, ct).ConfigureAwait(false);
            if (!IsDavSuccess(resp.StatusCode))
                throw DavError(resp, initial);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            try { _http.Dispose(); } catch { /* best effort */ }
            _http = null;
            throw Translate(ex, initial);
        }

        DefaultDirectory = initial;
    }

    private static bool IsDavSuccess(HttpStatusCode code) =>
        (int)code is >= 200 and < 300 || code == HttpStatusCode.MultiStatus;

    private BackendException DavError(HttpResponseMessage resp, string path) => resp.StatusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => BackendException.AuthenticationFailed($"Accès refusé ({(int)resp.StatusCode}) : {path}"),
        HttpStatusCode.NotFound => BackendException.NotFound(path),
        _ => BackendException.OperationFailed($"Réponse {(int)resp.StatusCode} pour {path}"),
    };

    private BackendException Translate(Exception ex, string path) => ex switch
    {
        OperationCanceledException => BackendException.Cancelled("Opération annulée."),
        BackendException => (BackendException)ex,
        HttpRequestException h when h.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            => BackendException.AuthenticationFailed(path),
        HttpRequestException h => BackendException.ConnectionFailed(h.Message),
        _ => BackendException.OperationFailed(ex.Message),
    };

    public Task DisconnectAsync()
    {
        try { _http?.Dispose(); } catch { /* best effort */ }
        _http = null;
        try { _clientCert?.Dispose(); } catch { /* best effort */ }
        _clientCert = null;
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ helpers

    private HttpRequestMessage NewRequest(HttpMethod method, string remotePath)
    {
        var request = new HttpRequestMessage(method, RemoteUri(remotePath));
        if (_profile.AuthMethod != AuthMethod.Anonymous)
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_profile.Username}:{_password}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        return request;
    }

    private Uri RemoteUri(string remotePath)
    {
        var norm = RemotePathHelper.Normalize(remotePath);
        var rel = norm.TrimStart('/');
        if (rel.Length == 0) return _baseUri;
        var escaped = string.Join("/", rel.Split('/').Select(Uri.EscapeDataString));
        return new Uri(_baseUri, escaped);
    }

    private static string PropfindBody =>
        """
        <?xml version="1.0" encoding="utf-8"?>
        <D:propfind xmlns:D="DAV:">
          <D:prop>
            <D:displayname/>
            <D:getcontentlength/>
            <D:getlastmodified/>
            <D:resourcetype/>
            <D:getetag/>
          </D:prop>
        </D:propfind>
        """;

    private Stream Throttle(Stream stream)
    {
        var kb = AppPreferences.Load().BandwidthLimitKBps;
        return kb > 0 ? new RateLimitedStream(stream, (long)kb * 1024) : stream;
    }

    // ------------------------------------------------------------------ listing / fs ops

    public async Task<IReadOnlyList<FileItem>> ListDirectoryAsync(string path, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        string xml;
        using (var req = NewRequest(new HttpMethod("PROPFIND"), norm))
        {
            req.Headers.Add("Depth", "1");
            req.Content = new StringContent(PropfindBody, Encoding.UTF8, "application/xml");
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!IsDavSuccess(resp.StatusCode))
                throw DavError(resp, norm);
            xml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }

        var items = new List<FileItem>();
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { throw BackendException.OperationFailed("Réponse PROPFIND illisible (XML invalide)."); }

        foreach (var response in doc.Descendants(Dav + "response"))
        {
            var href = response.Element(Dav + "href")?.Value;
            if (string.IsNullOrEmpty(href)) continue;

            string pathPart;
            if (Uri.TryCreate(href, UriKind.Absolute, out var absolute))
                pathPart = Uri.UnescapeDataString(absolute.AbsolutePath);
            else
                pathPart = Uri.UnescapeDataString(href);
            var itemPath = RemotePathHelper.Normalize(pathPart);
            if (string.Equals(itemPath.TrimEnd('/'), norm.TrimEnd('/'), StringComparison.Ordinal))
                continue; // skip the collection itself

            var prop = response.Elements(Dav + "propstat")
                .FirstOrDefault(ps => (ps.Element(Dav + "status")?.Value ?? "").Contains("200", StringComparison.Ordinal))
                ?.Element(Dav + "prop");

            var name = prop?.Element(Dav + "displayname")?.Value;
            if (string.IsNullOrEmpty(name)) name = RemotePathHelper.LastComponent(itemPath);
            if (!SecurityValidator.IsSafeSingleEntryName(name)) continue;

            bool isDir = prop?.Element(Dav + "resourcetype")?.Element(Dav + "collection") != null;
            long size = 0;
            var lenStr = prop?.Element(Dav + "getcontentlength")?.Value;
            if (!isDir && long.TryParse(lenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var len)) size = len;

            DateTime? modified = null;
            var lm = prop?.Element(Dav + "getlastmodified")?.Value;
            if (!string.IsNullOrEmpty(lm) &&
                DateTimeOffset.TryParse(lm, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
                modified = dto.UtcDateTime;

            items.Add(new FileItem
            {
                Name = name,
                Path = itemPath,
                IsDirectory = isDir,
                IsSymlink = false,
                SymlinkTarget = null,
                Size = isDir ? 0 : size,
                ModificationDate = modified,
                PermissionsString = "",
                PosixPermissions = null,
                Owner = "",
                Group = "",
                IsHidden = name.StartsWith('.'),
            });
        }
        return items;
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        using var req = NewRequest(new HttpMethod("MKCOL"), norm);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        // 201 Created, 200 OK, 405 Method Not Allowed = already exists: all acceptable.
        if (!IsDavSuccess(resp.StatusCode) && resp.StatusCode != HttpStatusCode.MethodNotAllowed)
            throw DavError(resp, norm);
    }

    public async Task DeleteItemAsync(string path, bool isDirectory, CancellationToken ct = default)
    {
        var norm = RemotePathHelper.Normalize(path);
        if (norm == "/")
            throw BackendException.OperationFailed("Suppression de la racine interdite.");
        using var req = NewRequest(HttpMethod.Delete, norm);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (!IsDavSuccess(resp.StatusCode))
            throw DavError(resp, norm);
    }

    public async Task RenameItemAsync(string oldPath, string newPath, CancellationToken ct = default)
    {
        var oldNorm = RemotePathHelper.Normalize(oldPath);
        var newNorm = RemotePathHelper.Normalize(newPath);
        using var req = NewRequest(new HttpMethod("MOVE"), oldNorm);
        req.Headers.TryAddWithoutValidation("Destination", RemoteUri(newNorm).AbsoluteUri);
        req.Headers.TryAddWithoutValidation("Overwrite", "T");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (!IsDavSuccess(resp.StatusCode))
            throw DavError(resp, oldNorm);
    }

    public Task ChangePermissionsAsync(string path, int posixMode, CancellationToken ct = default) =>
        throw BackendException.Unsupported("Les permissions POSIX ne sont pas modifiables en WebDAV (PROPPATCH non standard).");

    // ------------------------------------------------------------------ transfers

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
            if (len > 0 && (expectedSize <= 0 || len < expectedSize)) offset = len;
        }

        using var req = NewRequest(HttpMethod.Get, norm);
        if (offset > 0)
            req.Headers.Range = new RangeHeaderValue(offset, null);

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.OK && resp.StatusCode != HttpStatusCode.PartialContent)
            throw DavError(resp, norm);

        // Si le serveur ignore l'en-tête Range et renvoie 200 OK, repartir de l'offset 0 et tronquer.
        if (resp.StatusCode == HttpStatusCode.OK)
            offset = 0;

        long total = expectedSize > 0 ? expectedSize : (resp.Content.Headers.ContentLength ?? 0);
        await using var remote = Throttle(await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false));
        var fileMode = offset > 0 ? FileMode.OpenOrCreate : FileMode.Create;
        await using var local = new FileStream(localPath, fileMode, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous);
        if (offset > 0) local.Seek(offset, SeekOrigin.Begin);

        var buffer = new byte[CopyBufferSize];
        long transferred = offset;
        int read;
        while ((read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            transferred += read;
            progress?.Report(new TransferProgress(transferred, total));
        }
        await local.FlushAsync(ct).ConfigureAwait(false);

        Quarantine.MarkOfTheWeb(localPath);
        ApplyRemoteDate(localPath, remoteModificationDate);
    }

    public async Task UploadFileAsync(string localPath, string remotePath, bool resume, DateTime? sourceModificationDate, CancellationToken ct, IProgress<TransferProgress>? progress = null)
    {
        var norm = RemotePathHelper.Normalize(remotePath);
        var localSize = new FileInfo(localPath).Length;

        long offset = 0;
        if (resume && localSize > 0)
        {
            try
            {
                using var probe = NewRequest(new HttpMethod("PROPFIND"), norm);
                probe.Headers.Add("Depth", "0");
                probe.Content = new StringContent(PropfindBody, Encoding.UTF8, "application/xml");
                using var probeResp = await Http.SendAsync(probe, ct).ConfigureAwait(false);
                if (IsDavSuccess(probeResp.StatusCode))
                {
                    var xml = await probeResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    var lenStr = XDocument.Parse(xml).Descendants(Dav + "getcontentlength").FirstOrDefault()?.Value;
                    if (long.TryParse(lenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var remoteSize)
                        && remoteSize > 0 && remoteSize < localSize)
                        offset = remoteSize;
                }
            }
            catch { /* pas de resume possible : PUT complet */ }
        }

        await using var raw = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (offset > 0) raw.Seek(offset, SeekOrigin.Begin);

        Stream content = Throttle(raw);
        using var requestContent = new StreamContent(content, CopyBufferSize);
        requestContent.Headers.ContentLength = localSize - offset;
        if (offset > 0)
            requestContent.Headers.ContentRange = new ContentRangeHeaderValue(offset, localSize - 1, localSize);

        using var req = NewRequest(HttpMethod.Put, norm);
        req.Content = requestContent;
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);

        if (!IsDavSuccess(resp.StatusCode) && offset > 0)
        {
            // Server rejected the ranged PUT: retry with a full overwrite.
            await using var full = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var fullContent = new StreamContent(Throttle(full), CopyBufferSize);
            fullContent.Headers.ContentLength = localSize;
            using var retry = NewRequest(HttpMethod.Put, norm);
            retry.Content = fullContent;
            using var retryResp = await Http.SendAsync(retry, ct).ConfigureAwait(false);
            if (!IsDavSuccess(retryResp.StatusCode))
                throw DavError(retryResp, norm);
        }
        else if (!IsDavSuccess(resp.StatusCode))
        {
            throw DavError(resp, norm);
        }

        long transferred = localSize;
        progress?.Report(new TransferProgress(transferred, localSize));
        // WebDAV has no standard way to set the remote mtime; sourceModificationDate is ignored here.
    }

    private static void ApplyRemoteDate(string localPath, DateTime? remoteModificationDate)
    {
        if (remoteModificationDate.HasValue)
        {
            try { File.SetLastWriteTimeUtc(localPath, remoteModificationDate.Value.ToUniversalTime()); } catch { /* best effort */ }
        }
    }

    public Task<string?> GetRemoteChecksumAsync(string path, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);

    // ------------------------------------------------------------------ redirect policy

    /// <summary>Same-origin check used to decide whether the Authorization header may follow a redirect.</summary>
    public static class WebDavRedirectPolicy
    {
        public static bool IsSameOrigin(Uri? url, string expectedHost, string expectedScheme, int expectedPort)
        {
            if (url == null || !url.IsAbsoluteUri) return false;
            if (!string.Equals(url.Scheme, expectedScheme, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(url.Host, expectedHost, StringComparison.OrdinalIgnoreCase)) return false;
            int urlPort = url.IsDefaultPort
                ? string.Equals(url.Scheme, "https", StringComparison.OrdinalIgnoreCase) ? 443 : 80
                : url.Port;
            return urlPort == expectedPort;
        }
    }

    /// <summary>
    /// Follows redirects manually (the inner handler has AllowAutoRedirect = false) and
    /// strips the Authorization header whenever the redirect target is not same-origin,
    /// so Basic credentials are never leaked to another host.
    /// </summary>
    private sealed class StripAuthOnCrossOriginRedirectHandler : DelegatingHandler
    {
        private readonly string _host;
        private readonly string _scheme;
        private readonly int _port;

        public StripAuthOnCrossOriginRedirectHandler(string host, string scheme, int port)
        {
            _host = host;
            _scheme = scheme;
            _port = port;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var current = request;
            var response = await base.SendAsync(current, cancellationToken).ConfigureAwait(false);

            int redirects = 0;
            while (IsRedirect(response.StatusCode) && response.Headers.Location != null && redirects++ < 10)
            {
                var location = response.Headers.Location;
                if (!location.IsAbsoluteUri && current.RequestUri != null)
                    location = new Uri(current.RequestUri, location);

                bool keepAuth = WebDavRedirectPolicy.IsSameOrigin(location, _host, _scheme, _port);

                // Ne jamais rétrograder HTTPS vers HTTP (fuite en clair).
                if (string.Equals(_scheme, "https", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(location.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                {
                    response.Dispose();
                    throw new HttpRequestException("Redirection non sécurisée (HTTPS vers HTTP) refusée.");
                }

                // Ne jamais réexpédier un corps PUT/POST ni une opération d'écriture vers une autre origine.
                if (!keepAuth && (current.Content != null
                    || current.Method == HttpMethod.Put
                    || current.Method == HttpMethod.Post
                    || current.Method == HttpMethod.Delete
                    || string.Equals(current.Method.Method, "MOVE", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(current.Method.Method, "MKCOL", StringComparison.OrdinalIgnoreCase)))
                {
                    response.Dispose();
                    throw new HttpRequestException("Redirection cross-origin refusée pour une requête avec corps ou écriture.");
                }

                var next = new HttpRequestMessage(current.Method, location);
                foreach (var header in current.Headers)
                {
                    if (!keepAuth && (string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(header.Key, "Cookie", StringComparison.OrdinalIgnoreCase)))
                        continue; // strip credentials on cross-origin redirect
                    next.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                if (response.StatusCode == HttpStatusCode.RedirectMethod && current.Method != HttpMethod.Get)
                    next.Method = HttpMethod.Get;

                if (current.Content != null && (current.Method == HttpMethod.Put || current.Method == HttpMethod.Post
                        || string.Equals(current.Method.Method, "PROPFIND", StringComparison.OrdinalIgnoreCase)
                        || (int)response.StatusCode is 307 or 308))
                {
                    // Plafond mémoire (2 Mo) pour éviter tout OOM sur redirection d'un gros PUT.
                    const long MaxRedirectBodyBytes = 2 * 1024 * 1024;
                    if (current.Content.Headers.ContentLength is > MaxRedirectBodyBytes)
                    {
                        response.Dispose();
                        throw new HttpRequestException("Redirection refusée : corps de requête trop volumineux pour être rejoué.");
                    }
                    var body = new MemoryStream();
                    await current.Content.CopyToAsync(body, cancellationToken).ConfigureAwait(false);
                    if (body.Length > MaxRedirectBodyBytes)
                    {
                        body.Dispose();
                        response.Dispose();
                        throw new HttpRequestException("Redirection refusée : corps de requête trop volumineux pour être rejoué.");
                    }
                    body.Position = 0;
                    next.Content = new StreamContent(body);
                    foreach (var header in current.Content.Headers)
                        next.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                response.Dispose();
                if (!ReferenceEquals(current, request)) current.Dispose();
                current = next;
                response = await base.SendAsync(current, cancellationToken).ConfigureAwait(false);
            }
            return response;
        }

        private static bool IsRedirect(HttpStatusCode code) =>
            code is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;
    }
}

using System.Security.Cryptography;
using System.Text;

namespace ULBTransfer.Core.Services;

public enum HostKeyDecision
{
    Trusted,
    Unknown,
    Mismatch
}

/// <summary>Défi de clé d'hôte SSH présenté à l'utilisateur (miroir de SSHHostKeyChallenge).</summary>
public sealed class HostKeyChallenge
{
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public string FingerprintSha256 { get; init; } = "";
    public string KeyType { get; init; } = "";
    public byte[] HostKey { get; init; } = Array.Empty<byte>();
    public bool IsMismatch { get; init; }
    public string? PreviousFingerprint { get; init; }
}

/// <summary>
/// Vérification des clés d'hôte SSH contre ~/.ssh/known_hosts — portage de SSHHostKeyVerifier
/// (SecurityUtils.swift) sans dépendance à ssh-keyscan/ssh-keygen : le parsing plain et hashé
/// (|1|base64(sel)|base64(HMAC-SHA1(sel, entrée))) est fait en C# pur.
/// </summary>
public static class HostKeyStore
{
    /// <summary>Seam de test : si renseigné, <see cref="KnownHostsPath"/> pointe dessus au lieu de ~/.ssh/known_hosts.</summary>
    internal static string? KnownHostsPathOverride;

    public static string KnownHostsPath => KnownHostsPathOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".ssh",
        "known_hosts");

    /// <summary>Jeton de lookup : "host" pour le port 22, "[host]:port" sinon.</summary>
    public static string HostLookupToken(string host, int port) =>
        port == 22 ? host : $"[{host}]:{port}";

    /// <summary>
    /// Vérifie la clé d'hôte présentée contre known_hosts.
    /// Aucune entrée pour l'hôte → Unknown ; entrée trouvée mais aucune clé ne correspond → Mismatch ;
    /// une clé correspond → Trusted.
    /// </summary>
    public static HostKeyDecision Verify(string host, int port, byte[] hostKey, string keyType)
    {
        var token = HostLookupToken(host, port);
        if (!File.Exists(KnownHostsPath)) return HostKeyDecision.Unknown;

        var hostEntryFound = false;
        foreach (var rawLine in File.ReadLines(KnownHostsPath))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) continue;
            var hostField = parts[0];
            var keyB64 = parts[2];

            if (!HostFieldMatches(hostField, token)) continue;
            hostEntryFound = true;

            byte[] knownKey;
            try
            {
                knownKey = Convert.FromBase64String(keyB64);
            }
            catch (FormatException)
            {
                continue;
            }
            if (knownKey.AsSpan().SequenceEqual(hostKey)) return HostKeyDecision.Trusted;
        }

        return hostEntryFound ? HostKeyDecision.Mismatch : HostKeyDecision.Unknown;
    }

    /// <summary>empreinte « SHA256:base64(sha256(clé)) » sans padding, comme ssh-keygen -lf.</summary>
    public static string FingerprintSha256(byte[] hostKey)
    {
        var hash = SHA256.HashData(hostKey);
        return "SHA256:" + Convert.ToBase64String(hash).TrimEnd('=');
    }

    /// <summary>
    /// Ajoute une clé explicitement approuvée par l'utilisateur à known_hosts
    /// (équivalent de trustHostKey / ssh-keygen -R + append). ~/.ssh et known_hosts
    /// sont restreints à l'utilisateur courant (ACL).
    /// </summary>
    public static void Trust(HostKeyChallenge challenge)
    {
        if (!OperatingSystem.IsWindows()) return;
        var sshDir = Path.GetDirectoryName(KnownHostsPath)!;
        if (!Directory.Exists(sshDir))
        {
            Directory.CreateDirectory(sshDir);
            AclHelper.RestrictToCurrentUser(sshDir, isDirectory: true); // équivalent 0700
        }

        var token = HostLookupToken(challenge.Host, challenge.Port);

        if (challenge.IsMismatch && File.Exists(KnownHostsPath))
        {
            // Supprime les entrées obsolètes de cet hôte (comme ssh-keygen -R).
            var kept = File.ReadLines(KnownHostsPath)
                .Where(l =>
                {
                    var t = l.Trim();
                    if (t.Length == 0 || t.StartsWith('#')) return true;
                    var first = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                    return !HostFieldMatches(first, token);
                });
            File.WriteAllLines(KnownHostsPath, kept);
        }

        var line = $"{token} {challenge.KeyType} {Convert.ToBase64String(challenge.HostKey)}";
        File.AppendAllText(KnownHostsPath, line + Environment.NewLine);
        AclHelper.RestrictToCurrentUser(KnownHostsPath, isDirectory: false); // équivalent 0600
    }

    /// <summary>
    /// Un champ d'hôte known_hosts (liste séparée par des virgules) correspond-il au jeton ?
    /// Gère les entrées plain ("host", "[host]:port") et hashées ("|1|sel|hash").
    /// </summary>
    private static bool HostFieldMatches(string hostField, string token)
    {
        foreach (var pattern in hostField.Split(','))
        {
            var p = pattern.Trim();
            if (p.Length == 0) continue;
            if (p.StartsWith("|1|", StringComparison.Ordinal))
            {
                var segments = p.Split('|'); // ["", "1", sel, hash]
                if (segments.Length < 4) continue;
                try
                {
                    var salt = Convert.FromBase64String(segments[2]);
                    using var hmac = new HMACSHA1(salt);
                    var computed = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(token)));
                    if (string.Equals(computed, segments[3], StringComparison.Ordinal)) return true;
                }
                catch (FormatException)
                {
                    continue;
                }
            }
            else if (string.Equals(p, token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}

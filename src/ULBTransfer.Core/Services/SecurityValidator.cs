namespace ULBTransfer.Core.Services;

/// <summary>
/// Validateurs de sécurité — portage direct de SecurityValidator (SecurityUtils.swift).
/// Protègent contre l'injection de flags CLI (leading '-'), la falsification d'URL
/// (?, #, @, %), les caractères de contrôle et l'injection de commandes FTP (CRLF).
/// </summary>
public static class SecurityValidator
{
    private const string AllowedHostChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.-:";

    /// <summary>
    /// Validation stricte (whitelist) d'un nom d'hôte DNS, d'une IPv4 ou d'une IPv6 entre crochets.
    /// Retourne l'hôte normalisé (crochets IPv6 retirés).
    /// </summary>
    public static string ValidateHost(string host)
    {
        if (host is null) throw new ArgumentException("Nom d'hôte invalide : null", nameof(host));
        var trimmed = host.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 255 || trimmed.StartsWith('-'))
        {
            throw new ArgumentException($"Nom d'hôte invalide ou non sécurisé : « {host} »", nameof(host));
        }

        string inner;
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
        {
            inner = trimmed[1..^1];
            if (inner.Length == 0 || !inner.Contains(':'))
            {
                throw new ArgumentException($"Nom d'hôte invalide ou non sécurisé : « {host} »", nameof(host));
            }
        }
        else
        {
            inner = trimmed;
        }

        foreach (var c in inner)
        {
            if (!AllowedHostChars.Contains(c))
            {
                throw new ArgumentException($"Nom d'hôte invalide ou non sécurisé : « {host} »", nameof(host));
            }
        }
        if (inner.Contains("..") || inner.StartsWith('.'))
        {
            throw new ArgumentException($"Nom d'hôte invalide ou non sécurisé : « {host} »", nameof(host));
        }
        return inner;
    }

    /// <summary>
    /// Formate un hôte validé pour une URL : « [::1] » pour une IPv6, l'hôte nu sinon.
    /// </summary>
    public static string UrlHostString(string validatedHost) =>
        validatedHost.Contains(':') && !validatedHost.StartsWith('[')
            ? $"[{validatedHost}]"
            : validatedHost;

    /// <summary>
    /// Valide un nom d'utilisateur SSH/FTP/WebDAV : pas de caractère de contrôle,
    /// pas de '-' en tête, pas de délimiteurs d'URL/shell (\r \n \0 ? # / \\).
    /// Une chaîne vide est acceptée (retourne "").
    /// </summary>
    public static string ValidateUsername(string username)
    {
        if (username is null) return "";
        var trimmed = username.Trim();
        if (trimmed.Length == 0) return "";
        if (trimmed.StartsWith('-') || trimmed.Length > 128)
        {
            throw new ArgumentException($"Nom d'utilisateur invalide : « {username} »", nameof(username));
        }
        foreach (var c in trimmed)
        {
            if (c < 0x20 || c == 0x7F)
            {
                throw new ArgumentException($"Nom d'utilisateur invalide : « {username} »", nameof(username));
            }
        }
        const string forbidden = "\r\n\0?#/\\";
        if (trimmed.Any(forbidden.Contains))
        {
            throw new ArgumentException($"Nom d'utilisateur invalide : « {username} »", nameof(username));
        }
        return trimmed;
    }

    public static int ValidatePort(int port)
    {
        if (port < 1 || port > 65535)
        {
            throw new ArgumentException($"Port réseau invalide : {port} (doit être entre 1 et 65535)", nameof(port));
        }
        return port;
    }

    /// <summary>
    /// Interdit \r, \n et \0 dans les arguments de commandes FTP brutes (MKD, DELE, RNFR...)
    /// pour bloquer l'injection de commandes CRLF.
    /// </summary>
    public static void ValidateFtpCommandArgument(string value)
    {
        if (value is null) return;
        if (value.Contains('\r') || value.Contains('\n') || value.Contains('\0'))
        {
            throw new ArgumentException($"Caractères de contrôle interdits détectés dans « {value} ».", nameof(value));
        }
    }

    /// <summary>
    /// Bloque la traversée de chemin via des noms d'entrées malveillants (listings distants,
    /// archives) : non vide, différent de "." / "..", sans / \\ \0 \r \n.
    /// </summary>
    public static bool IsSafeSingleEntryName(string name)
    {
        if (string.IsNullOrEmpty(name) || name == "." || name == "..") return false;
        return !(name.Contains('/') || name.Contains('\\') || name.Contains('\0')
                 || name.Contains('\r') || name.Contains('\n'));
    }
}

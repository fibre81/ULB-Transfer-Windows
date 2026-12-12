using System.Net;
using System.Net.Sockets;

namespace ULBTransfer.Core.Services;

/// <summary>
/// Validateurs de sécurité — portage direct de SecurityValidator (SecurityUtils.swift).
/// Protègent contre l'injection de flags CLI (leading '-'), la falsification d'URL
/// (?, #, @, %), les caractères de contrôle et l'injection de commandes FTP (CRLF).
/// </summary>
public static class SecurityValidator
{
    private const string AllowedHostChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.-:";

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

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
        if (inner.Contains(':'))
        {
            // ':' n'est autorisé que pour une adresse IPv6 valide (jamais pour "host:port").
            if (!IPAddress.TryParse(inner, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
            {
                throw new ArgumentException($"Nom d'hôte invalide ou non sécurisé : « {host} »", nameof(host));
            }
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
        const string forbidden = "\r\n\0?#/\\\"'`;|&<>$%^ ";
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
    /// Bloque la traversée de chemin, les NTFS Alternate Data Streams (:) et les noms de
    /// périphériques réservés Windows (CON, NUL, COM1…) via des noms d'entrées malveillants.
    /// </summary>
    public static bool IsSafeSingleEntryName(string name)
    {
        if (string.IsNullOrEmpty(name) || name == "." || name == "..") return false;
        foreach (var c in name)
        {
            if (c < 0x20 || c == 0x7F || c is '/' or '\\' or ':') return false;
        }
        // Rejette les noms de périphériques réservés Windows (y compris "CON.txt", "nul.exe").
        var trimmed = name.TrimEnd(' ', '.');
        if (trimmed.Length == 0) return false;
        var dotIndex = trimmed.IndexOf('.');
        var stem = dotIndex >= 0 ? trimmed[..dotIndex] : trimmed;
        if (WindowsReservedNames.Contains(stem)) return false;
        return true;
    }
}

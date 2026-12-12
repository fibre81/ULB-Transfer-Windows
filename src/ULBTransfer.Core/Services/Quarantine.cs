using System.Text;

namespace ULBTransfer.Core.Services;

/// <summary>
/// Mark-of-the-Web (MOTW) — équivalent Windows du flag com.apple.quarantine de macOS
/// (applyQuarantineFlag dans SecurityUtils.swift). Écrire le flux de données alternatif NTFS
/// « &lt;path&gt;:Zone.Identifier » avec ZoneId=3 fait apparaître le fichier comme téléchargé
/// depuis Internet : Windows bloque alors son exécution avec un avertissement.
/// </summary>
public static class Quarantine
{
    private const string ZoneIdentifierStream = ":Zone.Identifier";
    private static readonly byte[] ZoneIdentifierContent = Encoding.UTF8.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");

    /// <summary>Applique le Mark-of-the-Web au fichier (écrit l'ADS Zone.Identifier).</summary>
    public static void MarkOfTheWeb(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(path)) return;
        try
        {
            using var stream = new FileStream(
                path + ZoneIdentifierStream,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None);
            stream.Write(ZoneIdentifierContent, 0, ZoneIdentifierContent.Length);
        }
        catch (IOException)
        {
            // best-effort : volume non NTFS, fichier verrouillé, etc. (setxattr ignore aussi les erreurs)
        }
        catch (UnauthorizedAccessException)
        {
            // best-effort
        }
    }

    /// <summary>Lit l'ADS Zone.Identifier : true si le fichier porte le Mark-of-the-Web.</summary>
    public static bool HasMarkOfTheWeb(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(path)) return false;
        try
        {
            using var stream = new FileStream(
                path + ZoneIdentifierStream,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return stream.Length > 0;
        }
        catch (IOException)
        {
            return false; // pas d'ADS (ou volume non NTFS)
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}

using System.Text.RegularExpressions;

namespace ULBTransfer.Core.Services;

/// <summary>Niveaux de log (miroir de l'enum Swift LogLevel).</summary>
public enum LogLevel
{
    Info,
    Success,
    Security,
    Warning,
    Error
}

public static class LogLevelExtensions
{
    /// Libellé court repris dans le fichier activity.log (identique à macOS).
    public static string Label(this LogLevel level) => level switch
    {
        LogLevel.Info => "INFO",
        LogLevel.Success => "OK",
        LogLevel.Security => "SÉCURITÉ",
        LogLevel.Warning => "ALERTE",
        LogLevel.Error => "ERREUR",
        _ => "INFO"
    };
}

/// <summary>Entrée de journal d'activité (miroir de la struct Swift ActivityLogEntry).</summary>
public sealed record ActivityLogEntry(DateTime Timestamp, LogLevel Level, string Source, string Message)
{
    public string FormattedTime => Timestamp.ToString("HH:mm:ss");

    /// Représentation sur une ligne, partagée par l'export et le fichier activity.log.
    public string LogLine => $"[{FormattedTime}] [{Level.Label()}] [{Source}] {Message}";
}

/// <summary>
/// Journal d'activité singleton — portage de ActivityLogStore.swift.
/// Plafond mémoire de 500 entrées ; les secrets sont redactés AVANT la persistance
/// dans %AppData%\ULB Transfer\activity.log (rotation à 5 Mo vers activity.log.1, ACL user-only).
/// </summary>
public sealed class ActivityLogStore
{
    public static ActivityLogStore Instance { get; } = new ActivityLogStore();

    /// <summary>Alias de <see cref="Instance"/> (convention Swift « Shared »).</summary>
    public static ActivityLogStore Shared => Instance;

    /// <summary>Seam de test : si renseigné avant la première utilisation, le journal est écrit à ce chemin au lieu de %AppData%.</summary>
    internal static string? LogFileOverride;

    public const int MaxEntries = 500;
    private const long MaxFileSizeBytes = 5L * 1024 * 1024;

    private readonly object _lock = new();
    private readonly List<ActivityLogEntry> _entries = new();
    private readonly string _logFilePath;

    private ActivityLogStore()
    {
        PreferencesStore.EnsureAppDataDirectory();
        _logFilePath = LogFileOverride ?? Path.Combine(PreferencesStore.AppDataDirectory, "activity.log");
        RotateLogIfNeeded();
    }

    public IReadOnlyList<ActivityLogEntry> Entries
    {
        get
        {
            lock (_lock) return _entries.ToArray();
        }
    }

    public string LogFilePath => _logFilePath;

    /// <summary>Ajoute une entrée (mémoire + disque) après redaction des secrets.</summary>
    public void Log(LogLevel level, string source, string rawMessage)
    {
        // redactSecrets est appliqué avant l'entrée en mémoire ET la ligne persistée (aucun secret sur disque)
        var safeMessage = RedactSecrets(rawMessage);
        var entry = new ActivityLogEntry(DateTime.Now, level, source, safeMessage);
        lock (_lock)
        {
            _entries.Add(entry);
            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveRange(0, _entries.Count - MaxEntries);
            }
            AppendToDisk(entry);
        }
    }

    /// <summary>Vide le journal mémoire et tronque le fichier activity.log.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            File.WriteAllText(_logFilePath, string.Empty);
            AclHelper.RestrictToCurrentUser(_logFilePath, isDirectory: false);
        }
    }

    public string ExportText()
    {
        lock (_lock) return string.Join("\n", _entries.Select(e => e.LogLine));
    }

    /// <summary>
    /// Redaction des secrets : commandes FTP PASS (y compris avec espaces), en-têtes
    /// Authorization / Proxy-Authorization (Basic/Bearer/Digest), et credentials d'URL.
    /// </summary>
    public static string RedactSecrets(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var outText = text;
        outText = Regex.Replace(outText, "(?i)(PASS\\s+)[^\\r\\n]+", "$1••••••");
        outText = Regex.Replace(outText, "(?i)((?:Proxy-)?Authorization:\\s*(?:Basic|Bearer|Digest)\\s+)[^\\r\\n]+", "$1••••••");
        outText = Regex.Replace(outText, "(://[^/\\s:@]+:)[^@\\s]+(@)", "$1••••••$2");
        return outText;
    }

    /// Au démarrage, si activity.log dépasse 5 Mo, le déplacer vers activity.log.1 (l'ancien .1 est supprimé).
    private void RotateLogIfNeeded()
    {
        try
        {
            var info = new FileInfo(_logFilePath);
            if (!info.Exists || info.Length <= MaxFileSizeBytes) return;
            var backup = _logFilePath + ".1";
            if (File.Exists(backup)) File.Delete(backup);
            File.Move(_logFilePath, backup);
        }
        catch (IOException)
        {
            // rotation best-effort
        }
        catch (UnauthorizedAccessException)
        {
            // rotation best-effort
        }
    }

    private void AppendToDisk(ActivityLogEntry entry)
    {
        try
        {
            var line = entry.LogLine + "\n";
            if (File.Exists(_logFilePath))
            {
                File.AppendAllText(_logFilePath, line);
            }
            else
            {
                File.WriteAllText(_logFilePath, line);
                AclHelper.RestrictToCurrentUser(_logFilePath, isDirectory: false);
            }
        }
        catch (IOException)
        {
            // log disque best-effort : la mémoire reste la source de vérité
        }
        catch (UnauthorizedAccessException)
        {
            // idem
        }
    }
}

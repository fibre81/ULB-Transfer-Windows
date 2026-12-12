using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Models;

/// <summary>
/// Préférences globales de l'application, persistées en JSON dans %AppData%\ULB Transfer\preferences.json
/// (équivalent Windows de UserDefaults). Miroir de la struct Swift AppPreferences.
/// </summary>
public sealed class AppPreferences
{
    /// Nombre max de transferts parallèles (borné à 1...8 au chargement).
    public int MaxConcurrentTransfers { get; set; } = 3;
    /// Limite de bande passante en Ko/s ; 0 = illimité.
    public int BandwidthLimitKBps { get; set; }
    /// Restaurer la date de modification source sur les fichiers téléchargés/copiés.
    public bool PreserveModificationDates { get; set; } = true;
    /// Vérifier l'intégrité par checksum après upload/download.
    public bool VerifyTransfers { get; set; }
    /// Reconnexion automatique (backoff exponentiel) en cas de backend indisponible.
    public bool AutoReconnect { get; set; } = true;
    public bool ProxyEnabled { get; set; }
    /// "http" ou "socks5".
    public string ProxyType { get; set; } = "http";
    public string ProxyHost { get; set; } = "";
    public int ProxyPort { get; set; } = 8080;
    public bool AppLockEnabled { get; set; }
    /// "list" ou "grid".
    public string DefaultViewMode { get; set; } = "list";
    public bool ShowHiddenByDefault { get; set; }
    public string Language { get; set; } = "fr";

    /// Charge les préférences stockées, ou les valeurs par défaut si absent/corrompu.
    public static AppPreferences Load() => PreferencesStore.LoadPreferences();

    /// Persiste ces préférences dans %AppData%\ULB Transfer\preferences.json.
    public void Save() => PreferencesStore.SavePreferences(this);
}

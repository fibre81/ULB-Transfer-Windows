using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using ULBTransfer.Core.Models;

namespace ULBTransfer.Core.Services;

/// <summary>Snapshot de favorites.json (miroir de FavoritesSnapshot.swift).</summary>
public sealed class FavoritesSnapshot
{
    public List<ConnectionProfile> Connections { get; set; } = new();
    public List<LocalFavorite> LocalFavorites { get; set; } = new();
}

/// <summary>État de session persisté dans session.json (miroir de AppSessionState.swift).</summary>
public sealed class AppSessionState
{
    public List<string> LeftLocalPaths { get; set; } = new();
    public List<string> RightLocalPaths { get; set; } = new();
    public bool DualPaneMode { get; set; } = true;
    public bool ShowSidebar { get; set; } = true;
    public bool ShowPreview { get; set; } = true;
    public bool SyncBrowsingEnabled { get; set; }
    public List<RemoteTabState> RemoteTabs { get; set; } = new();
}

public sealed class RemoteTabState
{
    public Guid ProfileID { get; set; }
    public string Path { get; set; } = "";
}

/// <summary>
/// Persistance JSON dans %AppData%\ULB Transfer\ — équivalent Windows de
/// FavoritesStore.swift / SessionStore.swift / UserDefaults.
/// Le dossier (et chaque fichier écrit) est restreint par ACL à l'utilisateur courant.
/// </summary>
public static class PreferencesStore
{
    public static string AppDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ULB Transfer");

    public static string PreferencesPath => Path.Combine(AppDataDirectory, "preferences.json");
    public static string FavoritesPath => Path.Combine(AppDataDirectory, "favorites.json");
    public static string SessionPath => Path.Combine(AppDataDirectory, "session.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() }
    };

    // MARK: - Preferences

    public static AppPreferences LoadPreferences()
    {
        var prefs = LoadJson(PreferencesPath, () => new AppPreferences());
        // Re-borne les valeurs au cas où le JSON aurait été édité à la main.
        prefs.MaxConcurrentTransfers = Math.Min(8, Math.Max(1, prefs.MaxConcurrentTransfers));
        prefs.BandwidthLimitKBps = Math.Max(0, prefs.BandwidthLimitKBps);
        if (prefs.ProxyType != "socks5") prefs.ProxyType = "http";
        return prefs;
    }

    public static void SavePreferences(AppPreferences preferences) =>
        SaveJson(PreferencesPath, preferences);

    // MARK: - Favorites

    public static FavoritesSnapshot LoadFavorites() =>
        LoadJson(FavoritesPath, () => new FavoritesSnapshot());

    public static void SaveFavorites(FavoritesSnapshot snapshot) =>
        SaveJson(FavoritesPath, snapshot);

    // MARK: - Session

    public static AppSessionState LoadSession() =>
        LoadJson(SessionPath, () => new AppSessionState());

    public static void SaveSession(AppSessionState state) =>
        SaveJson(SessionPath, state);

    // MARK: - Helpers

    private static volatile bool _appDataAclHardened;

    /// <summary>Crée %AppData%\ULB Transfer\ si besoin et restreint son ACL à l'utilisateur courant.</summary>
    internal static void EnsureAppDataDirectory()
    {
        if (!Directory.Exists(AppDataDirectory))
        {
            Directory.CreateDirectory(AppDataDirectory);
        }
        if (!_appDataAclHardened)
        {
            AclHelper.RestrictToCurrentUser(AppDataDirectory, isDirectory: true);
            _appDataAclHardened = true;
        }
    }

    private static T LoadJson<T>(string path, Func<T> fallback)
    {
        try
        {
            if (!File.Exists(path)) return fallback();
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return fallback();
            return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? fallback();
        }
        catch (IOException)
        {
            return fallback();
        }
        catch (JsonException)
        {
            return fallback(); // fichier corrompu : on repart des valeurs par défaut
        }
        catch (UnauthorizedAccessException)
        {
            return fallback();
        }
    }

    private static void SaveJson<T>(string path, T value)
    {
        EnsureAppDataDirectory();
        var json = JsonSerializer.Serialize(value, JsonOptions);
        var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllText(tempPath, json);
            AclHelper.RestrictToCurrentUser(tempPath, isDirectory: false);
            File.Move(tempPath, path, overwrite: true);
            AclHelper.RestrictToCurrentUser(path, isDirectory: false);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
        }
    }
}

/// <summary>
/// Restreint l'ACL d'un fichier/répertoire à l'utilisateur courant :
/// supprime l'héritage ET les règles explicites existantes, puis accorde le contrôle total
/// au seul SID de l'utilisateur courant (équivalent Windows des permissions 0700/0600 de macOS).
/// </summary>
public static class AclHelper
{
    public static void RestrictToCurrentUser(string path, bool isDirectory)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            IdentityReference account = (IdentityReference?)identity.User ?? new NTAccount(identity.Name);
            if (isDirectory)
            {
                // .NET 8 : extensions FileSystemAclExtensions sur DirectoryInfo (pas de statique
                // Directory.GetAccessControl(string) dans le BCL net8.0).
                var dirInfo = new DirectoryInfo(path);
                var security = dirInfo.GetAccessControl();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
                {
                    security.RemoveAccessRuleSpecific(rule);
                }
                security.AddAccessRule(new FileSystemAccessRule(
                    account,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                dirInfo.SetAccessControl(security);
            }
            else
            {
                var fileInfo = new FileInfo(path);
                var security = fileInfo.GetAccessControl();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
                {
                    security.RemoveAccessRuleSpecific(rule);
                }
                security.AddAccessRule(new FileSystemAccessRule(
                    account,
                    FileSystemRights.FullControl,
                    InheritanceFlags.None,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                fileInfo.SetAccessControl(security);
            }
        }
        catch (IOException)
        {
            // best-effort
        }
        catch (UnauthorizedAccessException)
        {
            // best-effort
        }
        catch (System.Security.SecurityException)
        {
            // best-effort
        }
    }
}

using System.Globalization;
using System.Reflection;
using Microsoft.Windows.Globalization;
using ULBTransfer.ViewModels;
using ULBTransfer.Views;
using Windows.Security.Credentials.UI;

namespace ULBTransfer;

public partial class App : Application
{
    private MainWindow? _window;

    public AppViewModel ViewModel { get; private set; } = null!;

    public App()
    {
        UnhandledException += (_, e) =>
        {
            ActivityLogStore.Shared.Log(LogLevel.Error, "UI", e.Exception.ToString());
            e.Handled = true;
        };
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            await LaunchAsync();
        }
        catch (Exception error)
        {
            ActivityLogStore.Shared.Log(LogLevel.Error, "Démarrage", error.ToString());
            Environment.Exit(1);
        }
    }

    private async Task LaunchAsync()
    {
        var preferences = AppPreferences.Load();

        // Apply the preferred UI language before any resource lookup.
        ApplyLanguage(preferences.Language);

        // App lock: Windows Hello verification before the window is shown.
        if (preferences.AppLockEnabled)
        {
            var verdict = await UserConsentVerifier.RequestVerificationAsync(L.Get("AppLock.VerificationMessage"));
            if (verdict != UserConsentVerificationResult.Verified)
            {
                Environment.Exit(0);
                return;
            }
        }

        CleanupOldTempDirectories();

        ViewModel = new AppViewModel();
        ViewModel.RestoreSession();

        _window = new MainWindow(ViewModel);
        _window.Closed += OnWindowClosed;
        _window.Activate();

        TrySetWindowIcon();
    }

    private static void ApplyLanguage(string language)
    {
        var code = string.IsNullOrWhiteSpace(language) ? "fr" : language;
        try
        {
            var culture = new CultureInfo(code);
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
            ApplicationLanguages.PrimaryLanguageOverride = culture.Name;
        }
        catch (CultureNotFoundException)
        {
            // Unknown code: keep the system default.
        }
    }

    /// <summary>Deletes %TEMP%\ulb-* working directories (preview cache, remote-edit
    /// scratch) older than one hour. Never throws.</summary>
    internal static void CleanupOldTempDirectories()
    {
        try
        {
            var cutoff = DateTime.UtcNow - TimeSpan.FromHours(1);
            foreach (var dir in Directory.GetDirectories(Path.GetTempPath(), "ulb-*"))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) < cutoff)
                        Directory.Delete(dir, recursive: true);
                }
                catch { /* in use or access denied: leave it */ }
            }
        }
        catch { /* temp dir unavailable: non-fatal */ }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        try
        {
            ViewModel.SaveSession();
            ViewModel.SavePreferences();
            _ = ViewModel.ConnectionManager.DisconnectAllAsync();
            ViewModel.RemoteEditManager.CleanupAll();
        }
        catch (Exception error)
        {
            ActivityLogStore.Shared.Log(LogLevel.Error, "Fermeture", error.ToString());
        }
        Exit();
    }

    private void TrySetWindowIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath) && _window is not null)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
                var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(
                    Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd));
                appWindow?.SetIcon(iconPath);
            }
        }
        catch { /* icon is cosmetic */ }
    }

    public static string AppVersion
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            return version is null ? "1.0.0" : version.ToString(3);
        }
    }
}

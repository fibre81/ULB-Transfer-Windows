using System.Reflection;
using Windows.Security.Credentials.UI;
using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

/// <summary>Preferences dialog bound to AppPreferences (transfers, bandwidth, proxy,
/// app lock via Windows Hello, view mode, hidden files, language, about).</summary>
public sealed partial class PreferencesSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public PreferencesSheet()
    {
        InitializeComponent();
        Localize();
    }

    private void Localize()
    {
        HdrTransfers.Text = L.Get("Prefs.Transfers");
        MaxConcurrentBox.Header = L.Get("Prefs.MaxConcurrent");
        BandwidthBox.Header = L.Get("Prefs.BandwidthLimit");
        PreserveDatesBox.Content = L.Get("Prefs.PreserveDates");
        VerifyBox.Content = L.Get("Prefs.VerifyTransfers");
        AutoReconnectBox.Content = L.Get("Prefs.AutoReconnect");
        HdrProxy.Text = L.Get("Prefs.Proxy");
        ProxyEnabledBox.Content = L.Get("Prefs.ProxyEnabled");
        ProxyHostBox.PlaceholderText = L.Get("Prefs.ProxyHost");
        ProxyPortBox.Header = L.Get("Prefs.ProxyPort");
        HdrSecurity.Text = L.Get("Prefs.Security");
        AppLockBox.Content = L.Get("Prefs.AppLock");
        QuarantineNote.Text = L.Get("Prefs.QuarantineNote");
        HdrDisplay.Text = L.Get("Prefs.Display");
        ShowHiddenBox.Content = L.Get("Prefs.ShowHidden");
        LanguageBox.Header = L.Get("Prefs.Language");
        HdrAbout.Text = L.Get("Prefs.About");
        AboutVersion.Text = L.Fmt("About.Version", App.AppVersion);
        var informational = System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
        AboutBuild.Text = L.Fmt("About.Build", informational);
        AboutBundle.Text = L.Fmt("About.BundleId", "be.ulb.transfer");
        AboutLink.Content = L.Get("About.GitHub");
        AboutLink.NavigateUri = new Uri("https://github.com/ULB-Transfer/ULB-Transfer-Windows");
        BtnSave.Content = L.Get("Common.Save");
        BtnCancel.Content = L.Get("Common.Cancel");
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (VM is null) return;
        LoadFromPreferences();
    }

    private void LoadFromPreferences()
    {
        var p = VM.Preferences;
        MaxConcurrentBox.Value = p.MaxConcurrentTransfers;
        BandwidthBox.Value = p.BandwidthLimitKBps;
        PreserveDatesBox.IsChecked = p.PreserveModificationDates;
        VerifyBox.IsChecked = p.VerifyTransfers;
        AutoReconnectBox.IsChecked = p.AutoReconnect;
        ProxyEnabledBox.IsChecked = p.ProxyEnabled;
        ProxyTypeBox.SelectedIndex = p.ProxyType.Equals("socks5", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        ProxyHostBox.Text = p.ProxyHost;
        ProxyPortBox.Value = p.ProxyPort;
        AppLockBox.IsChecked = p.AppLockEnabled;
        ViewModeBox.SelectedIndex = p.DefaultViewMode.Equals("grid", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        ShowHiddenBox.IsChecked = p.ShowHiddenByDefault;
        LanguageBox.SelectedIndex = p.Language.Equals("en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        // Rebuild a fresh instance so this works whether AppPreferences is a class or a struct.
        VM.Preferences = new AppPreferences
        {
            MaxConcurrentTransfers = (int)MaxConcurrentBox.Value,
            BandwidthLimitKBps = (int)BandwidthBox.Value,
            PreserveModificationDates = PreserveDatesBox.IsChecked == true,
            VerifyTransfers = VerifyBox.IsChecked == true,
            AutoReconnect = AutoReconnectBox.IsChecked == true,
            ProxyEnabled = ProxyEnabledBox.IsChecked == true,
            ProxyType = ProxyTypeBox.SelectedIndex == 1 ? "socks5" : "http",
            ProxyHost = ProxyHostBox.Text.Trim(),
            ProxyPort = (int)ProxyPortBox.Value,
            AppLockEnabled = AppLockBox.IsChecked == true,
            DefaultViewMode = ViewModeBox.SelectedIndex == 1 ? "grid" : "list",
            ShowHiddenByDefault = ShowHiddenBox.IsChecked == true,
            Language = LanguageBox.SelectedIndex == 1 ? "en" : "fr",
        };
        VM.SavePreferencesCommand.Execute(null);
        VM.ActiveSheet = null;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;

    /// <summary>App lock must be confirmed with Windows Hello before being enabled.</summary>
    private async void OnAppLockChecked(object sender, RoutedEventArgs e)
    {
        var result = await UserConsentVerifier.RequestVerificationAsync(L.Get("AppLock.VerificationMessage"));
        if (result != UserConsentVerificationResult.Verified)
            AppLockBox.IsChecked = false;
    }

    private void OnAppLockUnchecked(object sender, RoutedEventArgs e) { /* nothing to verify */ }
}

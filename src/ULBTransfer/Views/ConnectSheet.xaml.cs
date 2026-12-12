using Microsoft.Windows.Storage.Pickers;
using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

/// <summary>Connection form (macOS ConnectSheetView parity): protocol, host, port,
/// credentials, SSH key, PKCS#12 client certificate, insecure-TLS opt-in.</summary>
public sealed partial class ConnectSheet : UserControl
{
    private AppViewModel? _vm;
    public AppViewModel VM
    {
        get => _vm!;
        set
        {
            _vm = value;
            Form = new ConnectSheetViewModel(value, value.ConnectEditingProfile);
        }
    }

    public ConnectSheetViewModel Form { get; private set; } = null!;

    public ConnectSheet()
    {
        InitializeComponent();
        Localize();
    }

    private void Localize()
    {
        NameBox.PlaceholderText = L.Get("Connect.Name");
        HostBox.PlaceholderText = L.Get("Connect.Host");
        PortBox.PlaceholderText = L.Get("Connect.Port");
        UserBox.PlaceholderText = L.Get("Connect.Username");
        PasswordBox.PlaceholderText = L.Get("Connect.Password");
        KeyBox.PlaceholderText = L.Get("Connect.SshKeyPath");
        InitialBox.PlaceholderText = L.Get("Connect.InitialPath");
        CertBox.PlaceholderText = L.Get("Connect.ClientCertificate");
        InsecureTlsBox.Content = L.Get("Connect.AllowInsecureTls");
        InsecureWarning.Text = L.Get("Connect.InsecureTlsWarning");
        SavePasswordBox.Content = L.Get("Connect.SavePassword");
        FavoriteBox.Content = L.Get("Connect.SaveAsFavorite");
        GroupBox.PlaceholderText = L.Get("Connect.Group");
        BtnBrowseKey.Content = L.Get("Common.Browse");
        BtnBrowseCert.Content = L.Get("Common.Browse");
        BtnConnect.Content = L.Get("Connect.Connect");
        BtnCancel.Content = L.Get("Common.Cancel");
    }

    public void BindForm()
    {
        ProtocolBox.ItemsSource = ConnectSheetViewModel.RemoteProtocols;
        AuthBox.ItemsSource = ConnectSheetViewModel.AuthMethods;
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (VM is null) return;
        BindForm();
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e) => Form.Password = PasswordBox.Password;

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        await Form.ConnectCommand.ExecuteAsync(null);
        // On success ConnectAndOpenAsync sets VM.ActiveSheet = null (sheet closes).
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;

    private async void OnBrowseKeyClick(object sender, RoutedEventArgs e) =>
        KeyBox.Text = await PickFileAsync(new[] { ".pem", ".key", ".ppk", "" }) ?? KeyBox.Text;

    private async void OnBrowseCertClick(object sender, RoutedEventArgs e) =>
        CertBox.Text = await PickFileAsync(new[] { ".p12", ".pfx" }) ?? CertBox.Text;

    private async Task<string?> PickFileAsync(IReadOnlyList<string> extensions)
    {
        var picker = new FileOpenPicker();
        if (VM.WindowHandle != IntPtr.Zero)
            WinRT.Interop.InitializeWithWindow.Initialize(picker, VM.WindowHandle);
        foreach (var ext in extensions)
            picker.FileTypeFilter.Add(ext == "" ? "*" : ext);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }
}

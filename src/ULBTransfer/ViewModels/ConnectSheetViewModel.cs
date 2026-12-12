namespace ULBTransfer.ViewModels;

/// <summary>Editable form of the connect sheet (mirrors the macOS ConnectSheetView).</summary>
public partial class ConnectSheetViewModel : ObservableObject
{
    private readonly AppViewModel _app;

    [ObservableProperty] private ConnectionProfile? _editing;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private TransferProtocol _protocol = TransferProtocol.Sftp;
    [ObservableProperty] private string _host = "";
    [ObservableProperty] private string _portText = "";
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private AuthMethod _authMethod = AuthMethod.Password;
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string _sshKeyPath = "";
    [ObservableProperty] private string _initialPath = "";
    [ObservableProperty] private string _clientCertificatePath = "";
    [ObservableProperty] private bool _allowInsecureTls;
    [ObservableProperty] private bool _savePassword = true;
    [ObservableProperty] private bool _isFavorite;
    [ObservableProperty] private string _group = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isBusy;

    public ConnectSheetViewModel(AppViewModel app, ConnectionProfile? editing = null)
    {
        _app = app;
        _editing = editing;
        if (editing is not null)
        {
            Name = editing.Name;
            Protocol = editing.Protocol;
            Host = editing.Host;
            PortText = editing.Port.ToString();
            Username = editing.Username;
            AuthMethod = editing.AuthMethod;
            SshKeyPath = editing.SshKeyPath ?? "";
            InitialPath = editing.InitialPath ?? "";
            ClientCertificatePath = editing.ClientCertificatePath ?? "";
            AllowInsecureTls = editing.AllowInsecureTls;
            IsFavorite = editing.IsFavorite;
            Group = editing.Group ?? "";
        }
        else
        {
            PortText = TransferProtocol.Sftp.DefaultPort().ToString();
        }
    }

    public static IReadOnlyList<TransferProtocol> RemoteProtocols { get; } =
        [TransferProtocol.Sftp, TransferProtocol.FtpsExplicit, TransferProtocol.FtpsImplicit,
         TransferProtocol.Ftp, TransferProtocol.WebDavs, TransferProtocol.WebDav];

    public static IReadOnlyList<AuthMethod> AuthMethods { get; } =
        [AuthMethod.Password, AuthMethod.SshKey, AuthMethod.Anonymous];

    public bool IsSftp => Protocol == TransferProtocol.Sftp;
    public bool SupportsClientCertificate => Protocol is TransferProtocol.FtpsExplicit
        or TransferProtocol.FtpsImplicit or TransferProtocol.WebDavs;
    public bool SupportsInsecureTls => Protocol is TransferProtocol.FtpsExplicit
        or TransferProtocol.FtpsImplicit or TransferProtocol.WebDavs or TransferProtocol.WebDav;

    partial void OnProtocolChanged(TransferProtocol value)
    {
        if (string.IsNullOrWhiteSpace(PortText) || PortText == "0")
            PortText = value.DefaultPort().ToString();
        OnPropertyChanged(nameof(IsSftp));
        OnPropertyChanged(nameof(SupportsClientCertificate));
        OnPropertyChanged(nameof(SupportsInsecureTls));
    }

    /// <summary>Validates the form and returns a ConnectionProfile, or null (Error set).</summary>
    public ConnectionProfile? BuildProfile()
    {
        Error = null;
        try
        {
            var host = SecurityValidator.ValidateHost(Host.Trim());
            var port = SecurityValidator.ValidatePort(int.TryParse(PortText, out var p) ? p : Protocol.DefaultPort());
            var username = AuthMethod == AuthMethod.Anonymous ? "anonymous" : SecurityValidator.ValidateUsername(Username.Trim());
            if (string.IsNullOrWhiteSpace(Name)) Name = $"{host}:{port}";
            return new ConnectionProfile
            {
                Id = Editing?.Id ?? Guid.NewGuid(),
                Name = Name.Trim(),
                Protocol = Protocol,
                Host = host,
                Port = port,
                Username = username,
                AuthMethod = AuthMethod,
                SshKeyPath = SshKeyPath.Trim(),
                InitialPath = InitialPath.Trim(),
                AllowInsecureTls = AllowInsecureTls,
                ClientCertificatePath = ClientCertificatePath.Trim(),
                IsFavorite = IsFavorite,
                Group = Group.Trim(),
            };
        }
        catch (Exception error)
        {
            Error = error.Message;
            return null;
        }
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        var profile = BuildProfile();
        if (profile is null) return;
        IsBusy = true;
        Error = null;
        try
        {
            await _app.ConnectAndOpenAsync(profile, Password, SavePassword);
        }
        catch (Exception error)
        {
            Error = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}

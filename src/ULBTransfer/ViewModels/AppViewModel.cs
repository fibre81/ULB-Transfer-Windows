using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.Storage.Pickers;
using Windows.Storage;

namespace ULBTransfer.ViewModels;

/// <summary>
/// Root view model: owns the two panes, the connection/transfer managers, favorites,
/// session, sheets state and toasts.
///
/// Core contract (ULBTransfer.Core): PascalCase members, async methods suffixed Async,
/// ActivityLogStore.Shared alias de Instance, TransferManager/RemoteEditManager prennent
/// le ConnectionManager en constructeur, et le vérificateur de clé d'hôte se pose via
/// ConnectionManager.HostKeyVerifier avant ConnectAsync(profile, password, savePasswordToKeychain).
/// </summary>
public partial class AppViewModel : ObservableObject
{
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

    public ConnectionManager ConnectionManager { get; } = new();
    public TransferManager TransferManager { get; }
    public RemoteEditManager RemoteEditManager { get; }

    /// <summary>Handle of the main window, used to initialize StoragePickers (unpackaged app).</summary>
    public IntPtr WindowHandle { get; set; }

    /// <summary>WindowId required by Microsoft.Windows.Storage.Pickers (FileOpenPicker/FileSavePicker).</summary>
    public Microsoft.UI.WindowId WindowId => Microsoft.UI.Win32Interop.GetWindowIdFromWindow(WindowHandle);

    [ObservableProperty] private PaneViewModel _leftPane;
    [ObservableProperty] private PaneViewModel _rightPane;
    [ObservableProperty] private PaneSide _activeSide = PaneSide.Left;
    [ObservableProperty] private bool _dualPaneMode = true;
    [ObservableProperty] private bool _showSidebar = true;
    [ObservableProperty] private bool _showPreview = true;
    [ObservableProperty] private bool _showTransferQueue = true;
    [ObservableProperty] private bool _syncBrowsingEnabled;
    [ObservableProperty] private ObservableCollection<ConnectionProfile> _savedConnections = new();
    [ObservableProperty] private ObservableCollection<ConnectionProfile> _sshConfigProfiles = new();
    [ObservableProperty] private ObservableCollection<LocalFavorite> _localFavorites = new();
    [ObservableProperty] private ObservableCollection<LocalFavorite> _quickLocations = new();
    [ObservableProperty] private ObservableCollection<LocalFavorite> _mountedVolumes = new();
    [ObservableProperty] private ActiveSheet? _activeSheet;
    [ObservableProperty] private ObservableCollection<ToastItem> _toasts = new();
    [ObservableProperty] private bool _isConnecting;
    [ObservableProperty] private string? _connectionError;
    [ObservableProperty] private AppPreferences _preferences;

    // ---- Sheet payloads ----
    [ObservableProperty] private ConnectionProfile? _connectEditingProfile;
    [ObservableProperty] private PendingTransferBatch? _pendingBatch;
    [ObservableProperty] private HostKeyChallengeState? _hostKeyChallenge;
    [ObservableProperty] private PaneSide _sheetSide = PaneSide.Left;
    [ObservableProperty] private FileItem? _renameTarget;
    [ObservableProperty] private List<FileItem> _deleteTargets = new();
    [ObservableProperty] private ObservableCollection<MultiRenameRow> _multiRenameRows = new();
    [ObservableProperty] private MultiRenameOptions _multiRenameOptions = new();
    [ObservableProperty] private FileItem? _archiveTarget;
    [ObservableProperty] private ObservableCollection<ArchiveEntryRow> _archiveEntries = new();
    [ObservableProperty] private ObservableCollection<SyncRow> _syncRows = new();
    [ObservableProperty] private ObservableCollection<SearchResultRow> _searchResults = new();
    [ObservableProperty] private string _searchStatus = "";
    [ObservableProperty] private ObservableCollection<ChecksumRow> _checksumRows = new();
    [ObservableProperty] private ObservableCollection<DiffRow> _diffRows = new();
    [ObservableProperty] private string _diffSummary = "";
    [ObservableProperty] private GitPanelState _gitState = new();
    [ObservableProperty] private string _smbUrl = "smb://";

    // ---- Preview pane ----
    [ObservableProperty] private FileItem? _previewFileItem;
    [ObservableProperty] private PaneEndpoint _previewEndpoint = PaneEndpoint.Local;
    [ObservableProperty] private PaneSide _previewSourceSide = PaneSide.Left;
    [ObservableProperty] private string? _previewImagePath;
    [ObservableProperty] private string? _previewTextContent;
    [ObservableProperty] private bool _previewIsLoading;
    [ObservableProperty] private string? _previewError;

    // Non-observable context for the power-tool sheets
    private IReadOnlyList<SyncPlanAction> _syncPlan = Array.Empty<SyncPlanAction>();
    private (PaneEndpoint Endpoint, string Path) _syncLeft, _syncRight;
    private PaneTabViewModel? _searchTab;

    public AppViewModel()
    {
        ConnectionManager.HostKeyVerifier = PromptHostKeyChallengeAsync;
        TransferManager = new TransferManager(ConnectionManager);
        RemoteEditManager = new RemoteEditManager(ConnectionManager);

        _preferences = AppPreferences.Load();
        _leftPane = new PaneViewModel(this, PaneSide.Left);
        _rightPane = new PaneViewModel(this, PaneSide.Right);
        _leftPane.OpenNewTab(PaneEndpoint.Local, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _rightPane.OpenNewTab(PaneEndpoint.Local, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        TransferManager.TransferCompleted += OnTransferCompleted;

        var favorites = PreferencesStore.LoadFavorites();
        SavedConnections = new ObservableCollection<ConnectionProfile>(favorites.Connections);
        LocalFavorites = new ObservableCollection<LocalFavorite>(favorites.LocalFavorites);
        BuildQuickLocations();
        RefreshVolumes();
        LoadSshConfigProfiles();
    }

    public PaneViewModel Pane(PaneSide side) => side == PaneSide.Left ? LeftPane : RightPane;
    public PaneViewModel ActivePane => Pane(ActiveSide);
    public PaneViewModel InactivePane => Pane(ActiveSide.Opposite());
    public PaneTabViewModel ActiveTab => ActivePane.ActiveTab;
    public PaneTabViewModel InactiveTab => InactivePane.ActiveTab;

    // ---------- Pane-level commands ----------

    [RelayCommand] private void SwitchActivePane() => ActiveSide = ActiveSide.Opposite();

    [RelayCommand]
    private void SwapPanes()
    {
        (LeftPane, RightPane) = (RightPane, LeftPane);
        LeftPane.Rebind();
        RightPane.Rebind();
        OnPropertyChanged(nameof(ActivePane));
        OnPropertyChanged(nameof(InactivePane));
        OnPropertyChanged(nameof(ActiveTab));
        OnPropertyChanged(nameof(InactiveTab));
    }

    [RelayCommand] private void NewTab() => ActivePane.OpenNewTab(ActiveTab.Endpoint, ActiveTab.CurrentPath);

    [RelayCommand] private void CloseActiveTab() => ActivePane.CloseTab(ActiveTab.Id);

    [RelayCommand] private async Task ReloadActivePaneAsync() => await ActiveTab.ReloadAsync();

    [RelayCommand] private void GoBack() => ActiveTab.GoBack();
    [RelayCommand] private void GoForward() => ActiveTab.GoForward();
    [RelayCommand] private void GoUp() => ActiveTab.GoUp();
    [RelayCommand] private void SelectAll() => ActiveTab.SelectAll();
    [RelayCommand] private void InvertSelection() => ActiveTab.InvertSelection();

    [RelayCommand] private void ToggleSidebar() => ShowSidebar = !ShowSidebar;
    [RelayCommand] private void TogglePreview() => ShowPreview = !ShowPreview;
    [RelayCommand] private void ToggleTransferQueue() => ShowTransferQueue = !ShowTransferQueue;

    [RelayCommand] private void SyncInactivePaneToActive()
    {
        if (!SyncBrowsingEnabled) return;
        var active = ActiveTab;
        var inactive = InactiveTab;
        if (Equals(inactive.Endpoint, active.Endpoint))
            inactive.Navigate(active.CurrentPath);
    }

    // ---------- Sheets ----------

    [RelayCommand] private void OpenConnectSheet() { ConnectEditingProfile = null; ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.Connect; }
    [RelayCommand] private void OpenPreferencesSheet() => ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.Preferences;
    [RelayCommand] private void OpenNewFolderSheet() { SheetSide = ActiveSide; ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.NewFolder; }
    [RelayCommand] private void OpenRenameSheet(FileItem? item)
    {
        var target = item ?? ActiveTab.SelectedItems.FirstOrDefault();
        if (target is null) return;
        SheetSide = ActiveSide;
        RenameTarget = target;
        ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.Rename;
    }
    [RelayCommand] private void OpenDeleteSheet()
    {
        var items = ActiveTab.SelectedItems.ToList();
        if (items.Count == 0) return;
        SheetSide = ActiveSide;
        DeleteTargets = items;
        ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.ConfirmDelete;
    }
    [RelayCommand] private void OpenGoToPathSheet() { SheetSide = ActiveSide; ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.GoToPath; }
    [RelayCommand] private void OpenMultiRenameSheet() => _ = OpenMultiRenameAsync();
    [RelayCommand] private void OpenFolderSyncSheet() => _ = OpenFolderSyncAsync();
    [RelayCommand] private void OpenRecursiveSearchSheet() { _searchTab = ActiveTab; SearchResults.Clear(); SearchStatus = ""; ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.RecursiveSearch; }
    [RelayCommand] private void OpenChecksumsSheet() => _ = OpenChecksumsAsync();
    [RelayCommand] private void OpenDiffSheet() => _ = CompareSelectedLeftAndRightAsync();
    [RelayCommand] private void OpenGitPanelSheet() => _ = OpenGitPanelAsync();
    [RelayCommand] private void OpenSmbMountSheet() => ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.SmbMount;

    // Visibility helpers: WinUI 3 Window is not a FrameworkElement, so x:Bind with a
    // Converter at window level fails to compile (microsoft-ui-xaml#5902). Bind these instead.
    public Visibility ShowSidebarVisibility => ShowSidebar ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DualPaneVisibility => DualPaneMode ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowPreviewVisibility => ShowPreview ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowTransferQueueVisibility => ShowTransferQueue ? Visibility.Visible : Visibility.Collapsed;

    partial void OnShowSidebarChanged(bool value) => OnPropertyChanged(nameof(ShowSidebarVisibility));
    partial void OnDualPaneModeChanged(bool value) => OnPropertyChanged(nameof(DualPaneVisibility));
    partial void OnShowPreviewChanged(bool value) => OnPropertyChanged(nameof(ShowPreviewVisibility));
    partial void OnShowTransferQueueChanged(bool value) => OnPropertyChanged(nameof(ShowTransferQueueVisibility));

    partial void OnActiveSheetChanged(ActiveSheet? value)
    {
        if (value is null)
        {
            PendingBatch = null;
            HostKeyChallenge = null;
            ConnectEditingProfile = null;
            RenameTarget = null;
            DeleteTargets = new List<FileItem>();
        }
    }

    // ---------- Toasts ----------

    public void Toast(string message, ToastKind kind = ToastKind.Info)
    {
        var toast = new ToastItem(message, kind);
        Toasts.Add(toast);
        _ = DismissToastAsync(toast);
    }

    private async Task DismissToastAsync(ToastItem toast)
    {
        await Task.Delay(4000);
        _dispatcher.TryEnqueue(() => Toasts.Remove(toast));
    }

    // ---------- Connection ----------

    /// <summary>Validates, connects (with SFTP host-key challenge wired to the sheet),
    /// saves the favorite if requested and opens a tab in the active pane.</summary>
    public async Task ConnectAndOpenAsync(ConnectionProfile profile, string? password, bool savePassword)
    {
        IsConnecting = true;
        ConnectionError = null;
        try
        {
            ConnectionManager.HostKeyVerifier = PromptHostKeyChallengeAsync;
            await ConnectionManager.ConnectAsync(profile, password, savePasswordToKeychain: savePassword);

            if (profile.IsFavorite)
                UpsertSavedConnection(profile, savePassword ? password : null);

            var initialPath = string.IsNullOrWhiteSpace(profile.InitialPath) ? "/" : Paths.NormalizeRemote(profile.InitialPath);
            ActivePane.OpenNewTab(new PaneEndpoint.RemoteEndpoint(profile), initialPath);
            ActiveSheet = null;
            Toast(L.Fmt("Toast.Connected", profile.DisplayTitle), ToastKind.Success);
        }
        catch (Exception error)
        {
            ConnectionError = error.Message;
            ActivityLogStore.Shared.Log(LogLevel.Error, profile.Protocol.ShortLabel(),
                L.Fmt("Log.ConnectFailed", profile.Host, profile.Port, error.Message));
            throw;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private Task<bool> PromptHostKeyChallengeAsync(HostKeyChallenge challenge)
    {
        // May be invoked from a backend thread: marshal the sheet opening to the UI thread.
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.TryEnqueue(() =>
        {
            HostKeyChallenge = new HostKeyChallengeState { Challenge = challenge, Decision = tcs };
            ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.HostKeyChallenge;
        });
        return tcs.Task;
    }

    /// <summary>Called by the host-key sheet.</summary>
    public void DecideHostKey(bool approve)
    {
        var state = HostKeyChallenge;
        if (state is null) return;
        state.Decision.TrySetResult(approve);
        if (approve)
        {
            ActivityLogStore.Shared.Log(LogLevel.Security, "SSH",
                L.Fmt("Log.HostKeyApproved", state.Challenge.Host, state.Challenge.Port, state.Challenge.FingerprintSha256));
        }
        HostKeyChallenge = null;
        ActiveSheet = null;
    }

    [RelayCommand]
    private async Task OpenSavedConnectionAsync(ConnectionProfile? profile)
    {
        if (profile is null) return;
        var password = ConnectionManager.CachedPassword(profile.Id);
        if (string.IsNullOrEmpty(password))
        {
            // No stored credential: open the connect sheet prefilled for this profile.
            ConnectEditingProfile = profile;
            ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.Connect;
            return;
        }
        try
        {
            await ConnectionManager.ConnectAsync(profile, password, savePasswordToKeychain: false);
            var path = string.IsNullOrWhiteSpace(profile.InitialPath) ? "/" : Paths.NormalizeRemote(profile.InitialPath);
            ActivePane.OpenNewTab(new PaneEndpoint.RemoteEndpoint(profile), path);
        }
        catch (Exception error)
        {
            ConnectEditingProfile = profile;
            ConnectionError = error.Message;
            ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.Connect;
        }
    }

    [RelayCommand]
    private void OpenLocalLocation(LocalFavorite? favorite)
    {
        if (favorite is null) return;
        ActivePane.OpenNewTab(PaneEndpoint.Local, favorite.Path);
    }

    [RelayCommand]
    private async Task DisconnectAsync(ConnectionProfile? profile)
    {
        if (profile is null) return;
        await ConnectionManager.DisconnectAsync(profile.Id);
        LeftPane.CloseTabsForConnection(profile.Id);
        RightPane.CloseTabsForConnection(profile.Id);
        Toast(L.Fmt("Toast.Disconnected", profile.DisplayTitle), ToastKind.Info);
    }

    private void UpsertSavedConnection(ConnectionProfile profile, string? password)
    {
        var index = SavedConnections.ToList().FindIndex(c => c.Id == profile.Id);
        if (index >= 0) SavedConnections[index] = profile;
        else SavedConnections.Add(profile);
        SaveFavorites();
        if (!string.IsNullOrEmpty(password))
            CredentialStore.SavePassword(profile.Id, password);
    }

    [RelayCommand]
    private void DeleteSavedConnection(ConnectionProfile? profile)
    {
        if (profile is null) return;
        SavedConnections.Remove(profile);
        CredentialStore.DeletePassword(profile.Id);
        SaveFavorites();
    }

    // ---------- Favorites / quick locations / volumes / ssh config ----------

    private void BuildQuickLocations()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] folders =
        [
            home,
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Path.Combine(home, "Downloads"),
        ];
        var names = new[] { "Sidebar.Home", "Sidebar.Documents", "Sidebar.Desktop", "Sidebar.Pictures", "Sidebar.Downloads" };
        var icons = new[] { "\uE80F", "\uE8C3", "\uE7F4", "\uEB9F", "\uE896" }; // Segoe MDL2: home, doc, monitor, photo, download
        var list = new ObservableCollection<LocalFavorite>();
        for (var i = 0; i < folders.Length; i++)
        {
            if (string.IsNullOrEmpty(folders[i]) || !Directory.Exists(folders[i])) continue;
            list.Add(new LocalFavorite { Id = Guid.NewGuid(), Name = L.Get(names[i]), Path = folders[i], IconName = icons[i] });
        }
        QuickLocations = list;
    }

    [RelayCommand]
    private void RefreshVolumes()
    {
        var list = new ObservableCollection<LocalFavorite>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name : $"{drive.Name} ({drive.VolumeLabel})";
                list.Add(new LocalFavorite { Id = Guid.NewGuid(), Name = label, Path = drive.Name, IconName = "\uE88E" });
            }
        }
        catch { /* non-fatal */ }
        MountedVolumes = list;
    }

    /// <summary>Simple parse of ~/.ssh/config → SFTP profiles (Host/HostName/User/Port/IdentityFile).</summary>
    private void LoadSshConfigProfiles()
    {
        var list = new ObservableCollection<ConnectionProfile>();
        try
        {
            var configPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");
            if (!File.Exists(configPath)) { SshConfigProfiles = list; return; }
            ConnectionProfile? current = null;
            string? currentHost = null;
            void TryAddValidated(ConnectionProfile? candidate, string? hostAlias)
            {
                if (candidate is null || string.IsNullOrWhiteSpace(hostAlias) || hostAlias.Contains('*') || hostAlias.Contains('?'))
                    return;
                try
                {
                    candidate.Host = SecurityValidator.ValidateHost(candidate.Host);
                    candidate.Port = SecurityValidator.ValidatePort(candidate.Port);
                    candidate.Username = SecurityValidator.ValidateUsername(candidate.Username);
                    list.Add(candidate);
                }
                catch { /* profil ~/.ssh/config invalide : ignoré */ }
            }

            var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var rawLine in File.ReadLines(configPath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                var key = parts[0].ToLowerInvariant();
                var value = parts[1];
                if (key == "host")
                {
                    TryAddValidated(current, currentHost);
                    currentHost = value;
                    current = new ConnectionProfile
                    {
                        Id = Guid.NewGuid(),
                        Name = value,
                        Protocol = TransferProtocol.Sftp,
                        Host = value,
                        Port = TransferProtocol.Sftp.DefaultPort(),
                        Username = Environment.UserName,
                        AuthMethod = AuthMethod.SshKey,
                    };
                }
                else if (current is not null)
                {
                    switch (key)
                    {
                        case "hostname": current.Host = value; break;
                        case "user": current.Username = value; break;
                        case "port" when int.TryParse(value, out var p): current.Port = p; break;
                        case "identityfile":
                            current.SshKeyPath = value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal)
                                ? Path.Combine(userHome, value[2..])
                                : value == "~" ? userHome : value;
                            current.AuthMethod = AuthMethod.SshKey;
                            break;
                    }
                }
            }
            TryAddValidated(current, currentHost);
        }
        catch { /* unreadable config: ignore */ }
        SshConfigProfiles = list;
    }

    [RelayCommand]
    private void AddCurrentFolderToFavorites()
    {
        var tab = ActiveTab;
        if (!Paths.IsRemote(tab.Endpoint) && Directory.Exists(tab.CurrentPath))
        {
            LocalFavorites.Add(new LocalFavorite
            {
                Id = Guid.NewGuid(),
                Name = Path.GetFileName(tab.CurrentPath.TrimEnd(Path.DirectorySeparatorChar)) ?? tab.CurrentPath,
                Path = tab.CurrentPath,
                IconName = "\uE8B7",
            });
            SaveFavorites();
        }
        else if (tab.Endpoint is PaneEndpoint.RemoteEndpoint remote)
        {
            // Remote folders are bookmarked as part of the connection profile instead.
            Toast(L.Get("Toast.RemoteFolderNeedsConnection"), ToastKind.Info);
        }
    }

    [RelayCommand]
    private void RemoveLocalFavorite(LocalFavorite? favorite)
    {
        if (favorite is null) return;
        LocalFavorites.Remove(favorite);
        SaveFavorites();
    }

    public void SaveFavorites() =>
        PreferencesStore.SaveFavorites(new FavoritesSnapshot
        {
            Connections = SavedConnections.ToList(),
            LocalFavorites = LocalFavorites.ToList(),
        });

    // ---------- Session ----------

    public void RestoreSession()
    {
        var session = PreferencesStore.LoadSession();
        if (session is null) return;
        DualPaneMode = session.DualPaneMode;
        ShowSidebar = session.ShowSidebar;
        ShowPreview = session.ShowPreview;
        SyncBrowsingEnabled = session.SyncBrowsingEnabled;

        LeftPane.Tabs.Clear();
        RightPane.Tabs.Clear();
        foreach (var path in session.LeftLocalPaths.Where(Directory.Exists))
            LeftPane.OpenNewTab(PaneEndpoint.Local, path);
        foreach (var path in session.RightLocalPaths.Where(Directory.Exists))
            RightPane.OpenNewTab(PaneEndpoint.Local, path);
        if (LeftPane.Tabs.Count == 0)
            LeftPane.OpenNewTab(PaneEndpoint.Local, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (RightPane.Tabs.Count == 0)
            RightPane.OpenNewTab(PaneEndpoint.Local, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        if (session.RemoteTabs.Count > 0)
            _ = RestoreRemoteTabsAsync(session.RemoteTabs);
    }

    private async Task RestoreRemoteTabsAsync(IReadOnlyList<RemoteTabState> remoteTabs)
    {
        foreach (var remoteTab in remoteTabs)
        {
            var profile = SavedConnections.FirstOrDefault(c => c.Id == remoteTab.ProfileID);
            if (profile is null) continue;
            var password = ConnectionManager.CachedPassword(profile.Id);
            if (!string.IsNullOrEmpty(password))
            {
                try { await ConnectionManager.ConnectAsync(profile, password, savePasswordToKeychain: false); }
                catch (Exception error)
                {
                    ActivityLogStore.Shared.Log(LogLevel.Warning, profile.Protocol.ShortLabel(),
                        L.Fmt("Log.SilentReconnectFailed", profile.Host, error.Message));
                    continue;
                }
            }
            _dispatcher.TryEnqueue(() =>
                RightPane.OpenNewTab(new PaneEndpoint.RemoteEndpoint(profile), Paths.NormalizeRemote(remoteTab.Path)));
        }
    }

    public void SaveSession()
    {
        var state = new AppSessionState
        {
            LeftLocalPaths = LeftPane.Tabs.Where(t => !Paths.IsRemote(t.Endpoint)).Select(t => t.CurrentPath).ToList(),
            RightLocalPaths = RightPane.Tabs.Where(t => !Paths.IsRemote(t.Endpoint)).Select(t => t.CurrentPath).ToList(),
            DualPaneMode = DualPaneMode,
            ShowSidebar = ShowSidebar,
            ShowPreview = ShowPreview,
            SyncBrowsingEnabled = SyncBrowsingEnabled,
            RemoteTabs = LeftPane.Tabs.Concat(RightPane.Tabs)
                .Where(t => t.Endpoint is PaneEndpoint.RemoteEndpoint r)
                .Select(t => new RemoteTabState { ProfileID = ((PaneEndpoint.RemoteEndpoint)t.Endpoint).Profile.Id, Path = t.CurrentPath })
                .ToList(),
        };
        PreferencesStore.SaveSession(state);
    }

    /// <summary>Persiste les préférences courantes (aussi appelé à la fermeture de la fenêtre).</summary>
    [RelayCommand]
    public void SavePreferences() => Preferences.Save();

    // ---------- File operations (CRUD) ----------

    public async Task CreateFolderAsync(PaneSide side, string name)
    {
        if (!SecurityValidator.IsSafeSingleEntryName(name))
        {
            Toast(L.Fmt("Toast.UnsafeName", name), ToastKind.Warning);
            return;
        }
        var tab = Pane(side).ActiveTab;
        var backend = await ConnectionManager.EnsureBackendAsync(tab.Endpoint);
        await backend.CreateDirectoryAsync(Paths.Combine(tab.Endpoint, tab.CurrentPath, name));
        ActivityLogStore.Shared.Log(LogLevel.Success, "UI", L.Fmt("Log.FolderCreated", name));
        await tab.ReloadAsync();
    }

    public async Task RenameItemAsync(FileItem item, PaneSide side, string newName)
    {
        if (!SecurityValidator.IsSafeSingleEntryName(newName) || newName == item.Name)
        {
            if (!SecurityValidator.IsSafeSingleEntryName(newName))
                Toast(L.Fmt("Toast.UnsafeName", newName), ToastKind.Warning);
            return;
        }
        var tab = Pane(side).ActiveTab;
        var backend = await ConnectionManager.EnsureBackendAsync(tab.Endpoint);
        var parent = Paths.Parent(tab.Endpoint, item.Path) ?? tab.CurrentPath;
        await backend.RenameItemAsync(item.Path, Paths.Combine(tab.Endpoint, parent, newName));
        ActivityLogStore.Shared.Log(LogLevel.Success, "UI", L.Fmt("Log.Renamed", item.Name, newName));
        await tab.ReloadAsync();
    }

    public async Task DeleteItemsAsync(IReadOnlyList<FileItem> items, PaneSide side)
    {
        var tab = Pane(side).ActiveTab;
        var backend = await ConnectionManager.EnsureBackendAsync(tab.Endpoint);
        var failures = 0;
        foreach (var item in items)
        {
            try { await backend.DeleteItemAsync(item.Path, item.IsDirectory); }
            catch (Exception error)
            {
                failures++;
                ActivityLogStore.Shared.Log(LogLevel.Error, "UI", L.Fmt("Log.DeleteFailed", item.Name, error.Message));
            }
        }
        ActivityLogStore.Shared.Log(failures == 0 ? LogLevel.Success : LogLevel.Warning, "UI",
            L.Fmt("Log.Deleted", items.Count - failures, items.Count));
        await tab.ReloadAsync();
    }

    public async Task ChangePermissionsAsync(FileItem item, PaneSide side, int posixMode)
    {
        var tab = Pane(side).ActiveTab;
        var backend = await ConnectionManager.EnsureBackendAsync(tab.Endpoint);
        await backend.ChangePermissionsAsync(item.Path, posixMode);
        await tab.ReloadAsync();
    }

    // ---------- Open / preview ----------

    [RelayCommand]
    private async Task OpenItemAsync(FileItem? item)
    {
        if (item is null)
        {
            var first = ActiveTab.SelectedItems.FirstOrDefault();
            if (first is null) return;
            item = first;
        }
        var side = ActiveSide;
        var tab = Pane(side).ActiveTab;
        if (item.IsDirectory)
        {
            tab.Navigate(Paths.Combine(tab.Endpoint, tab.CurrentPath, item.Name));
            SyncInactivePaneToActive();
            return;
        }
        if (!Paths.IsRemote(tab.Endpoint))
        {
            if (ArchiveService.IsSupportedArchive(item))
            {
                SheetSide = side;
                ArchiveTarget = item;
                _ = LoadArchiveEntriesAsync(item);
                ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.ArchiveBrowser;
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
            }
            catch (Exception error)
            {
                Toast(L.Fmt("Toast.OpenFailed", error.Message), ToastKind.Error);
            }
            return;
        }
        // Remote file: download to a private quarantine-marked cache, edit with watch-back.
        try
        {
            var session = await RemoteEditManager.StartEditingAsync(item, tab.Endpoint);
            Process.Start(new ProcessStartInfo(session.LocalPath) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            Toast(L.Fmt("Toast.OpenFailed", error.Message), ToastKind.Error);
        }
    }

    [RelayCommand]
    private async Task PreviewSelectedAsync()
    {
        var item = ActiveTab.SelectedItems.FirstOrDefault();
        if (item is null) return;
        await ShowPreviewAsync(item, ActiveTab.Endpoint, ActiveSide);
    }

    public async Task ShowPreviewAsync(FileItem item, PaneEndpoint endpoint, PaneSide side)
    {
        PreviewFileItem = item;
        PreviewEndpoint = endpoint;
        PreviewSourceSide = side;
        PreviewImagePath = null;
        PreviewTextContent = null;
        PreviewError = null;
        ShowPreview = true;

        string? localPath = null;
        if (!Paths.IsRemote(endpoint))
        {
            localPath = item.Path;
        }
        else if (item.IsTextPreviewable || item.IsImagePreviewable)
        {
            PreviewIsLoading = true;
            try
            {
                if (!SecurityValidator.IsSafeSingleEntryName(item.Name))
                    throw new ArgumentException($"Nom de fichier non sûr : {item.Name}");
                var cacheDir = Directory.CreateDirectory(
                    Path.Combine(Path.GetTempPath(), $"ulb-preview-{Guid.NewGuid():N}"));
                AclHelper.RestrictToCurrentUser(cacheDir.FullName, isDirectory: true);
                localPath = Path.Combine(cacheDir.FullName, item.Name);
                if (!PathSafety.IsDescendantPath(localPath, cacheDir.FullName))
                    throw new ArgumentException($"Chemin non sûr : {item.Name}");
                var backend = await ConnectionManager.EnsureBackendAsync(endpoint);
                await backend.DownloadFileAsync(item.Path, localPath, item.Size, resume: false,
                    remoteModificationDate: null, ct: CancellationToken.None);
                Quarantine.MarkOfTheWeb(localPath); // downloaded from a remote server: mark before use
            }
            catch (Exception error)
            {
                PreviewError = error.Message;
            }
            finally
            {
                PreviewIsLoading = false;
            }
        }

        if (localPath is null) return;
        try
        {
            if (item.IsImagePreviewable && File.Exists(localPath))
                PreviewImagePath = localPath;
            else if (item.IsTextPreviewable && File.Exists(localPath))
            {
                PreviewTextContent = await ReadTextCappedAsync(localPath, 2_000_000);
            }
        }
        catch (Exception error)
        {
            PreviewError = error.Message;
        }
    }

    internal static async Task<string> ReadTextCappedAsync(string path, int maxChars)
    {
        using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[Math.Min(maxChars + 1, 65_536)];
        var sb = new System.Text.StringBuilder();
        while (sb.Length <= maxChars)
        {
            var toRead = Math.Min(buffer.Length, maxChars + 1 - sb.Length);
            var read = await reader.ReadAsync(buffer, 0, toRead);
            if (read == 0) break;
            sb.Append(buffer, 0, read);
        }
        if (sb.Length > maxChars)
        {
            sb.Length = maxChars;
            sb.Append("\n…");
        }
        return sb.ToString();
    }

    [RelayCommand] private void ClosePreview() => PreviewFileItem = null;

    // ---------- Transfer queue ----------

    [RelayCommand] private void CancelTransfer(TransferTaskItem? task) { if (task is not null) TransferManager.Cancel(task.Id); }
    [RelayCommand] private void RetryTransfer(TransferTaskItem? task) { if (task is not null) TransferManager.Retry(task.Id, resume: true); }
    [RelayCommand] private void ClearFinishedTransfers() => TransferManager.ClearFinished();
    [RelayCommand] private void ExportLog()
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), $"ulb-activity-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            File.WriteAllText(path, ActivityLogStore.Shared.ExportText());
            AclHelper.RestrictToCurrentUser(path, isDirectory: false);
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
            {
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(path);
            Process.Start(psi);
        }
        catch (Exception error) { Toast(error.Message, ToastKind.Error); }
    }

    private void OnTransferCompleted(PaneEndpoint endpoint, string path)
    {
        _dispatcher.TryEnqueue(() =>
        {
            Toast(L.Fmt("Toast.TransferDone", Path.GetFileName(path.TrimEnd('/'))), ToastKind.Success);
            foreach (var tab in LeftPane.Tabs.Concat(RightPane.Tabs))
                if (Equals(tab.Endpoint, endpoint))
                    _ = tab.ReloadAsync();
        });
    }

    // ---------- External helpers ----------

    [RelayCommand]
    private void OpenInExplorer(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(path);
            Process.Start(psi);
        }
        catch { /* non-fatal */ }
    }

    [RelayCommand]
    private void OpenInTerminal(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
        try
        {
            // Jamais de `cmd.exe /c` avec interpolation du chemin (anti-injection de commandes).
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                WorkingDirectory = path,
                UseShellExecute = false,
            };
            Process.Start(psi);
        }
        catch { /* non-fatal */ }
    }

    /// <summary>Opens `ssh -p port [-i key] -- user@host` directly via ArgumentList (no shell).</summary>
    [RelayCommand]
    private void OpenSshInTerminal(ConnectionProfile? profile)
    {
        if (profile is null) return;
        try
        {
            var host = SecurityValidator.ValidateHost(profile.Host);
            var port = SecurityValidator.ValidatePort(profile.Port);
            var user = SecurityValidator.ValidateUsername(profile.Username);
            var sshExe = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe");
            var psi = new ProcessStartInfo
            {
                FileName = File.Exists(sshExe) ? sshExe : "ssh.exe",
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add(port.ToString());
            if (!string.IsNullOrWhiteSpace(profile.SshKeyPath))
            {
                var keyPath = profile.SshKeyPath.Trim();
                if (keyPath.StartsWith('-'))
                    throw new ArgumentException("Chemin de clé SSH invalide.");
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add(keyPath);
            }
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(string.IsNullOrEmpty(user) ? host : $"{user}@{host}");
            Process.Start(psi);
        }
        catch (Exception error) { Toast(error.Message, ToastKind.Error); }
    }

    [RelayCommand]
    private void MountNetworkShare(string? url)
    {
        try
        {
            var raw = (string.IsNullOrWhiteSpace(url) ? SmbUrl : url!).Trim();
            if (raw.StartsWith("smb://", StringComparison.OrdinalIgnoreCase))
                raw = raw[6..];
            raw = raw.TrimStart('\\', '/');
            var parts = raw.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                throw new ArgumentException("Adresse de partage SMB vide.");

            var host = SecurityValidator.ValidateHost(parts[0]);
            var unc = @"\\" + host;
            for (int i = 1; i < parts.Length; i++)
            {
                if (!SecurityValidator.IsSafeSingleEntryName(parts[i]))
                    throw new ArgumentException($"Nom de partage SMB invalide : « {parts[i]} »");
                unc += "\\" + parts[i];
            }

            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(unc);
            Process.Start(psi);
            ActivityLogStore.Shared.Log(LogLevel.Security, "SMB", L.Fmt("Log.SmbMount", unc));
        }
        catch (Exception error) { Toast(L.Fmt("Toast.SmbFailed", error.Message), ToastKind.Error); }
    }

    // ---------- Import / export ----------

    private Microsoft.Windows.Storage.Pickers.FileOpenPicker NewOpenPicker(IReadOnlyList<string> filterExtensions)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(WindowId);
        foreach (var ext in filterExtensions)
            picker.FileTypeFilter.Add(ext);
        return picker;
    }

    private Microsoft.Windows.Storage.Pickers.FileSavePicker NewSavePicker(string suggestedName)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(WindowId);
        picker.SuggestedFileName = suggestedName;
        picker.FileTypeChoices.Add(L.Get("Picker.JSON"), new List<string> { ".json" });
        return picker;
    }

    [RelayCommand]
    private async Task ImportFileZillaXmlAsync()
    {
        try
        {
            var picker = NewOpenPicker([".xml"]);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            await using var stream = File.OpenRead(file.Path);
            var profiles = ParseFileZillaXml(stream);
            var added = 0;
            foreach (var profile in profiles)
            {
                if (SavedConnections.Any(c => c.Host == profile.Host && c.Port == profile.Port && c.Username == profile.Username && c.Protocol == profile.Protocol))
                    continue;
                profile.IsFavorite = true;
                SavedConnections.Add(profile);
                added++;
            }
            SaveFavorites();
            Toast(L.Fmt("Toast.FileZillaImported", added), added > 0 ? ToastKind.Success : ToastKind.Info);
        }
        catch (Exception error) { Toast(L.Fmt("Toast.ImportFailed", error.Message), ToastKind.Error); }
    }

    /// <summary>FileZilla3 XML (filezilla.xml): &lt;Server Host= Port= Protocol= User= ...&gt;.</summary>
    internal static List<ConnectionProfile> ParseFileZillaXml(Stream stream)
    {
        var result = new List<ConnectionProfile>();
        var doc = XDocument.Load(stream);
        foreach (var server in doc.Descendants("Server"))
        {
            var rawHost = server.Attribute("Host")?.Value ?? server.Element("Host")?.Value;
            if (string.IsNullOrWhiteSpace(rawHost)) continue;
            var portText = server.Attribute("Port")?.Value ?? server.Element("Port")?.Value;
            var rawPort = int.TryParse(portText, out var p) ? p : 21;
            var rawUser = server.Attribute("User")?.Value ?? server.Element("User")?.Value ?? "";
            string host;
            int port;
            string username;
            try
            {
                host = SecurityValidator.ValidateHost(rawHost);
                port = SecurityValidator.ValidatePort(rawPort);
                username = SecurityValidator.ValidateUsername(rawUser);
            }
            catch
            {
                continue; // entrée XML non sûre : ignorée
            }

            var protoVal = server.Attribute("Protocol")?.Value ?? server.Element("Protocol")?.Value;
            var protocol = protoVal switch
            {
                "1" => TransferProtocol.Sftp,
                "3" => TransferProtocol.FtpsExplicit,
                "4" => TransferProtocol.FtpsImplicit,
                "6" => TransferProtocol.WebDav,
                "7" => TransferProtocol.WebDavs,
                _ => TransferProtocol.Ftp,
            };
            var name = server.Attribute("Name")?.Value ?? server.Element("Name")?.Value ?? host;
            var initialPath = server.Element("RemoteDir")?.Attribute("Path")?.Value ?? server.Element("RemoteDir")?.Value ?? "";
            result.Add(new ConnectionProfile
            {
                Id = Guid.NewGuid(),
                Name = name,
                Protocol = protocol,
                Host = host,
                Port = port,
                Username = username,
                AuthMethod = AuthMethod.Password,
                InitialPath = initialPath,
                AllowInsecureTls = false,
            });
        }
        return result;
    }

    [RelayCommand]
    private async Task ExportFavoritesJsonAsync()
    {
        try
        {
            var picker = NewSavePicker("ulb-favorites.json");
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            var json = JsonSerializer.Serialize(new FavoritesSnapshot
            {
                Connections = SavedConnections.ToList(),
                LocalFavorites = LocalFavorites.ToList(),
            }, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(file.Path, json);
            Toast(L.Get("Toast.FavoritesExported"), ToastKind.Success);
        }
        catch (Exception error) { Toast(L.Fmt("Toast.ExportFailed", error.Message), ToastKind.Error); }
    }

    [RelayCommand]
    private async Task ImportFavoritesJsonAsync()
    {
        try
        {
            var picker = NewOpenPicker([".json"]);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            var snapshot = JsonSerializer.Deserialize<FavoritesSnapshot>(await File.ReadAllTextAsync(file.Path));
            if (snapshot is null) return;
            var addedConnections = 0;
            foreach (var connection in snapshot.Connections)
            {
                try
                {
                    connection.Host = SecurityValidator.ValidateHost(connection.Host);
                    connection.Port = SecurityValidator.ValidatePort(connection.Port);
                    connection.Username = SecurityValidator.ValidateUsername(connection.Username);
                }
                catch
                {
                    continue; // profil importé invalide/non sûr : ignoré
                }
                // Ne jamais désactiver silencieusement la validation TLS via un fichier importé.
                connection.AllowInsecureTls = false;
                if (!SavedConnections.Any(c => c.Id == connection.Id))
                {
                    SavedConnections.Add(connection);
                    addedConnections++;
                }
            }
            var addedFavorites = 0;
            foreach (var favorite in snapshot.LocalFavorites)
                if (!LocalFavorites.Any(f => f.Path == favorite.Path))
                {
                    LocalFavorites.Add(favorite);
                    addedFavorites++;
                }
            SaveFavorites();
            Toast(L.Fmt("Toast.FavoritesImported", addedConnections, addedFavorites), ToastKind.Success);
        }
        catch (Exception error) { Toast(L.Fmt("Toast.ImportFailed", error.Message), ToastKind.Error); }
    }
}

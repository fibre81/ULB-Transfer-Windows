using System.ComponentModel;
using System.Reflection;
using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class MainWindow : Window
{
    public AppViewModel VM { get; }

    private ContentDialog? _sheetDialog;
    private bool _sheetOpen;
    private ActiveSheet? _shownSheet;

    public MainWindow(AppViewModel viewModel)
    {
        VM = viewModel;
        InitializeComponent();

        Title = L.Get("App.Title");
        Localize();

        LeftPaneView.SetPane(VM.LeftPane, VM);
        RightPaneView.SetPane(VM.RightPane, VM);
        Sidebar.SetApp(VM);
        PreviewPane.SetApp(VM);
        QueueView.SetApp(VM);

        VM.PropertyChanged += OnViewModelPropertyChanged;
        Activated += (_, _) =>
        {
            VM.WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        };
    }

    // ---------- Localization ----------

    private void Localize()
    {
        MenuFile.Title = L.Get("Menu.File");
        MiConnect.Text = L.Get("Menu.Connect");
        MiNewFolder.Text = L.Get("Menu.NewFolder");
        MiRename.Text = L.Get("Menu.Rename");
        MiDelete.Text = L.Get("Menu.Delete");
        MiGoToPath.Text = L.Get("Menu.GoToPath");
        MiReload.Text = L.Get("Menu.Reload");
        MiQuit.Text = L.Get("Menu.Quit");
        MenuTransfer.Title = L.Get("Menu.Transfer");
        MiCopy.Text = L.Get("Menu.Copy");
        MiMove.Text = L.Get("Menu.Move");
        MiNewTab.Text = L.Get("Menu.NewTab");
        MiCloseTab.Text = L.Get("Menu.CloseTab");
        MiSwapPanes.Text = L.Get("Menu.SwapPanes");
        MiSwitchPane.Text = L.Get("Menu.SwitchPane");
        MenuTools.Title = L.Get("Menu.Tools");
        MiSync.Text = L.Get("Menu.FolderSync");
        MiSearch.Text = L.Get("Menu.Search");
        MiDiff.Text = L.Get("Menu.Diff");
        MiChecksums.Text = L.Get("Menu.Checksums");
        MiMultiRename.Text = L.Get("Menu.MultiRename");
        MiGit.Text = L.Get("Menu.Git");
        MiSmbMount.Text = L.Get("Menu.SmbMount");
        MiImportFileZilla.Text = L.Get("Menu.ImportFileZilla");
        MiExportFavorites.Text = L.Get("Menu.ExportFavorites");
        MiImportFavorites.Text = L.Get("Menu.ImportFavorites");
        MenuView.Title = L.Get("Menu.View");
        MiToggleSidebar.Text = L.Get("Menu.ToggleSidebar");
        MiTogglePreview.Text = L.Get("Menu.TogglePreview");
        MiToggleQueue.Text = L.Get("Menu.ToggleQueue");
        MiViewList.Text = L.Get("Menu.ViewList");
        MiViewGrid.Text = L.Get("Menu.ViewGrid");
        MiToggleHidden.Text = L.Get("Menu.ToggleHidden");
        MiSyncBrowsing.Text = L.Get("Menu.SyncBrowsing");
        MenuHelp.Title = L.Get("Menu.Help");
        MiPreferences.Text = L.Get("Menu.Preferences");
        MiAbout.Text = L.Get("Menu.About");

        TbConnect.Label = L.Get("Toolbar.Connect");
        TbNewFolder.Label = L.Get("Toolbar.NewFolder");
        TbCopy.Label = L.Get("Toolbar.Copy");
        TbMove.Label = L.Get("Toolbar.Move");
        TbRename.Label = L.Get("Toolbar.Rename");
        TbDelete.Label = L.Get("Toolbar.Delete");
        TbSearch.Label = L.Get("Toolbar.Search");
        TbSync.Label = L.Get("Toolbar.Sync");
        TbDiff.Label = L.Get("Toolbar.Diff");
        TbGit.Label = L.Get("Toolbar.Git");
        TbSmb.Label = L.Get("Toolbar.Smb");
        TbPrefs.Label = L.Get("Toolbar.Preferences");
    }

    // ---------- Pane wiring ----------

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppViewModel.LeftPane):
            case nameof(AppViewModel.RightPane):
                LeftPaneView.SetPane(VM.LeftPane, VM);
                RightPaneView.SetPane(VM.RightPane, VM);
                UpdateActivePaneHighlight();
                break;
            case nameof(AppViewModel.ActiveSide):
                UpdateActivePaneHighlight();
                break;
            case nameof(AppViewModel.DualPaneMode):
                UpdateDualPaneLayout();
                break;
            case nameof(AppViewModel.ActiveSheet):
                OnActiveSheetChanged(VM.ActiveSheet);
                break;
        }
    }

    private void UpdateActivePaneHighlight()
    {
        LeftPaneView.IsActive = VM.ActiveSide == PaneSide.Left;
        RightPaneView.IsActive = VM.ActiveSide == PaneSide.Right;
    }

    private void UpdateDualPaneLayout()
    {
        // Single-pane mode: the left pane spans over the right pane columns.
        if (VM.DualPaneMode)
        {
            Grid.SetColumn(LeftPaneView, 2);
            Grid.SetColumnSpan(LeftPaneView, 1);
        }
        else
        {
            Grid.SetColumn(LeftPaneView, 2);
            Grid.SetColumnSpan(LeftPaneView, 3); // covers right pane + its splitter
        }
    }

    // ---------- Sheets (single hosted ContentDialog, content swapped per ActiveSheet) ----------

    private void OnActiveSheetChanged(ActiveSheet? sheet)
    {
        if (sheet is null)
        {
            _shownSheet = null;
            if (_sheetOpen && _sheetDialog is not null)
            {
                _sheetOpen = false;
                _sheetDialog.Hide();
            }
            return;
        }

        if (_sheetDialog is null)
        {
            _sheetDialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                CloseButtonText = L.Get("Common.Close"),
            };
            _sheetDialog.Closing += (_, _) =>
            {
                // User dismissed the sheet (close button / Esc): sync the VM state.
                // A pending host-key challenge is refused so the connect call cannot hang.
                if (VM.HostKeyChallenge is { } pending)
                    pending.Decision.TrySetResult(false);
                if (VM.ActiveSheet is not null)
                    VM.ActiveSheet = null;
            };
        }
        _sheetDialog.Title = L.Get($"Sheet.{sheet}.Title");
        _sheetDialog.Content = CreateSheetContent(sheet.Value);
        _sheetDialog.PrimaryButtonText = "";
        _sheetDialog.SecondaryButtonText = "";

        _shownSheet = sheet;
        if (!_sheetOpen)
        {
            _sheetOpen = true;
            _ = _sheetDialog.ShowAsync();
        }
    }

    private UserControl CreateSheetContent(ActiveSheet sheet) => sheet switch
    {
        global::ULBTransfer.ViewModels.ActiveSheet.Connect => new ConnectSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.Preferences => new PreferencesSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.NewFolder => new NewFolderSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.Rename => new RenameSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.GoToPath => new GoToPathSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.ConfirmDelete => new ConfirmDeleteSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.ConflictResolution => new ConflictResolutionSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.HostKeyChallenge => new HostKeyChallengeSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.MultiRename => new MultiRenameSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.ArchiveBrowser => new ArchiveBrowserSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.FolderSync => new FolderSyncSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.RecursiveSearch => new RecursiveSearchSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.Checksums => new ChecksumsSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.FileDiff => new FileDiffSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.GitPanel => new GitPanelSheet { VM = VM },
        global::ULBTransfer.ViewModels.ActiveSheet.SmbMount => new SmbMountSheet { VM = VM },
        _ => throw new ArgumentOutOfRangeException(nameof(sheet)),
    };

    // ---------- Menu / toolbar handlers ----------

    private void OnQuitClick(object sender, RoutedEventArgs e) => Close();

    private void OnViewModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item)
            VM.ActiveTab.ViewMode = item.Tag as string == "grid" ? PaneViewMode.Grid : PaneViewMode.List;
    }

    private void OnToggleHiddenClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleMenuFlyoutItem item)
            VM.ActiveTab.ShowHiddenFiles = item.IsChecked;
    }

    private void OnSyncBrowsingClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleMenuFlyoutItem item)
            VM.SyncBrowsingEnabled = item.IsChecked;
    }

    private async void OnAboutClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = L.Get("About.Title"),
            CloseButtonText = L.Get("Common.Close"),
        };
        var panel = new StackPanel { Spacing = 8 };
        var informational = System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
        panel.Children.Add(new TextBlock { Text = L.Fmt("About.Version", App.AppVersion), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = L.Fmt("About.Build", informational), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = L.Fmt("About.BundleId", "be.ulb.transfer"), TextWrapping = TextWrapping.Wrap });
        var link = new HyperlinkButton { Content = L.Get("About.GitHub"), NavigateUri = new Uri("https://github.com/ULB-Transfer/ULB-Transfer-Windows") };
        panel.Children.Add(link);
        dialog.Content = panel;
        await dialog.ShowAsync();
    }
}

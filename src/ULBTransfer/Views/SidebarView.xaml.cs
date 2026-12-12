using System.ComponentModel;
using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class SidebarView : UserControl, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private AppViewModel? _app;
    public AppViewModel App
    {
        get => _app!;
        private set
        {
            _app = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(App)));
        }
    }

    public SidebarView()
    {
        InitializeComponent();
        Localize();
    }

    public void SetApp(AppViewModel app)
    {
        App = app;
        DataContext = app;
    }

    private void Localize()
    {
        HdrConnections.Text = L.Get("Sidebar.Connections");
        HdrSshConfig.Text = L.Get("Sidebar.SshConfig");
        HdrFavorites.Text = L.Get("Sidebar.Favorites");
        HdrQuick.Text = L.Get("Sidebar.QuickLocations");
        HdrVolumes.Text = L.Get("Sidebar.Volumes");
        BtnConnect.Content = L.Get("Sidebar.Connect");
        BtnImportFz.Content = L.Get("Sidebar.ImportFileZilla");
        BtnAddFavorite.Content = L.Get("Sidebar.AddCurrentFolder");
        BtnExportFav.Content = L.Get("Sidebar.Export");
        BtnImportFav.Content = L.Get("Sidebar.Import");
        ToolTipService.SetToolTip(BtnRefreshVolumes, new ToolTip { Content = L.Get("Sidebar.RefreshVolumes") });
    }

    private void OnConnectClick(object sender, RoutedEventArgs e) => App.OpenConnectSheetCommand.Execute(null);
    private void OnImportFzClick(object sender, RoutedEventArgs e) => _ = App.ImportFileZillaXmlCommand.ExecuteAsync(null);
    private void OnAddFavoriteClick(object sender, RoutedEventArgs e) => App.AddCurrentFolderToFavoritesCommand.Execute(null);
    private void OnExportFavClick(object sender, RoutedEventArgs e) => _ = App.ExportFavoritesJsonCommand.ExecuteAsync(null);
    private void OnImportFavClick(object sender, RoutedEventArgs e) => _ = App.ImportFavoritesJsonCommand.ExecuteAsync(null);
    private void OnRefreshVolumesClick(object sender, RoutedEventArgs e) => App.RefreshVolumesCommand.Execute(null);

    private void OnSavedDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement element && element.DataContext is ConnectionProfile profile)
            _ = App.OpenSavedConnectionCommand.ExecuteAsync(profile);
    }

    private void OnSshDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement element && element.DataContext is ConnectionProfile profile)
        {
            App.ConnectEditingProfile = profile;
            App.ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.Connect;
        }
    }

    private void OnFavoriteDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement element && element.DataContext is LocalFavorite favorite)
            App.OpenLocalLocationCommand.Execute(favorite);
    }

    private void OnQuickDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement element && element.DataContext is LocalFavorite favorite)
            App.OpenLocalLocationCommand.Execute(favorite);
    }

    private void OnSavedRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement element || element.DataContext is not ConnectionProfile profile) return;
        var menu = new MenuFlyout();
        void Add(string key, RoutedEventHandler handler)
        {
            var mi = new MenuFlyoutItem { Text = L.Get(key) };
            mi.Click += handler;
            menu.Items.Add(mi);
        }
        Add("Ctx.Connect", (_, _) => _ = App.OpenSavedConnectionCommand.ExecuteAsync(profile));
        Add("Ctx.Edit", (_, _) => { App.ConnectEditingProfile = profile; App.ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.Connect; });
        Add("Ctx.Disconnect", (_, _) => _ = App.DisconnectCommand.ExecuteAsync(profile));
        Add("Ctx.OpenSshTerminal", (_, _) => App.OpenSshInTerminalCommand.Execute(profile));
        Add("Ctx.Delete", (_, _) => App.DeleteSavedConnectionCommand.Execute(profile));
        menu.ShowAt(SavedList, e.GetPosition(SavedList));
    }

    private void OnFavoriteRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement element || element.DataContext is not LocalFavorite favorite) return;
        var menu = new MenuFlyout();
        var mi = new MenuFlyoutItem { Text = L.Get("Ctx.Delete") };
        mi.Click += (_, _) => App.RemoveLocalFavoriteCommand.Execute(favorite);
        menu.Items.Add(mi);
        menu.ShowAt(FavoritesList, e.GetPosition(FavoritesList));
    }
}

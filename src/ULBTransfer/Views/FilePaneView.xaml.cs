using System.ComponentModel;
using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class FilePaneView : UserControl
{
    private PaneViewModel? _pane;
    private AppViewModel? _app;
    private PaneTabViewModel? _tab;
    private bool _applyingSelection;

    public FilePaneView()
    {
        InitializeComponent();
        Localize();
        SortCombo.Items.Add(L.Get("Sort.Name"));
        SortCombo.Items.Add(L.Get("Sort.Size"));
        SortCombo.Items.Add(L.Get("Sort.Date"));
        SortCombo.Items.Add(L.Get("Sort.Extension"));
        SortCombo.SelectedIndex = 0;
    }

    public bool IsActive
    {
        set
        {
            Microsoft.UI.Xaml.Media.Brush inactive;
            try { inactive = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"]; }
            catch { inactive = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray); }
            PaneBorder.BorderBrush = value
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.DodgerBlue)
                : inactive;
        }
    }

    public void SetPane(PaneViewModel pane, AppViewModel app)
    {
        if (_pane is not null) _pane.PropertyChanged -= OnPanePropertyChanged;
        if (_tab is not null) _tab.PropertyChanged -= OnTabPropertyChanged;
        _pane = pane;
        _app = app;
        _pane.PropertyChanged += OnPanePropertyChanged;
        BindTab(_pane.ActiveTab);
        RefreshChrome();
    }

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PaneViewModel.ActiveTab) or nameof(PaneViewModel.Tabs))
        {
            if (_pane is not null)
            {
                if (_tab is not null) _tab.PropertyChanged -= OnTabPropertyChanged;
                BindTab(_pane.ActiveTab);
            }
            RefreshChrome();
        }
    }

    private void BindTab(PaneTabViewModel tab)
    {
        _tab = tab;
        _tab.PropertyChanged += OnTabPropertyChanged;
        ListFiles.ItemsSource = tab.DisplayedItems;
        GridFiles.ItemsSource = tab.DisplayedItems;
        ApplyViewMode();
        RebuildBreadcrumb();
        ApplySelectionFromViewModel();
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PaneTabViewModel.DisplayedItems):
                if (_tab is not null)
                {
                    ListFiles.ItemsSource = _tab.DisplayedItems;
                    GridFiles.ItemsSource = _tab.DisplayedItems;
                }
                break;
            case nameof(PaneTabViewModel.CurrentPath):
            case nameof(PaneTabViewModel.PathSegments):
            case nameof(PaneTabViewModel.TabTitle):
                RebuildBreadcrumb();
                break;
            case nameof(PaneTabViewModel.IsLoading):
                LoadingRing.IsActive = _tab?.IsLoading ?? false;
                break;
            case nameof(PaneTabViewModel.ErrorMessage):
                ErrorBar.Message = _tab?.ErrorMessage ?? "";
                ErrorBar.IsOpen = !string.IsNullOrEmpty(_tab?.ErrorMessage);
                break;
            case nameof(PaneTabViewModel.ViewMode):
                ApplyViewMode();
                break;
            case nameof(PaneTabViewModel.SelectedItems):
                ApplySelectionFromViewModel();
                break;
            case nameof(PaneTabViewModel.SortField):
                SortCombo.SelectedIndex = _tab?.SortField switch
                {
                    FileSortField.Size => 1,
                    FileSortField.ModificationDate => 2,
                    FileSortField.Extension => 3,
                    _ => 0,
                };
                break;
        }
    }

    // ---------- Chrome ----------

    private void Localize()
    {
        ToolTipService.SetToolTip(BtnBack, ToolTip(L.Get("Pane.Back")));
        ToolTipService.SetToolTip(BtnForward, ToolTip(L.Get("Pane.Forward")));
        ToolTipService.SetToolTip(BtnUp, ToolTip(L.Get("Pane.Up")));
        ToolTipService.SetToolTip(BtnReload, ToolTip(L.Get("Pane.Reload")));
        ToolTipService.SetToolTip(BtnSortAsc, ToolTip(L.Get("Pane.SortDirection")));
        ToolTipService.SetToolTip(BtnViewMode, ToolTip(L.Get("Pane.ToggleView")));
        FilterBox.PlaceholderText = L.Get("Pane.Filter");
    }

    private static ToolTip ToolTip(string text) => new() { Content = text };

    private void RefreshChrome()
    {
        if (_tab is null) return;
        BtnBack.IsEnabled = _tab.CanGoBack;
        BtnForward.IsEnabled = _tab.CanGoForward;
        BtnUp.IsEnabled = _tab.CanGoUp;
        LoadingRing.IsActive = _tab.IsLoading;
        ErrorBar.IsOpen = !string.IsNullOrEmpty(_tab.ErrorMessage);
        ErrorBar.Message = _tab.ErrorMessage ?? "";
        ApplyViewMode();
        RebuildBreadcrumb();
    }

    private void RebuildBreadcrumb()
    {
        Breadcrumb.Children.Clear();
        if (_tab is null) return;
        foreach (var segment in _tab.PathSegments)
        {
            var button = new Button
            {
                Content = segment.Title,
                Padding = new Thickness(6, 2, 6, 2),
                Tag = segment.Path,
                FontSize = 12,
            };
            button.Click += (_, _) => _tab.Navigate((string)button.Tag);
            Breadcrumb.Children.Add(button);
            Breadcrumb.Children.Add(new TextBlock { Text = "/", VerticalAlignment = VerticalAlignment.Center, FontSize = 11,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Resources["TextFillColorSecondaryBrush"] });
        }
        if (Breadcrumb.Children.Count > 0) Breadcrumb.Children.RemoveAt(Breadcrumb.Children.Count - 1);
    }

    private void ApplyViewMode()
    {
        var grid = _tab?.ViewMode == PaneViewMode.Grid;
        ListFiles.Visibility = grid == true ? Visibility.Collapsed : Visibility.Visible;
        GridFiles.Visibility = grid == true ? Visibility.Visible : Visibility.Collapsed;
        ViewModeIcon.Glyph = grid == true ? "\uE8FD" : "\uE71B"; // grid / list glyphs
    }

    // ---------- Selection sync ----------

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingSelection || _tab is null) return;
        _applyingSelection = true;
        try
        {
            foreach (var added in e.AddedItems.Cast<FileItem>())
                if (!_tab.SelectedIDs.Contains(added.Id)) _tab.SelectedIDs.Add(added.Id);
            foreach (var removed in e.RemovedItems.Cast<FileItem>())
                _tab.SelectedIDs.Remove(removed.Id);
            _tab.OnSelectionChanged();
        }
        finally { _applyingSelection = false; }
    }

    private void ApplySelectionFromViewModel()
    {
        if (_tab is null) return;
        _applyingSelection = true;
        try
        {
            ListViewBase view = _tab?.ViewMode == PaneViewMode.Grid ? GridFiles : ListFiles;
            view.SelectedItems.Clear();
            foreach (var item in _tab.SelectedItems)
                view.SelectedItems.Add(item);
        }
        finally { _applyingSelection = false; }
    }

    // ---------- Toolbar ----------

    private void OnBackClick(object sender, RoutedEventArgs e) => _tab?.GoBack();
    private void OnForwardClick(object sender, RoutedEventArgs e) => _tab?.GoForward();
    private void OnUpClick(object sender, RoutedEventArgs e) => _tab?.GoUp();
    private async void OnReloadClick(object sender, RoutedEventArgs e) { if (_tab is not null) await _tab.ReloadAsync(); }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_tab is null || _applyingSelection) return;
        _tab.SortField = SortCombo.SelectedIndex switch
        {
            1 => FileSortField.Size,
            2 => FileSortField.ModificationDate,
            3 => FileSortField.Extension,
            _ => FileSortField.Name,
        };
    }

    private void OnSortAscClick(object sender, RoutedEventArgs e)
    {
        if (_tab is null) return;
        _tab.SortAscending = !_tab.SortAscending;
        BtnSortAsc.Opacity = _tab.SortAscending ? 1 : 0.45;
    }

    private void OnViewModeClick(object sender, RoutedEventArgs e)
    {
        if (_tab is null) return;
        _tab.ViewMode = _tab.ViewMode == PaneViewMode.List ? PaneViewMode.Grid : PaneViewMode.List;
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        if (_tab is not null) _tab.FilterText = FilterBox.Text;
    }

    // ---------- Items ----------

    private void OnItemDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement element && element.DataContext is FileItem item && _app is not null)
            _app.OpenItemCommand.Execute(item);
    }

    private FileItem? _rightTappedItem;

    private void OnItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement element && element.DataContext is FileItem item)
        {
            _rightTappedItem = item;
            ListViewBase view = _tab?.ViewMode == PaneViewMode.Grid ? GridFiles : ListFiles;
            if (!view.SelectedItems.Contains(item))
            {
                view.SelectedItems.Clear();
                view.SelectedItems.Add(item);
            }
            BuildContextMenu(item).ShowAt(view, e.GetPosition(view));
        }
    }

    private MenuFlyout BuildContextMenu(FileItem item)
    {
        var menu = new MenuFlyout();
        void Add(string key, RoutedEventHandler handler, bool enabled = true)
        {
            var mi = new MenuFlyoutItem { Text = L.Get(key), IsEnabled = enabled };
            mi.Click += handler;
            menu.Items.Add(mi);
        }
        Add("Ctx.Open", (_, _) => _app?.OpenItemCommand.Execute(item));
        Add("Ctx.Preview", (_, _) => { if (_app is not null && _tab is not null) _ = _app.ShowPreviewAsync(item, _tab.Endpoint, _pane?.Side ?? PaneSide.Left); });
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Ctx.Copy", (_, _) => _app?.CopySelectedCommand.Execute(null));
        Add("Ctx.Move", (_, _) => _app?.MoveSelectedCommand.Execute(null));
        Add("Ctx.Rename", (_, _) => _app?.OpenRenameSheetCommand.Execute(item));
        Add("Ctx.Delete", (_, _) => _app?.OpenDeleteSheetCommand.Execute(null));
        Add("Ctx.SelectAll", (_, _) => _tab?.SelectAll());
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Ctx.Checksums", (_, _) => _app?.OpenChecksumsSheetCommand.Execute(null));
        if (_tab?.Endpoint is PaneEndpoint.RemoteEndpoint remote)
        {
            Add("Ctx.Chmod", (_, _) => ShowChmodDialog(item));
            Add("Ctx.OpenSshTerminal", (_, _) => _app?.OpenSshInTerminalCommand.Execute(remote.Profile));
        }
        else
        {
            Add("Ctx.Chmod", (_, _) => ShowChmodDialog(item));
            Add("Ctx.OpenExplorer", (_, _) => _app?.OpenInExplorerCommand.Execute(item.IsDirectory ? item.Path : Path.GetDirectoryName(item.Path)));
            Add("Ctx.OpenTerminal", (_, _) => _app?.OpenInTerminalCommand.Execute(item.IsDirectory ? item.Path : Path.GetDirectoryName(item.Path)));
        }
        return menu;
    }

    private async void ShowChmodDialog(FileItem item)
    {
        if (_app is null || _tab is null) return;
        var box = new TextBox { Text = Convert.ToString(item.PosixPermissions ?? 0, 8), Width = 90 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = L.Fmt("Chmod.Title", item.Name),
            Content = box,
            PrimaryButtonText = L.Get("Common.OK"),
            CloseButtonText = L.Get("Common.Cancel"),
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            try { await _app.ChangePermissionsAsync(item, _pane?.Side ?? PaneSide.Left, Convert.ToInt32(box.Text.Trim(), 8)); }
            catch (Exception error) { _app.Toast(L.Fmt("Toast.ChmodFailed", error.Message), ToastKind.Error); }
        }
    }
}

namespace ULBTransfer.ViewModels;

/// <summary>One tab of a pane: an endpoint + a browsable path with history.</summary>
public partial class PaneTabViewModel : ObservableObject
{
    private readonly AppViewModel _app;
    private int _reloadGeneration;

    [ObservableProperty] private Guid _id = Guid.NewGuid();
    [ObservableProperty] private PaneEndpoint _endpoint;
    [ObservableProperty] private string _currentPath;
    [ObservableProperty] private ObservableCollection<FileItem> _items = new();
    [ObservableProperty] private ObservableCollection<string> _selectedIDs = new();
    [ObservableProperty] private FileSortField _sortField = FileSortField.Name;
    [ObservableProperty] private bool _sortAscending = true;
    [ObservableProperty] private bool _foldersFirst = true;
    [ObservableProperty] private PaneViewMode _viewMode = PaneViewMode.List;
    [ObservableProperty] private string _filterText = "";
    [ObservableProperty] private bool _showHiddenFiles;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _errorMessage;

    public List<string> BackStack { get; } = new();
    public List<string> ForwardStack { get; } = new();

    public PaneTabViewModel(AppViewModel app, PaneEndpoint endpoint, string path)
    {
        _app = app;
        _endpoint = endpoint;
        _currentPath = path;
        _showHiddenFiles = app.Preferences.ShowHiddenByDefault;
        _viewMode = app.Preferences.DefaultViewMode.Equals("grid", StringComparison.OrdinalIgnoreCase)
            ? PaneViewMode.Grid
            : PaneViewMode.List;
    }

    public string TabTitle
    {
        get
        {
            var name = Endpoint is PaneEndpoint.RemoteEndpoint remote
                ? $"{remote.Profile.Name} ({remote.Profile.Host})"
                : Paths.RootOf(Endpoint) is var root && CurrentPath == root ? L.Get("Pane.LocalComputer") : CurrentPath;
            var leaf = Paths.Segments(Endpoint, CurrentPath).LastOrDefault();
            var leafTitle = leaf.Title ?? name;
            return Endpoint is PaneEndpoint.RemoteEndpoint ? $"{leafTitle} — {name}" : leafTitle;
        }
    }

    public bool CanGoBack => BackStack.Count > 0;
    public bool CanGoForward => ForwardStack.Count > 0;
    public bool CanGoUp => Paths.Parent(Endpoint, CurrentPath) is not null;

    public IReadOnlyList<(string Title, string Path)> PathSegments => Paths.Segments(Endpoint, CurrentPath);

    /// <summary>Items after filter + sort.</summary>
    public IEnumerable<FileItem> DisplayedItems
    {
        get
        {
            IEnumerable<FileItem> query = Items;
            if (!ShowHiddenFiles)
                query = query.Where(i => !i.IsHidden);
            if (!string.IsNullOrWhiteSpace(FilterText))
                query = query.Where(i => i.Name.Contains(FilterText, StringComparison.OrdinalIgnoreCase));
            return query.OrderBy(i => i, Comparer<FileItem>.Create(CompareItems)).ToList();
        }
    }

    private int CompareItems(FileItem a, FileItem b)
    {
        if (FoldersFirst)
        {
            var folder = b.IsDirectory.CompareTo(a.IsDirectory);
            if (folder != 0) return folder;
        }
        var comparison = SortField switch
        {
            FileSortField.Size => a.Size.CompareTo(b.Size),
            FileSortField.ModificationDate => Nullable.Compare(a.ModificationDate, b.ModificationDate),
            FileSortField.Extension => string.Compare(a.FileExtension ?? "", b.FileExtension ?? "", StringComparison.OrdinalIgnoreCase),
            _ => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase),
        };
        return SortAscending ? comparison : -comparison;
    }

    public IReadOnlyList<FileItem> SelectedItems =>
        Items.Where(i => SelectedIDs.Contains(i.Id)).ToList();

    public long TotalSelectedBytes => SelectedItems.Sum(i => i.IsDirectory ? 0 : i.Size);

    partial void OnFilterTextChanged(string value) => OnPropertyChanged(nameof(DisplayedItems));
    partial void OnShowHiddenFilesChanged(bool value) => OnPropertyChanged(nameof(DisplayedItems));
    partial void OnSortFieldChanged(FileSortField value) => OnPropertyChanged(nameof(DisplayedItems));
    partial void OnSortAscendingChanged(bool value) => OnPropertyChanged(nameof(DisplayedItems));
    partial void OnFoldersFirstChanged(bool value) => OnPropertyChanged(nameof(DisplayedItems));
    partial void OnItemsChanged(ObservableCollection<FileItem> value)
    {
        OnPropertyChanged(nameof(DisplayedItems));
        OnPropertyChanged(nameof(SelectedItems));
        OnPropertyChanged(nameof(TotalSelectedBytes));
    }

    public void ToggleSort(FileSortField field)
    {
        if (SortField == field) SortAscending = !SortAscending;
        else { SortField = field; SortAscending = true; }
    }

    public void SelectAll()
    {
        SelectedIDs.Clear();
        foreach (var item in DisplayedItems) SelectedIDs.Add(item.Id);
        OnPropertyChanged(nameof(SelectedItems));
        OnPropertyChanged(nameof(TotalSelectedBytes));
    }

    public void InvertSelection()
    {
        var displayed = DisplayedItems.ToList();
        var newSelection = displayed.Where(i => !SelectedIDs.Contains(i.Id)).Select(i => i.Id).ToList();
        SelectedIDs.Clear();
        foreach (var id in newSelection) SelectedIDs.Add(id);
        OnPropertyChanged(nameof(SelectedItems));
        OnPropertyChanged(nameof(TotalSelectedBytes));
    }

    public void ClearSelection()
    {
        SelectedIDs.Clear();
        OnSelectionChanged();
    }

    /// <summary>Raises change notifications for the selection-derived properties.</summary>
    public void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedItems));
        OnPropertyChanged(nameof(TotalSelectedBytes));
    }

    public void SwitchEndpoint(PaneEndpoint newEndpoint, string path)
    {
        Endpoint = newEndpoint;
        BackStack.Clear();
        ForwardStack.Clear();
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(TabTitle));
        Navigate(path, recordHistory: false);
    }

    public void Navigate(string path, bool recordHistory = true)
    {
        var normalized = Paths.IsRemote(Endpoint) ? Paths.NormalizeRemote(path) : path;
        if (string.Equals(normalized, CurrentPath, StringComparison.Ordinal)) return;
        if (recordHistory)
        {
            BackStack.Add(CurrentPath);
            ForwardStack.Clear();
        }
        CurrentPath = normalized;
        ErrorMessage = null;
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(PathSegments));
        _ = ReloadAsync();
    }

    public void GoBack()
    {
        if (BackStack.Count == 0) return;
        var target = BackStack[^1];
        BackStack.RemoveAt(BackStack.Count - 1);
        ForwardStack.Add(CurrentPath);
        CurrentPath = target;
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(PathSegments));
        _ = ReloadAsync();
    }

    public void GoForward()
    {
        if (ForwardStack.Count == 0) return;
        var target = ForwardStack[^1];
        ForwardStack.RemoveAt(ForwardStack.Count - 1);
        BackStack.Add(CurrentPath);
        CurrentPath = target;
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(PathSegments));
        _ = ReloadAsync();
    }

    public void GoUp()
    {
        var parent = Paths.Parent(Endpoint, CurrentPath);
        if (parent is not null) Navigate(parent);
    }

    /// <summary>Lists the current directory. For a remote endpoint without a live backend,
    /// goes through ConnectionManager.EnsureBackendAsync (auto-reconnect when enabled).</summary>
    public async Task ReloadAsync()
    {
        var generation = ++_reloadGeneration;
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            var backend = await _app.ConnectionManager.EnsureBackendAsync(Endpoint);
            var listed = await backend.ListDirectoryAsync(CurrentPath);
            if (generation != _reloadGeneration) return; // a newer reload superseded this one
            Items = new ObservableCollection<FileItem>(listed);
            SelectedIDs.Clear();
        }
        catch (Exception error)
        {
            if (generation != _reloadGeneration) return;
            ErrorMessage = error.Message;
            ActivityLogStore.Shared.Log(LogLevel.Error, "UI", $"{L.Get("Log.ListingFailed")} {CurrentPath} : {error.Message}");
        }
        finally
        {
            if (generation == _reloadGeneration) IsLoading = false;
        }
    }
}

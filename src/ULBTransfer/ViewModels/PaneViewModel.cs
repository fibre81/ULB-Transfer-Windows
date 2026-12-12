namespace ULBTransfer.ViewModels;

/// <summary>One pane (left or right): a list of tabs with one active tab.</summary>
public partial class PaneViewModel : ObservableObject
{
    private readonly AppViewModel _app;

    [ObservableProperty] private ObservableCollection<PaneTabViewModel> _tabs = new();
    [ObservableProperty] private Guid _activeTabID;

    public PaneViewModel(AppViewModel app, PaneSide side)
    {
        _app = app;
        Side = side;
    }

    public PaneSide Side { get; }

    public PaneTabViewModel ActiveTab
    {
        get
        {
            var tab = Tabs.FirstOrDefault(t => t.Id == ActiveTabID) ?? Tabs.FirstOrDefault();
            if (tab is not null && tab.Id != ActiveTabID) ActiveTabID = tab.Id;
            return tab!;
        }
    }

    partial void OnTabsChanged(ObservableCollection<PaneTabViewModel> value)
    {
        // Default tabs are opened explicitly by AppViewModel (ctor / session restore),
        // so here we only repair the active-tab pointer.
        if (value.Count > 0 && !value.Any(t => t.Id == ActiveTabID))
            ActiveTabID = value[0].Id;
        OnPropertyChanged(nameof(ActiveTab));
    }

    partial void OnActiveTabIDChanged(Guid value) => OnPropertyChanged(nameof(ActiveTab));

    public PaneTabViewModel OpenNewTab(PaneEndpoint endpoint, string? path = null)
    {
        var resolved = path ?? DefaultPathFor(endpoint);
        var tab = new PaneTabViewModel(_app, endpoint, resolved);
        Tabs.Add(tab);
        ActiveTabID = tab.Id;
        OnPropertyChanged(nameof(ActiveTab));
        _ = tab.ReloadAsync();
        return tab;
    }

    private static string DefaultPathFor(PaneEndpoint endpoint) =>
        Paths.IsRemote(endpoint)
            ? "/"
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public void SelectTab(Guid id)
    {
        if (Tabs.Any(t => t.Id == id)) ActiveTabID = id;
    }

    public void CloseTab(Guid id)
    {
        var index = Tabs.ToList().FindIndex(t => t.Id == id);
        if (index < 0) return;
        Tabs.RemoveAt(index);
        if (ActiveTabID == id && Tabs.Count > 0)
            ActiveTabID = Tabs[Math.Max(0, index - 1)].Id;
        OnPropertyChanged(nameof(ActiveTab));
    }

    public void CloseTabsForConnection(Guid profileId)
    {
        var toClose = Tabs
            .Where(t => t.Endpoint is PaneEndpoint.RemoteEndpoint remote && remote.Profile.Id == profileId)
            .Select(t => t.Id)
            .ToList();
        foreach (var id in toClose) CloseTab(id);
    }

    /// <summary>Re-attaches property-change forwarding (used after pane swap).</summary>
    public void Rebind() => OnPropertyChanged(nameof(ActiveTab));
}

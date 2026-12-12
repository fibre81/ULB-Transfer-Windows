using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class GitPanelSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public GitPanelSheet()
    {
        InitializeComponent();
        BtnRefresh.Content = L.Get("Git.Refresh");
        BtnClose.Content = L.Get("Common.Close");
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (VM is null) return;
        var state = VM.GitState;
        BranchText.Text = state.IsRepo ? L.Fmt("Git.Branch", state.Branch) : L.Get("Git.NotARepoShort");
        DirtyText.Text = state.IsRepo ? L.Fmt("Git.Dirty", state.DirtyCount) : "";
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await VM.RefreshGitPanelAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

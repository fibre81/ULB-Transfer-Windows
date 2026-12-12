using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class FolderSyncSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public FolderSyncSheet()
    {
        InitializeComponent();
        BtnApply.Content = L.Get("Sync.Apply");
        BtnCancel.Content = L.Get("Common.Cancel");
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (VM is null) return;
        SummaryText.Text = L.Fmt("Sync.Summary", VM.SyncRows.Count,
            VM.ActiveTab.CurrentPath, VM.InactiveTab.CurrentPath);
    }

    private async void OnApplyClick(object sender, RoutedEventArgs e) => await VM.ApplySyncPlanAsync();

    private void OnCancelClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

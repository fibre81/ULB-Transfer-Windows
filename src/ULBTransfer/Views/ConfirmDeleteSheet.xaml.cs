using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class ConfirmDeleteSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public ConfirmDeleteSheet()
    {
        InitializeComponent();
        BtnDelete.Content = L.Get("Delete.Confirm");
        BtnCancel.Content = L.Get("Common.Cancel");
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (VM is null) return;
        QuestionText.Text = L.Fmt("Delete.Question", VM.DeleteTargets.Count);
        ItemsList.ItemsSource = VM.DeleteTargets;
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        try { await VM.DeleteItemsAsync(VM.DeleteTargets, VM.SheetSide); }
        catch (Exception error) { VM.Toast(error.Message, ToastKind.Error); }
        VM.ActiveSheet = null;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

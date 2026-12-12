using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class RenameSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public RenameSheet()
    {
        InitializeComponent();
        NameBox.PlaceholderText = L.Get("Rename.Placeholder");
        BtnOK.Content = L.Get("Common.OK");
        BtnCancel.Content = L.Get("Common.Cancel");
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (VM is null) return;
        if (VM.RenameTarget is { } item)
        {
            NameBox.Text = item.Name;
            NameBox.SelectAll();
            NameBox.Loaded += (_, _) => NameBox.Focus(FocusState.Programmatic);
        }
    }

    private async void OnOkClick(object sender, RoutedEventArgs e)
    {
        var item = VM.RenameTarget;
        var newName = NameBox.Text.Trim();
        if (item is null) { VM.ActiveSheet = null; return; }
        if (!SecurityValidator.IsSafeSingleEntryName(newName))
        {
            ErrorText.Text = L.Fmt("Toast.UnsafeName", newName);
            return;
        }
        try
        {
            await VM.RenameItemAsync(item, VM.SheetSide, newName);
            VM.ActiveSheet = null;
        }
        catch (Exception error)
        {
            ErrorText.Text = error.Message;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

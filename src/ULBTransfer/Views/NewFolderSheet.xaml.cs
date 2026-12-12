using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class NewFolderSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public NewFolderSheet()
    {
        InitializeComponent();
        NameBox.PlaceholderText = L.Get("NewFolder.Placeholder");
        BtnOK.Content = L.Get("Common.OK");
        BtnCancel.Content = L.Get("Common.Cancel");
        NameBox.Loaded += (_, _) => NameBox.Focus(FocusState.Programmatic);
    }

    private async void OnOkClick(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (!SecurityValidator.IsSafeSingleEntryName(name))
        {
            ErrorText.Text = L.Fmt("Toast.UnsafeName", name);
            return;
        }
        try
        {
            await VM.CreateFolderAsync(VM.SheetSide, name);
            VM.ActiveSheet = null;
        }
        catch (Exception error)
        {
            ErrorText.Text = error.Message;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

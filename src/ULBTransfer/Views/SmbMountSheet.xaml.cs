using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class SmbMountSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public SmbMountSheet()
    {
        InitializeComponent();
        HintText.Text = L.Get("Smb.Hint");
        UrlBox.PlaceholderText = "smb://serveur/partage";
        BtnMount.Content = L.Get("Smb.Mount");
        BtnCancel.Content = L.Get("Common.Cancel");
    }

    private void OnMountClick(object sender, RoutedEventArgs e)
    {
        VM.MountNetworkShareCommand.Execute(UrlBox.Text.Trim());
        VM.ActiveSheet = null;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

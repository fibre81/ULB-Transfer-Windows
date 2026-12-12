using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class FileDiffSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public FileDiffSheet()
    {
        InitializeComponent();
        BtnClose.Content = L.Get("Common.Close");
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

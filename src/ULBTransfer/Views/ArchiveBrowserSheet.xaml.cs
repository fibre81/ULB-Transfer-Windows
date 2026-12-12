using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class ArchiveBrowserSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public ArchiveBrowserSheet()
    {
        InitializeComponent();
        BtnExtract.Content = L.Get("Archive.Extract");
        BtnClose.Content = L.Get("Common.Close");
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (VM is null) return;
        if (VM.ArchiveTarget is { } archive)
            ArchiveName.Text = L.Fmt("Archive.Browsing", archive.Name);
    }

    private async void OnExtractClick(object sender, RoutedEventArgs e) => await VM.ExtractArchiveAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class GoToPathSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public GoToPathSheet()
    {
        InitializeComponent();
        PathBox.PlaceholderText = L.Get("GoToPath.Placeholder");
        BtnOK.Content = L.Get("Common.Go");
        BtnCancel.Content = L.Get("Common.Cancel");
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (VM is null) return;
        PathBox.Text = VM.Pane(VM.SheetSide).ActiveTab.CurrentPath;
        PathBox.Loaded += (_, _) => { PathBox.Focus(FocusState.Programmatic); PathBox.SelectAll(); };
    }

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        var path = PathBox.Text.Trim();
        if (path.Length > 0)
            VM.Pane(VM.SheetSide).ActiveTab.Navigate(path);
        VM.ActiveSheet = null;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

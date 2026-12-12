using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class MultiRenameSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public MultiRenameSheet()
    {
        InitializeComponent();
        SearchBox.PlaceholderText = L.Get("MultiRename.Search");
        ReplaceBox.PlaceholderText = L.Get("MultiRename.Replace");
        RegexBox.Content = L.Get("MultiRename.Regex");
        CaseSensitiveBox.Content = L.Get("MultiRename.CaseSensitive");
        PrefixBox.PlaceholderText = L.Get("MultiRename.Prefix");
        SuffixBox.PlaceholderText = L.Get("MultiRename.Suffix");
        PreserveExtBox.Content = L.Get("MultiRename.PreserveExtension");
        BtnApply.Content = L.Get("MultiRename.Apply");
        BtnCancel.Content = L.Get("Common.Cancel");
    }

    private async void OnOptionsChanged(object sender, object e)
    {
        if (VM is null) return;
        VM.MultiRenameOptions.SearchText = SearchBox.Text;
        VM.MultiRenameOptions.ReplaceText = ReplaceBox.Text;
        VM.MultiRenameOptions.UseRegex = RegexBox.IsChecked == true;
        VM.MultiRenameOptions.CaseSensitive = CaseSensitiveBox.IsChecked == true;
        VM.MultiRenameOptions.Prefix = PrefixBox.Text;
        VM.MultiRenameOptions.Suffix = SuffixBox.Text;
        VM.MultiRenameOptions.PreserveExtension = PreserveExtBox.IsChecked == true;
        await VM.RefreshMultiRenamePreviewAsync();
    }

    private async void OnApplyClick(object sender, RoutedEventArgs e)
    {
        await VM.ApplyMultiRenameAsync();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

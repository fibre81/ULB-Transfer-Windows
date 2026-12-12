using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class RecursiveSearchSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    public RecursiveSearchSheet()
    {
        InitializeComponent();
        QueryBox.PlaceholderText = L.Get("Search.Placeholder");
        RegexBox.Content = L.Get("Search.Regex");
        HiddenBox.Content = L.Get("Search.IncludeHidden");
        DirsBox.Content = L.Get("Search.IncludeDirectories");
        BtnSearch.Content = L.Get("Search.Start");
        BtnClose.Content = L.Get("Common.Close");
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        await VM.RunSearchAsync(QueryBox.Text, RegexBox.IsChecked == true,
            HiddenBox.IsChecked == true, DirsBox.IsChecked == true);
    }

    private async void OnResultDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement element && element.DataContext is SearchResultRow row)
            await VM.RevealSearchResultAsync(row);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => VM.ActiveSheet = null;
}

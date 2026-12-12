using System.ComponentModel;
using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class PreviewPaneView : UserControl, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private AppViewModel? _app;
    public AppViewModel App
    {
        get => _app!;
        private set
        {
            if (_app is not null) _app.PropertyChanged -= OnVmPropertyChanged;
            _app = value;
            _app.PropertyChanged += OnVmPropertyChanged;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(App)));
        }
    }

    public PreviewPaneView()
    {
        InitializeComponent();
        EmptyHint.Text = L.Get("Preview.Empty");
        ToolTipService.SetToolTip(BtnClosePreview, new ToolTip { Content = L.Get("Preview.Close") });
    }

    public void SetApp(AppViewModel app) => App = app;

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppViewModel.PreviewFileItem) && App.PreviewFileItem is { } item)
        {
            InfoName.Text = $"{L.Get("Preview.Name")} : {item.Name}  ({(item.IsDirectory ? L.Get("Preview.Folder") : Format.Bytes(item.Size))})";
            InfoMeta.Text = $"{L.Get("Preview.Path")} : {item.Path}\n" +
                            $"{L.Get("Preview.Modified")} : {Format.Date(item.ModificationDate)}   " +
                            $"{L.Get("Preview.Permissions")} : {item.PermissionsString}";
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => App.ClosePreviewCommand.Execute(null);
}

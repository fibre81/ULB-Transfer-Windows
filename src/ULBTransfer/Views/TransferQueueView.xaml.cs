using System.ComponentModel;
using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class TransferQueueView : UserControl, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private AppViewModel? _app;
    public AppViewModel App
    {
        get => _app!;
        private set
        {
            _app = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(App)));
        }
    }

    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public TransferQueueView()
    {
        InitializeComponent();
        Localize();
        _refreshTimer.Tick += (_, _) => RefreshTasks();
        _refreshTimer.Start();
        Loaded += (_, _) => RefreshTasks();
    }

    public void SetApp(AppViewModel app)
    {
        App = app;
        LogList.ItemsSource = ActivityLogStore.Shared.Entries;
        RefreshTasks();
    }

    private void Localize()
    {
        TabQueue.Header = L.Get("Queue.Title");
        TabLog.Header = L.Get("Log.Title");
        BtnClearFinished.Content = L.Get("Queue.ClearFinished");
        BtnExportLog.Content = L.Get("Log.Export");
    }

    private void RefreshTasks()
    {
        if (App is null) return;
        var tasks = App.TransferManager.Tasks;
        TasksList.ItemsSource = null;
        TasksList.ItemsSource = tasks;
        var active = tasks.Count(t => t.Status is TransferStatus.Queued or TransferStatus.Running);
        QueueSummary.Text = L.Fmt("Queue.Summary", tasks.Count, active);
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        var queueSelected = BottomTabs.SelectedIndex == 0;
        QueuePane.Visibility = queueSelected ? Visibility.Visible : Visibility.Collapsed;
        LogPane.Visibility = queueSelected ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnClearFinishedClick(object sender, RoutedEventArgs e) => App.ClearFinishedTransfersCommand.Execute(null);
    private void OnExportLogClick(object sender, RoutedEventArgs e) => App.ExportLogCommand.Execute(null);

    private void OnCancelTaskClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is TransferTaskItem task)
            App.CancelTransferCommand.Execute(task);
    }

    private void OnRetryTaskClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is TransferTaskItem task)
            App.RetryTransferCommand.Execute(task);
    }
}

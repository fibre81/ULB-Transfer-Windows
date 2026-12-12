using ULBTransfer.ViewModels;

namespace ULBTransfer.Views;

public sealed partial class ConflictResolutionSheet : UserControl
{
    public AppViewModel VM { get; set; } = null!;

    private readonly Dictionary<ConflictChoice, RadioButton> _radios = new();
    private ConflictChoice _choice = ConflictChoice.KeepBoth;

    public ConflictResolutionSheet()
    {
        InitializeComponent();
        BtnApply.Content = L.Get("Conflict.Apply");
        BtnCancel.Content = L.Get("Common.Cancel");
        AddChoice(ConflictChoice.KeepBoth, "Conflict.KeepBoth");
        AddChoice(ConflictChoice.Overwrite, "Conflict.Overwrite");
        AddChoice(ConflictChoice.OverwriteIfNewer, "Conflict.OverwriteIfNewer");
        AddChoice(ConflictChoice.Skip, "Conflict.Skip");
    }

    private void AddChoice(ConflictChoice choice, string key)
    {
        var radio = new RadioButton { Content = L.Get(key), GroupName = "conflict", Tag = choice };
        radio.Checked += (_, _) => _choice = choice;
        if (choice == _choice) radio.IsChecked = true;
        _radios[choice] = radio;
        ChoicesPanel.Children.Add(radio);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (VM is null) return;
        if (VM.PendingBatch is { } batch)
        {
            SummaryText.Text = L.Fmt("Conflict.Summary", batch.Conflicts.Count, batch.Items.Count);
            ConflictList.ItemsSource = batch.Conflicts;
        }
    }

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        VM.ResolveConflictBatch(_choice);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        VM.PendingBatch = null;
        VM.ActiveSheet = null;
    }
}

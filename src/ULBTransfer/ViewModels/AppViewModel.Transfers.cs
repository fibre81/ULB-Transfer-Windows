namespace ULBTransfer.ViewModels;

/// <summary>Transfers: enqueue with conflict detection, conflict-resolution sheet.</summary>
public partial class AppViewModel
{
    /// <summary>Copies (F5) or moves (F6) the active pane selection into the opposite pane.</summary>
    [RelayCommand]
    private async Task TransferSelectedToOppositePaneAsync(bool move)
    {
        var items = ActiveTab.SelectedItems.ToList();
        if (items.Count == 0)
        {
            Toast(L.Get("Toast.NoSelection"), ToastKind.Warning);
            return;
        }
        await InitiateTransferAsync(items, ActiveTab.Endpoint, InactiveTab.Endpoint, InactiveTab.CurrentPath, move);
    }

    [RelayCommand] private Task CopySelectedAsync() => TransferSelectedToOppositePaneAsync(move: false);
    [RelayCommand] private Task MoveSelectedAsync() => TransferSelectedToOppositePaneAsync(move: true);

    /// <summary>Builds the pending batch; opens the conflict sheet when names collide,
    /// otherwise enqueues immediately with Overwrite.</summary>
    public async Task InitiateTransferAsync(
        IReadOnlyList<FileItem> items,
        PaneEndpoint sourceEndpoint,
        PaneEndpoint destinationEndpoint,
        string destinationDir,
        bool move)
    {
        try
        {
            var destinationBackend = await ConnectionManager.EnsureBackendAsync(destinationEndpoint);
            var existing = await destinationBackend.ListDirectoryAsync(destinationDir);
            var batch = new PendingTransferBatch
            {
                Items = items.ToList(),
                Source = sourceEndpoint,
                Destination = destinationEndpoint,
                DestinationDir = destinationDir,
                Move = move,
                ExistingDestinationItems = existing.ToList(),
            };
            if (batch.Conflicts.Count > 0)
            {
                PendingBatch = batch;
                ActiveSheet = global::ULBTransfer.ViewModels.ActiveSheet.ConflictResolution;
            }
            else
            {
                EnqueueBatch(batch, ConflictResolution.Overwrite);
            }
        }
        catch (Exception error)
        {
            Toast(L.Fmt("Toast.TransferFailed", error.Message), ToastKind.Error);
            ActivityLogStore.Shared.Log(LogLevel.Error, "Transfert", error.Message);
        }
    }

    /// <summary>Called by the conflict-resolution sheet with the user's choice.</summary>
    public void ResolveConflictBatch(ConflictChoice choice)
    {
        if (PendingBatch is null) return;
        var resolution = choice switch
        {
            ConflictChoice.Skip => ConflictResolution.Skip,
            ConflictChoice.OverwriteIfNewer => ConflictResolution.OverwriteIfNewer,
            ConflictChoice.KeepBoth => ConflictResolution.KeepBoth,
            _ => ConflictResolution.Overwrite,
        };
        EnqueueBatch(PendingBatch, resolution);
        PendingBatch = null;
        ActiveSheet = null;
    }

    private void EnqueueBatch(PendingTransferBatch batch, ConflictResolution resolution)
    {
        TransferManager.Enqueue(batch.Items, batch.Source, batch.Destination, batch.DestinationDir,
            batch.Move, batch.ExistingDestinationItems, resolution);
        ShowTransferQueue = true;
        ActivityLogStore.Shared.Log(LogLevel.Info, "Transfert",
            L.Fmt("Log.Enqueued", batch.Items.Count, batch.Move ? L.Get("Transfer.Move") : L.Get("Transfer.Copy")));
    }
}

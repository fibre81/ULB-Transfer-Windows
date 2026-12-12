namespace ULBTransfer.ViewModels;

/// <summary>A transfer batch waiting for the user's conflict-resolution choice.</summary>
public partial class PendingTransferBatch : ObservableObject
{
    public required List<FileItem> Items { get; init; }
    public required PaneEndpoint Source { get; init; }
    public required PaneEndpoint Destination { get; init; }
    public required string DestinationDir { get; init; }
    public required bool Move { get; init; }
    public required List<FileItem> ExistingDestinationItems { get; init; }

    public List<FileItem> Conflicts =>
        Items.Where(i => ExistingDestinationItems.Any(d =>
            string.Equals(d.Name, i.Name, StringComparison.OrdinalIgnoreCase))).ToList();

    [ObservableProperty] private ConflictChoice _choice = ConflictChoice.KeepBoth;
}

/// <summary>Host-key challenge awaiting a decision (SFTP TOFU flow).</summary>
public sealed class HostKeyChallengeState
{
    public required HostKeyChallenge Challenge { get; init; }
    public required TaskCompletionSource<bool> Decision { get; init; }
}

/// <summary>One result row of the recursive search sheet (named Row to avoid clashing with the Core SearchResultItem).</summary>
public partial class SearchResultRow : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _path = "";
    [ObservableProperty] private PaneEndpoint _endpoint = PaneEndpoint.Local;
    [ObservableProperty] private long _size;
    [ObservableProperty] private bool _isDirectory;
}

/// <summary>One row of the folder-sync plan (UI projection of a Core SyncPlanAction).</summary>
public partial class SyncRow : ObservableObject
{
    [ObservableProperty] private string _relativePath = "";
    [ObservableProperty] private string _kindText = "";
    [ObservableProperty] private string _sizeText = "";
    [ObservableProperty] private bool _isIncluded = true;
}

/// <summary>One line of the file-diff sheet.</summary>
public partial class DiffRow : ObservableObject
{
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string _lineNumbers = "";
    [ObservableProperty] private string _kind = "context"; // context | added | removed
}

/// <summary>Checksums of one file (local hashes + optional remote server checksum).</summary>
public partial class ChecksumRow : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _path = "";
    [ObservableProperty] private bool _isRemote;
    [ObservableProperty] private string _md5 = "…";
    [ObservableProperty] private string _sha1 = "…";
    [ObservableProperty] private string _sha256 = "…";
    [ObservableProperty] private string _sha512 = "…";
    [ObservableProperty] private long _byteCount;
    [ObservableProperty] private string _remoteChecksum = "";
    [ObservableProperty] private string _matchText = "";
}

/// <summary>Git status summary for the Git panel.</summary>
public partial class GitPanelState : ObservableObject
{
    [ObservableProperty] private bool _isRepo;
    [ObservableProperty] private string _branch = "";
    [ObservableProperty] private int _dirtyCount;
    [ObservableProperty] private string _message = "";
}

/// <summary>One entry of an archive browser listing.</summary>
public partial class ArchiveEntryRow : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private long _size;
    [ObservableProperty] private bool _isDirectory;
}

/// <summary>One row of the multi-rename preview.</summary>
public partial class MultiRenameRow : ObservableObject
{
    [ObservableProperty] private string _originalName = "";
    [ObservableProperty] private string _newName = "";
}

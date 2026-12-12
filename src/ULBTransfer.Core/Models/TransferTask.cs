namespace ULBTransfer.Core.Models;

public enum TransferKind
{
    Upload,
    Download,
    LocalCopy,
    LocalMove,
    RemoteToRemote
}

/// <summary>
/// État d'un transfert. Porté de l'enum Swift à valeur associée (Failed(message))
/// en union discriminée C# : record abstrait + records imbriqués.
/// </summary>
public abstract record TransferStatus
{
    public abstract bool IsTerminal { get; }
    public abstract bool IsActive { get; }

    public sealed record Queued : TransferStatus
    {
        public override bool IsTerminal => false;
        public override bool IsActive => true;
    }

    public sealed record Running : TransferStatus
    {
        public override bool IsTerminal => false;
        public override bool IsActive => true;
    }

    public sealed record Completed : TransferStatus
    {
        public override bool IsTerminal => true;
        public override bool IsActive => false;
    }

    public sealed record Failed(string Message) : TransferStatus
    {
        public override bool IsTerminal => true;
        public override bool IsActive => false;
    }

    public sealed record Cancelled : TransferStatus
    {
        public override bool IsTerminal => true;
        public override bool IsActive => false;
    }
}

/// <summary>Élément de tâche de transfert (miroir de la struct Swift TransferTaskItem).</summary>
public sealed class TransferTaskItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public TransferKind Kind { get; set; }
    public string FileName { get; set; } = "";
    public bool IsDirectory { get; set; }
    public PaneEndpoint SourceEndpoint { get; set; } = PaneEndpoint.Local;
    public PaneEndpoint DestinationEndpoint { get; set; } = PaneEndpoint.Local;
    public string SourcePath { get; set; } = "";
    public string DestinationPath { get; set; } = "";
    public bool DeleteSourceAfterCopy { get; set; }
    public bool ResumeOnStart { get; set; }
    public long TotalBytes { get; set; }
    public long TransferredBytes { get; set; }
    public double SpeedBytesPerSecond { get; set; }
    public TransferStatus Status { get; set; } = new TransferStatus.Queued();
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public double Progress
    {
        get
        {
            if (Status is TransferStatus.Completed) return 1.0;
            if (TotalBytes <= 0) return 0;
            return Math.Min(1.0, Math.Max(0.0, (double)TransferredBytes / TotalBytes));
        }
    }
}

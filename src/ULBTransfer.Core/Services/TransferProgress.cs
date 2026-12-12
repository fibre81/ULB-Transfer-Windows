namespace ULBTransfer.Core.Services;

/// <summary>Progression d'un transfert (octets transférés / total).</summary>
public readonly record struct TransferProgress(long Transferred, long Total);

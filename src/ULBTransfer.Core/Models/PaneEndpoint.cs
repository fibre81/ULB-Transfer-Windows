namespace ULBTransfer.Core.Models;

/// <summary>
/// Extrémité d'un panneau de transfert : local ou distant (miroir de l'enum Swift PaneEndpoint,
/// porté en C# comme union discriminée : record abstrait + records imbriqués).
/// </summary>
public abstract record PaneEndpoint
{
    public abstract bool IsLocal { get; }
    public abstract TransferProtocol Protocol { get; }
    public abstract Guid? ConnectionId { get; }
    public abstract string DisplayName { get; }

    /// Endpoint local (faux système de fichiers de la machine Windows).
    public static PaneEndpoint Local { get; } = new LocalEndpoint();

    public sealed record LocalEndpoint : PaneEndpoint
    {
        public override bool IsLocal => true;
        public override TransferProtocol Protocol => TransferProtocol.Local;
        public override Guid? ConnectionId => null;
        public override string DisplayName => "Local";
    }

    public sealed record RemoteEndpoint(ConnectionProfile Profile) : PaneEndpoint
    {
        public override bool IsLocal => false;
        public override TransferProtocol Protocol => Profile.Protocol;
        public override Guid? ConnectionId => Profile.Id;
        public override string DisplayName => Profile.DisplayTitle;
    }
}

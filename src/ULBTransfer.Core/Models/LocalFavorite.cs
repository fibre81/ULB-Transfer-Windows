namespace ULBTransfer.Core.Models;

/// <summary>Favori local (volume, dossier) — miroir de la struct Swift LocalFavorite.</summary>
public sealed class LocalFavorite
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string IconName { get; set; } = "folder";
}

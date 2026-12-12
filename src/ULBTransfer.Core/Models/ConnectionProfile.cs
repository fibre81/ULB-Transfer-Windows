using System.Text.Json.Serialization;

namespace ULBTransfer.Core.Models;

/// <summary>
/// Profil de connexion à un serveur distant (miroir de la struct Swift ConnectionProfile).
/// Sérialisable en JSON (favorites.json) : les propriétés calculées sont ignorées.
/// </summary>
public sealed class ConnectionProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public TransferProtocol Protocol { get; set; } = TransferProtocol.Sftp;
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Username { get; set; } = "";
    public AuthMethod AuthMethod { get; set; } = AuthMethod.Password;
    public string SshKeyPath { get; set; } = "";
    public string InitialPath { get; set; } = "";
    public bool AllowInsecureTls { get; set; }
    public string ClientCertificatePath { get; set; } = "";
    public bool IsFavorite { get; set; }
    public string Group { get; set; } = "Serveurs";

    /// Name si renseigné, sinon user@host, sinon host.
    [JsonIgnore]
    public string DisplayTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Name)) return Name;
            if (!string.IsNullOrEmpty(Username)) return $"{Username}@{Host}";
            return Host.Length > 0 ? Host : "Nouvelle connexion";
        }
    }

    /// Avertissement de sécurité : protocole non chiffré, ou TLS avec vérification désactivée.
    [JsonIgnore]
    public bool IsSecurityWarningActive =>
        !Protocol.IsEncrypted() || (Protocol.SupportsTlsOptions() && AllowInsecureTls);
}

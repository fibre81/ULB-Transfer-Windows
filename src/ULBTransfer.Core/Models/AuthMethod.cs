using System.Text.Json.Serialization;

namespace ULBTransfer.Core.Models;

/// <summary>Méthode d'authentification (miroir de l'enum Swift AuthMethod).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AuthMethod>))]
public enum AuthMethod
{
    Password,
    SshKey,
    Anonymous
}

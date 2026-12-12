using System.Security.Cryptography;
using System.Text;

namespace ULBTransfer.Core.Services;

/// <summary>
/// Stockage des secrets — équivalent Windows du Keychain macOS (KeychainService.swift).
/// Les secrets sont chiffrés avec DPAPI (System.Security.Cryptography.ProtectedData,
/// scope CurrentUser) puis écrits dans un répertoire %AppData%\ULB Transfer\secrets
/// restreint au seul utilisateur courant (ACL). Une entropie par famille de secret.
/// </summary>
public static class CredentialStore
{
    private const string CredentialsEntropyPrefix = "be.ulb.transfer.credentials";
    private const string CertificatesEntropyPrefix = "be.ulb.transfer.certificates:";

    private static string SecretsDirectory => Path.Combine(PreferencesStore.AppDataDirectory, "secrets");

    // MARK: - Mots de passe de connexion

    public static void SavePassword(Guid connectionId, string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            DeletePassword(connectionId);
            return;
        }
        SaveSecret(Encoding.UTF8.GetBytes(password), CredentialsEntropyPrefix + connectionId, PasswordFile(connectionId));
    }

    /// <summary>Retourne le mot de passe stocké, ou null s'il est absent.</summary>
    public static string? LoadPassword(Guid connectionId) =>
        LoadSecret(CredentialsEntropyPrefix + connectionId, PasswordFile(connectionId));

    public static void DeletePassword(Guid connectionId) => DeleteSecret(PasswordFile(connectionId));

    // MARK: - Passphrases de certificats clients (PKCS#12 pour FTPS/WebDAVS)

    public static void SaveCertificatePassphrase(Guid certificateId, string passphrase)
    {
        if (string.IsNullOrEmpty(passphrase))
        {
            DeleteCertificatePassphrase(certificateId);
            return;
        }
        SaveSecret(Encoding.UTF8.GetBytes(passphrase), CertificatesEntropyPrefix + certificateId, CertificateFile(certificateId));
    }

    /// <summary>Retourne la passphrase stockée, ou null si absente.</summary>
    public static string? LoadCertificatePassphrase(Guid certificateId) =>
        LoadSecret(CertificatesEntropyPrefix + certificateId, CertificateFile(certificateId));

    public static void DeleteCertificatePassphrase(Guid certificateId) => DeleteSecret(CertificateFile(certificateId));

    // MARK: - Helpers

    private static string PasswordFile(Guid id) => Path.Combine(SecretsDirectory, id.ToString("D") + ".pwd");
    private static string CertificateFile(Guid id) => Path.Combine(SecretsDirectory, "cert-" + id.ToString("D") + ".p12pass");

    private static void SaveSecret(byte[] plain, string entropy, string filePath)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return; // DPAPI n'existe que sous Windows
            var dir = Path.GetDirectoryName(filePath)!;
            Directory.CreateDirectory(dir);
            AclHelper.RestrictToCurrentUser(dir, isDirectory: true);

            var entropyBytes = Encoding.UTF8.GetBytes(entropy);
            var protectedBytes = ProtectedData.Protect(plain, entropyBytes, DataProtectionScope.CurrentUser);
            var tempPath = filePath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                File.WriteAllBytes(tempPath, protectedBytes);
                AclHelper.RestrictToCurrentUser(tempPath, isDirectory: false);
                File.Move(tempPath, filePath, overwrite: true);
                AclHelper.RestrictToCurrentUser(filePath, isDirectory: false);
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static string? LoadSecret(string entropy, string filePath)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(filePath)) return null;
        byte[]? plain = null;
        try
        {
            var protectedBytes = File.ReadAllBytes(filePath);
            var entropyBytes = Encoding.UTF8.GetBytes(entropy);
            plain = ProtectedData.Unprotect(protectedBytes, entropyBytes, DataProtectionScope.CurrentUser);
            var text = Encoding.UTF8.GetString(plain);
            return text.Length == 0 ? null : text;
        }
        catch (CryptographicException)
        {
            return null; // absent, corrompu ou déchiffrement impossible (autre utilisateur/machine)
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            if (plain != null) CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static void DeleteSecret(string filePath)
    {
        try
        {
            if (File.Exists(filePath)) File.Delete(filePath);
        }
        catch (IOException)
        {
            // best-effort, comme SecItemDelete qui ignore son statut
        }
        catch (UnauthorizedAccessException)
        {
            // best-effort
        }
    }
}

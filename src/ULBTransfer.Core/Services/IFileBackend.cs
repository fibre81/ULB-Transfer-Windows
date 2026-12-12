using ULBTransfer.Core.Models;

namespace ULBTransfer.Core.Services;

/// <summary>
/// Contrat d'un backend de fichiers (local ou distant) — portage du protocol Swift FileBackend.
/// </summary>
public interface IFileBackend
{
    PaneEndpoint Endpoint { get; }

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync();

    Task<IReadOnlyList<FileItem>> ListDirectoryAsync(string path, CancellationToken ct = default);
    Task CreateDirectoryAsync(string path, CancellationToken ct = default);
    Task DeleteItemAsync(string path, bool isDirectory, CancellationToken ct = default);
    Task RenameItemAsync(string oldPath, string newPath, CancellationToken ct = default);
    Task ChangePermissionsAsync(string path, int posixMode, CancellationToken ct = default);

    Task DownloadFileAsync(
        string remotePath,
        string localPath,
        long expectedSize,
        bool resume,
        DateTime? remoteModificationDate,
        CancellationToken ct,
        IProgress<TransferProgress>? progress = null);

    Task UploadFileAsync(
        string localPath,
        string remotePath,
        bool resume,
        DateTime? sourceModificationDate,
        CancellationToken ct,
        IProgress<TransferProgress>? progress = null);

    /// Checksum distant du fichier tel que rapporté par le serveur ; null si non supporté.
    Task<string?> GetRemoteChecksumAsync(string path, CancellationToken ct = default);

    string DefaultDirectory { get; }
}

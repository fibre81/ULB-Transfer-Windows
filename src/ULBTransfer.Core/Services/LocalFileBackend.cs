using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.VisualBasic.FileIO;
using ULBTransfer.Core.Models;

namespace ULBTransfer.Core.Services;

/// <summary>
/// Backend du système de fichiers local Windows — portage de LocalFileBackend.swift.
/// Download/Upload se ramènent à une copie locale atomique (CopyLocalFile).
/// </summary>
public sealed class LocalFileBackend : IFileBackend
{
    private const int ChunkSize = 256 * 1024;

    public PaneEndpoint Endpoint => PaneEndpoint.Local;

    public string DefaultDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task DisconnectAsync() => Task.CompletedTask;

    public Task<IReadOnlyList<FileItem>> ListDirectoryAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (!Directory.Exists(path)) throw BackendException.NotFound(path);
            var items = new DirectoryInfo(path)
                .GetFileSystemInfos()
                .Select(ToFileItem)
                .ToList();
            return Task.FromResult<IReadOnlyList<FileItem>>(items);
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw MapError(ex, path);
        }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            Directory.CreateDirectory(path); // avec répertoires intermédiaires
            return Task.CompletedTask;
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw MapError(ex, path);
        }
    }

    public Task DeleteItemAsync(string path, bool isDirectory, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var exists = isDirectory ? Directory.Exists(path) : File.Exists(path);
            if (!exists) throw BackendException.NotFound(path);
            try
            {
                // Corbeille Windows (équivalent de trashItem sur macOS)
                if (isDirectory)
                    FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                else
                    FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            }
            catch (IOException)
            {
                // Fallback : suppression définitive si la Corbeille n'est pas disponible sur ce volume
                if (isDirectory) Directory.Delete(path, recursive: true);
                else File.Delete(path);
            }
            return Task.CompletedTask;
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw MapError(ex, path);
        }
    }

    public Task RenameItemAsync(string oldPath, string newPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            File.Move(oldPath, newPath); // fonctionne pour fichiers et répertoires (.NET Core 3.0+)
            return Task.CompletedTask;
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw MapError(ex, oldPath);
        }
    }

    public Task ChangePermissionsAsync(string path, int posixMode, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            // Pas de chmod POSIX sur NTFS : on mappe le bit owner-write (0200) sur l'attribut ReadOnly.
            // C'est un no-op sémantique pour les autres bits, documenté comme tel.
            var attrs = File.GetAttributes(path);
            if ((posixMode & 0x80) == 0) attrs |= FileAttributes.ReadOnly;
            else attrs &= ~FileAttributes.ReadOnly;
            File.SetAttributes(path, attrs);
            return Task.CompletedTask;
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw MapError(ex, path);
        }
    }

    public Task DownloadFileAsync(
        string remotePath,
        string localPath,
        long expectedSize,
        bool resume,
        DateTime? remoteModificationDate,
        CancellationToken ct,
        IProgress<TransferProgress>? progress = null) =>
        CopyLocalFileAsync(remotePath, localPath, remoteModificationDate, ct, progress);

    public Task UploadFileAsync(
        string localPath,
        string remotePath,
        bool resume,
        DateTime? sourceModificationDate,
        CancellationToken ct,
        IProgress<TransferProgress>? progress = null) =>
        CopyLocalFileAsync(localPath, remotePath, sourceModificationDate, ct, progress);

    /// <summary>Les fichiers locaux n'ont pas de checksum "distant" : toujours null.</summary>
    public Task<string?> GetRemoteChecksumAsync(string path, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);

    // MARK: - Listing

    private static FileItem ToFileItem(FileSystemInfo f)
    {
        var attrs = f.Attributes;
        var isSymlink = (attrs & FileAttributes.ReparsePoint) != 0;
        var isDir = (attrs & FileAttributes.Directory) != 0;
        if (isSymlink && !isDir) isDir = Directory.Exists(f.FullName); // lien vers un dossier

        string? target = null;
        if (isSymlink)
        {
            try { target = f.LinkTarget; } catch (IOException) { }
        }

        long size = 0;
        if (f is FileInfo fi)
        {
            try { size = fi.Length; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // NTFS n'a pas de permissions POSIX : on synthétise un mode depuis ReadOnly/Directory
        // pour que l'UI affiche quelque chose de cohérent.
        var readOnly = (attrs & FileAttributes.ReadOnly) != 0;
        var mode = isDir ? (readOnly ? 0x555 : 0x755) : (readOnly ? 0x444 : 0x644);

        string owner = "", group = "";
        if (OperatingSystem.IsWindows())
        {
            try
            {
                // .NET : pas de File.GetAccessControl(string) statique — on passe par les
                // extensions FileSystemAclExtensions sur FileInfo/DirectoryInfo (assembly inbox).
                var security = isDir
                    ? (ObjectSecurity)new DirectoryInfo(f.FullName).GetAccessControl()
                    : new FileInfo(f.FullName).GetAccessControl();
                owner = security.GetOwner(typeof(NTAccount))?.Value ?? "";
                group = security.GetGroup(typeof(NTAccount))?.Value ?? "";
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return new FileItem
        {
            Name = f.Name,
            Path = f.FullName,
            IsDirectory = isDir,
            IsSymlink = isSymlink,
            SymlinkTarget = target,
            Size = size,
            ModificationDate = f.LastWriteTime,
            PermissionsString = FormatPosixPermissions(mode, isDir, isSymlink),
            PosixPermissions = mode,
            Owner = owner,
            Group = group,
            IsHidden = (attrs & FileAttributes.Hidden) != 0 || f.Name.StartsWith('.')
        };
    }

    private static string FormatPosixPermissions(int mode, bool isDirectory, bool isSymlink)
    {
        const string bits = "rwxrwxrwx";
        var chars = new char[10];
        chars[0] = isSymlink ? 'l' : isDirectory ? 'd' : '-';
        for (var i = 0; i < 9; i++)
        {
            chars[i + 1] = (mode & (1 << (8 - i))) != 0 ? bits[i] : '-';
        }
        return new string(chars);
    }

    // MARK: - Copie locale atomique

    /// <summary>
    /// Copie locale atomique : écriture dans un fichier temporaire sibling « .ulb-tmp-&lt;guid&gt; »
    /// puis File.Move(overwrite) — portage de copyLocalFile de LocalFileBackend.swift.
    /// Le paramètre resume est accepté pour le contrat mais ignoré (la copie locale est
    /// toujours atomique et complète, comme sur macOS). Copie l'attribut ReadOnly et,
    /// si preserveDate est non null, la date de modification via File.SetLastWriteTimeUtc.
    /// </summary>
    private static async Task CopyLocalFileAsync(
        string sourcePath,
        string destPath,
        DateTime? preserveDate,
        CancellationToken ct,
        IProgress<TransferProgress>? progress)
    {
        if (!File.Exists(sourcePath)) throw BackendException.NotFound(sourcePath);

        // Garde-fou perte de données : source et destination identiques (même fichier, casse comprise)
        if (File.Exists(destPath) && PathSafety.AreSameFile(sourcePath, destPath)) return;

        var sourceInfo = new FileInfo(sourcePath);
        var totalSize = sourceInfo.Length;
        var sourceAttrs = File.GetAttributes(sourcePath);

        var destDir = Path.GetDirectoryName(Path.GetFullPath(destPath))!;
        Directory.CreateDirectory(destDir);

        var tempPath = Path.Combine(destDir, ".ulb-tmp-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                       ChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
                       ChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[ChunkSize];
                long copied = 0;
                progress?.Report(new TransferProgress(0, totalSize));
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    if (ct.IsCancellationRequested) throw BackendException.Cancelled("Opération annulée.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    copied += read;
                    progress?.Report(new TransferProgress(copied, totalSize));
                }
            }

            if ((sourceAttrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(tempPath, File.GetAttributes(tempPath) | FileAttributes.ReadOnly);
            }

            File.Move(tempPath, destPath, overwrite: true);

            if (preserveDate.HasValue)
            {
                File.SetLastWriteTimeUtc(destPath, preserveDate.Value.ToUniversalTime());
            }
            progress?.Report(new TransferProgress(totalSize, totalSize));
        }
        catch (OperationCanceledException)
        {
            throw BackendException.Cancelled("Opération annulée.");
        }
        catch (Exception ex) when (ex is not BackendException)
        {
            throw MapError(ex, destPath);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch (IOException) { }
        }
    }

    // MARK: - Mapping d'erreurs

    private static BackendException MapError(Exception ex, string path) => ex switch
    {
        OperationCanceledException => BackendException.Cancelled("Opération annulée."),
        FileNotFoundException or DirectoryNotFoundException => BackendException.NotFound(path),
        UnauthorizedAccessException => BackendException.PermissionDenied(path),
        _ => BackendException.OperationFailed(ex.Message)
    };
}

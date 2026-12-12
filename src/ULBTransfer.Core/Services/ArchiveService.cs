using ULBTransfer.Core.Models;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace ULBTransfer.Core.Services;

public sealed record ArchiveEntry(string Path, bool IsDirectory, bool IsSymlink, bool IsUnsafe, string? UnsafeReason);

public enum ArchiveFormat
{
    Zip,
    TarGz,
}

/// <summary>
/// Archive handling. ZIP entries are read with <see cref="ZipArchive"/> (external attributes
/// expose the Unix mode, so symlinks are detected: mode &amp; 0xF000 == 0xA000).
/// tar/tar.gz/tgz use the inbox `tar` (bsdtar) of Windows 10+ invoked with an argument
/// list — never through a shell. Extraction is guarded against ZipSlip (absolute paths,
/// `..`, NUL) and symlink entries, plus a TOCTOU check (size+mtime) between the safety
/// scan and the extraction.
/// </summary>
public static class ArchiveService
{
    /// <summary>Plafond anti-Zip Bomb : nombre maximal d'entrées extraites.</summary>
    public const int MaxExtractEntries = 50_000;
    /// <summary>Plafond anti-Zip Bomb : taille totale décompressée maximale (2 Gio).</summary>
    public const long MaxExtractTotalBytes = 2L * 1024 * 1024 * 1024;

    private static string TarExecutable => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.SystemDirectory, "tar.exe")
        : "tar";
    public static bool IsSupportedArchive(FileItem item)
    {
        if (item.IsDirectory) return false;
        var lower = item.Name.ToLowerInvariant();
        return lower.EndsWith(".zip", StringComparison.Ordinal)
            || lower.EndsWith(".tar", StringComparison.Ordinal)
            || lower.EndsWith(".tar.gz", StringComparison.Ordinal)
            || lower.EndsWith(".tgz", StringComparison.Ordinal);
    }

    public static bool IsSupportedArchivePath(string path)
    {
        var lower = path.ToLowerInvariant();
        return lower.EndsWith(".zip", StringComparison.Ordinal)
            || lower.EndsWith(".tar", StringComparison.Ordinal)
            || lower.EndsWith(".tar.gz", StringComparison.Ordinal)
            || lower.EndsWith(".tgz", StringComparison.Ordinal);
    }

    public static async Task<List<ArchiveEntry>> ListEntriesAsync(string archivePath, CancellationToken ct = default)
    {
        var lower = archivePath.ToLowerInvariant();
        if (lower.EndsWith(".zip", StringComparison.Ordinal))
            return await Task.Run(() => ListZipEntries(archivePath), ct).ConfigureAwait(false);
        return await ListTarEntriesAsync(archivePath, ct).ConfigureAwait(false);
    }

    private static List<ArchiveEntry> ListZipEntries(string archivePath)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var entries = new List<ArchiveEntry>(archive.Entries.Count);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            // Unix mode stored in the high 16 bits of ExternalAttributes.
            int mode = entry.ExternalAttributes >> 16;
            bool isSymlink = (mode & 0xF000) == 0xA000;
            bool isDir = name.EndsWith('/') || (mode & 0xF000) == 0x4000;
            bool unsafePath = IsZipSlipUnsafe(name);
            bool isUnsafe = unsafePath || isSymlink;
            string? reason = isSymlink
                ? "Lien symbolique bloqué (anti-ZipSlip)"
                : unsafePath ? "Chemin dangereux (.. ou absolu)" : null;
            entries.Add(new ArchiveEntry(name, isDir, isSymlink, isUnsafe, reason));
        }
        return entries;
    }

    private static async Task<List<ArchiveEntry>> ListTarEntriesAsync(string archivePath, CancellationToken ct)
    {
        var workDir = Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? Path.GetTempPath();
        var res = await RunTarAsync(new[] { "-tvf", archivePath }, workDir, ct).ConfigureAwait(false);
        if (res.ExitCode != 0)
            throw BackendException.OperationFailed(string.IsNullOrWhiteSpace(res.StdErr)
                ? "Impossible de lire l'archive TAR."
                : res.StdErr.Trim());
        return ParseTarVerboseLines(res.StdOut);
    }

    /// <summary>
    /// Parses `tar -tvf` lines: first field is the mode ("drwxr-xr-x", "lrwxrwxrwx", "-rw-r--r--"),
    /// last field the path (with " -> target" for links). Fail-closed: any unrecognized or special
    /// entry (device, FIFO, malformed line) is flagged unsafe rather than silently skipped. Testable.
    /// </summary>
    public static List<ArchiveEntry> ParseTarVerboseLines(string stdout)
    {
        var entries = new List<ArchiveEntry>();
        foreach (var raw in stdout.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.Length < 10)
            {
                entries.Add(new ArchiveEntry(line, false, false, true, "Entrée TAR non reconnue (bloquée par sécurité)"));
                continue;
            }
            var first = line[0];
            if (first is not ('-' or 'd' or 'l' or 'h'))
            {
                entries.Add(new ArchiveEntry(line, false, false, true, "Type d'entrée TAR spécial bloqué (périphérique/FIFO)"));
                continue;
            }

            var fields = SplitPreservingTail(line, 8);
            if (fields.Count < 9)
            {
                entries.Add(new ArchiveEntry(line, false, false, true, "Ligne TAR mal formée (bloquée par sécurité)"));
                continue;
            }
            var mode = fields[0];
            var entryPath = fields[8];

            bool isSym = mode.StartsWith('l') || mode.StartsWith('h');
            bool isDir = mode.StartsWith('d') || entryPath.EndsWith('/');
            bool unsafePath = IsZipSlipUnsafe(entryPath);
            bool isUnsafe = unsafePath || isSym;
            string? reason = isSym
                ? "Lien symbolique/physique bloqué (anti-ZipSlip)"
                : unsafePath ? "Chemin dangereux (.. ou absolu)" : null;
            entries.Add(new ArchiveEntry(entryPath, isDir, isSym, isUnsafe, reason));
        }
        return entries;
    }

    private static List<string> SplitPreservingTail(string line, int maxFields)
    {
        var result = new List<string>(maxFields + 1);
        int i = 0;
        while (i < line.Length && result.Count < maxFields)
        {
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
            if (i >= line.Length) break;
            int start = i;
            while (i < line.Length && line[i] != ' ' && line[i] != '\t') i++;
            result.Add(line[start..i]);
        }
        if (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
        if (i < line.Length) result.Add(line[i..]);
        return result;
    }

    /// <summary>
    /// A ZipSlip-unsafe entry path is absolute (rooted /, \ or drive letter), contains a
    /// control char, NTFS ADS (:), Windows reserved device name, or a ".." component.
    /// </summary>
    public static bool IsZipSlipUnsafe(string entryPath)
    {
        if (string.IsNullOrEmpty(entryPath)) return true;
        if (entryPath[0] == '/' || entryPath[0] == '\\') return true;
        foreach (var c in entryPath)
        {
            if (c < 0x20 || c == 0x7F || c == ':') return true;
        }
        var normalized = entryPath.Replace('\\', '/');
        foreach (var part in normalized.Split('/'))
        {
            if (part.Length == 0) continue;
            if (part == "..") return true;
            if (part != "." && !SecurityValidator.IsSafeSingleEntryName(part)) return true;
        }
        return false;
    }

    public static async Task CompressAsync(IReadOnlyList<FileItem> localItems, string destinationArchivePath, ArchiveFormat format, CancellationToken ct = default)
    {
        if (localItems.Count == 0) return;
        var parentDir = Path.GetDirectoryName(localItems[0].Path)!;
        if (File.Exists(destinationArchivePath))
            File.Delete(destinationArchivePath);

        if (format == ArchiveFormat.Zip)
        {
            await Task.Run(() =>
            {
                using var archive = ZipFile.Open(destinationArchivePath, ZipArchiveMode.Create);
                foreach (var item in localItems)
                {
                    ct.ThrowIfCancellationRequested();
                    if (item.IsDirectory)
                        AddDirectoryToZip(archive, item.Path, item.Name);
                    else
                        archive.CreateEntryFromFile(item.Path, item.Name, CompressionLevel.Optimal);
                }
            }, ct).ConfigureAwait(false);
        }
        else
        {
            // Prefix names with ./ and pass `--` so names starting with '-' can never be
            // interpreted as tar options.
            var args = new List<string> { "-czf", destinationArchivePath, "-C", parentDir, "--" };
            args.AddRange(localItems.Select(i => "./" + i.Name));
            var res = await RunTarAsync(args.ToArray(), parentDir, ct).ConfigureAwait(false);
            if (res.ExitCode != 0)
                throw BackendException.OperationFailed(res.StdErr.Trim());
        }
    }

    private static void AddDirectoryToZip(ZipArchive archive, string directoryPath, string entryPrefix)
    {
        foreach (var file in Directory.EnumerateFiles(directoryPath))
        {
            var rel = Path.GetRelativePath(directoryPath, file);
            archive.CreateEntryFromFile(file, entryPrefix + "/" + rel.Replace('\\', '/'), CompressionLevel.Optimal);
        }
        foreach (var dir in Directory.EnumerateDirectories(directoryPath))
        {
            var rel = Path.GetRelativePath(directoryPath, dir);
            AddDirectoryToZip(archive, dir, entryPrefix + "/" + rel.Replace('\\', '/'));
        }
    }

    /// <summary>
    /// Extracts an archive only after scanning EVERY entry for ZipSlip (absolute paths,
    /// "..", control chars, NTFS ADS, Windows device names), symlinks/hardlinks, and
    /// decompression bomb limits. ZIP archives are opened ONCE and extracted from the
    /// same handle (no TOCTOU window); TAR archives use a TOCTOU guard (size+mtime).
    /// Mark-of-the-Web is propagated to extracted files when the archive carries MOTW.
    /// </summary>
    public static async Task ExtractSafelyAsync(string archivePath, string destinationDirectory, CancellationToken ct = default)
    {
        var propagateMotw = Quarantine.HasMarkOfTheWeb(archivePath);
        var lower = archivePath.ToLowerInvariant();

        if (lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            await Task.Run(() => ExtractZipSafely(archivePath, destinationDirectory, propagateMotw, ct), ct).ConfigureAwait(false);
            return;
        }

        var before = File.Exists(archivePath)
            ? (Size: new FileInfo(archivePath).Length, Mtime: File.GetLastWriteTimeUtc(archivePath))
            : ((long Size, DateTime Mtime)?)null;

        var entries = await ListEntriesAsync(archivePath, ct).ConfigureAwait(false);
        if (entries.Count > MaxExtractEntries)
            throw BackendException.OperationFailed($"Archive refusée : trop d'entrées ({entries.Count} > {MaxExtractEntries}).");
        var bad = entries.FirstOrDefault(e => e.IsUnsafe);
        if (bad != null)
            throw BackendException.OperationFailed($"Entrée dangereuse refusée : {bad.Path} ({bad.UnsafeReason ?? "non sûr"})");

        if (before.HasValue)
        {
            var info = new FileInfo(archivePath);
            if (info.Length != before.Value.Size || File.GetLastWriteTimeUtc(archivePath) != before.Value.Mtime)
                throw BackendException.OperationFailed("L'archive a été modifiée pendant la lecture — extraction annulée par sécurité.");
        }

        Directory.CreateDirectory(destinationDirectory);
        var res = await RunTarAsync(new[] { "-xf", archivePath, "-C", destinationDirectory }, destinationDirectory, ct).ConfigureAwait(false);
        if (res.ExitCode != 0)
            throw BackendException.OperationFailed(string.IsNullOrWhiteSpace(res.StdErr)
                ? "Extraction TAR échouée."
                : res.StdErr.Trim());

        if (propagateMotw)
        {
            foreach (var entry in entries)
            {
                if (entry.IsDirectory) continue;
                var candidate = Path.GetFullPath(Path.Combine(destinationDirectory, entry.Path.Replace('/', Path.DirectorySeparatorChar)));
                if (PathSafety.IsDescendantPath(candidate, destinationDirectory) && File.Exists(candidate))
                    Quarantine.MarkOfTheWeb(candidate);
            }
        }
    }

    private static void ExtractZipSafely(string archivePath, string destinationDirectory, bool propagateMotw, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > MaxExtractEntries)
            throw BackendException.OperationFailed($"Archive refusée : trop d'entrées ({archive.Entries.Count} > {MaxExtractEntries}).");

        var destFull = Path.GetFullPath(destinationDirectory);
        long declaredTotal = 0;

        // Passe 1 : validation complète avant d'écrire le moindre octet sur disque.
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName;
            int mode = entry.ExternalAttributes >> 16;
            bool isSymlink = (mode & 0xF000) == 0xA000;
            if (isSymlink)
                throw BackendException.OperationFailed($"Entrée dangereuse refusée : {name} (Lien symbolique bloqué)");
            if (IsZipSlipUnsafe(name))
                throw BackendException.OperationFailed($"Entrée dangereuse refusée : {name} (Chemin dangereux)");

            var relPath = name.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
            if (relPath.Length > 0)
            {
                var target = Path.GetFullPath(Path.Combine(destFull, relPath));
                if (!PathSafety.IsDescendantPath(target, destFull))
                    throw BackendException.OperationFailed($"Entrée dangereuse refusée : {name} (hors dossier cible)");
            }

            declaredTotal += Math.Max(0, entry.Length);
            if (declaredTotal > MaxExtractTotalBytes)
                throw BackendException.OperationFailed("Archive refusée : taille décompressée excessive (Zip Bomb suspectée).");
        }

        // Passe 2 : extraction directe depuis le même handle ouvert, avec comptage réel des octets écrits.
        Directory.CreateDirectory(destFull);
        long totalWritten = 0;
        var buffer = new byte[256 * 1024];

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName;
            int mode = entry.ExternalAttributes >> 16;
            bool isDir = name.EndsWith('/') || name.EndsWith('\\') || (mode & 0xF000) == 0x4000;
            var relPath = name.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
            if (relPath.Length == 0) continue;

            var target = Path.GetFullPath(Path.Combine(destFull, relPath));
            if (!PathSafety.IsDescendantPath(target, destFull))
                throw BackendException.OperationFailed($"Entrée dangereuse refusée : {name}");

            if (isDir)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            using (var src = entry.Open())
            using (var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                int read;
                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    totalWritten += read;
                    if (totalWritten > MaxExtractTotalBytes)
                    {
                        dst.Dispose();
                        try { File.Delete(target); } catch { /* best effort */ }
                        throw BackendException.OperationFailed("Extraction interrompue : taille décompressée excessive (Zip Bomb suspectée).");
                    }
                    dst.Write(buffer, 0, read);
                }
            }

            if (propagateMotw)
                Quarantine.MarkOfTheWeb(target);
        }
    }

    private sealed record TarResult(int ExitCode, string StdOut, string StdErr);

    private static async Task<TarResult> RunTarAsync(string[] args, string workingDirectory, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = TarExecutable, // inbox bsdtar (System32\tar.exe on Windows 10+)
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi) ?? throw BackendException.OperationFailed("Impossible de lancer tar.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return new TarResult(process.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }
}

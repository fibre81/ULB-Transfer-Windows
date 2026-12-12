using System.Security.Cryptography;

namespace ULBTransfer.Core.Services;

/// <summary>Empreintes d'un fichier (miroir de la struct Swift FileChecksums).</summary>
public sealed record FileChecksums(string Md5, string Sha1, string Sha256, string Sha512, long ByteCount);

/// <summary>
/// Calcul d'empreintes en streaming par chunks de 256 Ko (MD5, SHA-1, SHA-256, SHA-512
/// simultanés, usage mémoire quasi nul) — portage de ChecksumService.swift.
/// </summary>
public static class ChecksumService
{
    private const int ChunkSize = 256 * 1024;

    public static async Task<FileChecksums> ComputeAsync(string path, CancellationToken ct = default)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            ChunkSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);

        var buffer = new byte[ChunkSize];
        long totalBytes = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            md5.AppendData(buffer, 0, read);
            sha1.AppendData(buffer, 0, read);
            sha256.AppendData(buffer, 0, read);
            sha512.AppendData(buffer, 0, read);
            totalBytes += read;
        }

        return new FileChecksums(
            Md5: ToHexLower(md5.GetHashAndReset()),
            Sha1: ToHexLower(sha1.GetHashAndReset()),
            Sha256: ToHexLower(sha256.GetHashAndReset()),
            Sha512: ToHexLower(sha512.GetHashAndReset()),
            ByteCount: totalBytes);
    }

    /// <summary>
    /// Compare une empreinte attendue (hex, insensible à la casse) aux empreintes calculées ;
    /// retourne le nom de l'algorithme qui correspond ("SHA-256", "SHA-512", "SHA-1", "MD5") ou null.
    /// </summary>
    public static string? MatchesExpected(string expectedRaw, FileChecksums checksums)
    {
        var cleaned = (expectedRaw ?? string.Empty).Trim().ToLowerInvariant();
        if (cleaned.Length == 0) return null;
        if (cleaned == checksums.Sha256) return "SHA-256";
        if (cleaned == checksums.Sha512) return "SHA-512";
        if (cleaned == checksums.Sha1) return "SHA-1";
        if (cleaned == checksums.Md5) return "MD5";
        return null;
    }

    private static string ToHexLower(byte[] hash) => Convert.ToHexString(hash).ToLowerInvariant();
}

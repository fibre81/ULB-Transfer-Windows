using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ULBTransfer.Core.Services;

/// <summary>
/// Sécurité des chemins locaux Windows — portage de SecurityValidator.isDescendantPath /
/// areSameLocalFile (SecurityUtils.swift).
/// </summary>
public static class PathSafety
{
    /// <summary>
    /// Vérifie qu'un chemin candidat (canonisé via Path.GetFullPath) se trouve strictement
    /// à l'intérieur d'un répertoire de base — ou égale à la base. Comparaison OrdinalIgnoreCase
    /// (NTFS insensible à la casse). Si la base est une racine de volume ("C:\", "\\server\share\")
    /// ou "\\", tout chemin de ce volume est descendant.
    /// </summary>
    public static bool IsDescendantPath(string candidate, string baseDir)
    {
        var baseFull = Path.GetFullPath(baseDir);
        var candFull = Path.GetFullPath(candidate);

        var baseRoot = Path.GetPathRoot(baseFull);
        var baseIsRoot = baseRoot is not null
            && string.Equals(NormalizeRoot(baseFull), NormalizeRoot(baseRoot), StringComparison.OrdinalIgnoreCase);

        if (baseIsRoot)
        {
            // baseDir == "\" ou racine de volume : tout chemin sous cette racine passe.
            return candFull.StartsWith(NormalizeRoot(baseFull), StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(candFull, baseFull, StringComparison.OrdinalIgnoreCase)
               || candFull.StartsWith(baseFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeRoot(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

    /// <summary>
    /// Deux chemins désignent-ils le même fichier ? Comparaison sur le FullName canonique
    /// (OrdinalIgnoreCase) et, si les deux fichiers sont ouvrables, sur le couple
    /// (volume serial, index de fichier) renvoyé par GetFileInformationByHandle.
    /// </summary>
    public static bool AreSameFile(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;

        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        if (!string.Equals(fa.FullName, fb.FullName, StringComparison.OrdinalIgnoreCase))
        {
            // Chemins différents : même fichier possible via lien/jonction + casse.
            if (!TryGetFileIdentity(fa, out var idA) || !TryGetFileIdentity(fb, out var idB))
            {
                return false;
            }
            return idA == idB;
        }

        if (!TryGetFileIdentity(fa, out var ia) || !TryGetFileIdentity(fb, out var ib))
        {
            return true; // même FullName canonique
        }
        return ia == ib;
    }

    private static bool TryGetFileIdentity(FileInfo info, out (uint VolumeSerial, ulong FileIndex) identity)
    {
        identity = default;
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            if (!info.Exists) return false;
            using var handle = File.Open(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(handle.SafeFileHandle, out var byHandle)) return false;
            identity = (byHandle.dwVolumeSerialNumber, ((ulong)byHandle.nFileIndexHigh << 32) | byHandle.nFileIndexLow);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (System.Security.SecurityException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint dwVolumeSerialNumber;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint nNumberOfLinks;
        public uint nFileIndexHigh;
        public uint nFileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION lpFileInformation);
}

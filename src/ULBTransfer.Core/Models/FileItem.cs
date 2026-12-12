namespace ULBTransfer.Core.Models;

/// <summary>
/// Élément listé dans un panneau (fichier ou dossier), local ou distant.
/// Miroir de la struct Swift FileItem.
/// </summary>
public sealed class FileItem
{
    public required string Name { get; set; }
    public required string Path { get; set; }
    public bool IsDirectory { get; set; }
    public bool IsSymlink { get; set; }
    public string? SymlinkTarget { get; set; }
    public long Size { get; set; }
    public DateTime? ModificationDate { get; set; }
    public string PermissionsString { get; set; } = "";
    public int? PosixPermissions { get; set; }
    public string Owner { get; set; } = "";
    public string Group { get; set; } = "";
    public bool IsHidden { get; set; }

    public string Id => Path;

    public string FileExtension =>
        IsDirectory ? "" : System.IO.Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();

    private static readonly HashSet<string> TextExtensions = new(StringComparer.Ordinal)
    {
        "txt", "md", "markdown", "json", "xml", "yml", "yaml", "toml", "ini", "conf", "cfg", "env",
        "swift", "py", "js", "jsx", "ts", "tsx", "php", "html", "htm", "css", "scss", "less",
        "c", "h", "cpp", "hpp", "m", "mm", "rs", "go", "java", "kt", "rb", "pl", "sh", "zsh", "bash",
        "sql", "csv", "tsv", "log", "gitignore", "dockerfile", "makefile", "htaccess"
    };

    private static readonly HashSet<string> TextFileNames = new(StringComparer.Ordinal)
    {
        "makefile", "dockerfile", "readme", "license", ".bashrc", ".zshrc", ".gitconfig", ".env", ".htaccess"
    };

    public bool IsTextPreviewable
    {
        get
        {
            if (TextExtensions.Contains(FileExtension)) return true;
            return TextFileNames.Contains(Name.ToLowerInvariant());
        }
    }

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.Ordinal)
    {
        "png", "jpg", "jpeg", "gif", "webp", "heic", "tiff", "bmp", "ico"
    };

    public bool IsImagePreviewable => ImageExtensions.Contains(FileExtension);
}

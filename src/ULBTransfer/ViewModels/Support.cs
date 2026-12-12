using System.Globalization;
using Microsoft.UI.Xaml.Data;
using Microsoft.Windows.ApplicationModel.Resources;

namespace ULBTransfer.ViewModels;

/// <summary>Localized string lookup backed by Strings/&lt;lang&gt;/Resources.resw.</summary>
public static class L
{
    private static readonly ResourceLoader _loader = new();

    public static string Get(string key)
    {
        try
        {
            var value = _loader.GetString(key);
            return string.IsNullOrEmpty(value) ? key : value;
        }
        catch
        {
            return key;
        }
    }

    /// <summary>Localized format string: Get(key) then string.Format with the args.</summary>
    public static string Fmt(string key, params object?[] args) => string.Format(CultureInfo.CurrentUICulture, Get(key), args);
}

/// <summary>UI-side formatting helpers.</summary>
public static class Format
{
    public static string Bytes(long size)
    {
        string[] units = ["o", "Ko", "Mo", "Go", "To", "Po"];
        var value = (double)size;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0
            ? L.Fmt("Format.Bytes", (long)value, units[0])
            : L.Fmt("Format.Bytes", Math.Round(value, 1), units[unit]);
    }

    public static string Speed(double bytesPerSecond) => L.Fmt("Format.Speed", Bytes((long)Math.Max(0, bytesPerSecond)));

    public static string Date(DateTimeOffset? date) =>
        date?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentUICulture) ?? "—";

    public static string DateShort(DateTimeOffset? date) =>
        date?.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentUICulture) ?? "—";
}

/// <summary>Path helpers. Local paths use the Windows separator, remote paths POSIX.</summary>
public static class Paths
{
    public static bool IsRemote(PaneEndpoint endpoint) => endpoint is PaneEndpoint.RemoteEndpoint;

    public static string Combine(PaneEndpoint endpoint, string directory, string name) =>
        IsRemote(endpoint)
            ? directory.TrimEnd('/') + "/" + name
            : Path.Combine(directory, name);

    public static string? Parent(PaneEndpoint endpoint, string path)
    {
        if (IsRemote(endpoint))
        {
            var trimmed = path.TrimEnd('/');
            var index = trimmed.LastIndexOf('/');
            if (index <= 0) return "/";
            return trimmed[..index];
        }
        var parent = Directory.GetParent(path);
        return parent?.FullName ?? path;
    }

    public static string RootOf(PaneEndpoint endpoint) =>
        IsRemote(endpoint) ? "/" : Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? "C:\\";

    public static string NormalizeRemote(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/";
        var p = path.Replace('\\', '/');
        if (!p.StartsWith('/')) p = "/" + p;
        while (p.Contains("//")) p = p.Replace("//", "/");
        return p == "/" ? p : p.TrimEnd('/');
    }

    /// <summary>Breadcrumb segments: (display title, full path).</summary>
    public static IReadOnlyList<(string Title, string Path)> Segments(PaneEndpoint endpoint, string path)
    {
        var result = new List<(string, string)>();
        if (IsRemote(endpoint))
        {
            var normalized = NormalizeRemote(path);
            result.Add(("/", "/"));
            var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var accum = "";
            foreach (var part in parts)
            {
                accum += "/" + part;
                result.Add((part, accum));
            }
        }
        else
        {
            var root = Path.GetPathRoot(path) ?? path;
            result.Add((root, root));
            var current = path;
            var chain = new List<string>();
            while (!string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
            {
                var parent = Directory.GetParent(current);
                if (parent is null || parent.FullName == current) break;
                chain.Add(current);
                current = parent.FullName;
            }
            chain.Reverse();
            foreach (var item in chain)
            {
                var title = Path.GetFileName(item);
                if (string.IsNullOrEmpty(title)) title = item;
                result.Add((title, item));
            }
        }
        return result;
    }
}

public enum PaneSide { Left, Right }

public static class PaneSideExtensions
{
    public static PaneSide Opposite(this PaneSide side) => side == PaneSide.Left ? PaneSide.Right : PaneSide.Left;
}

/// <summary>Which modal sheet is currently open (null = none).</summary>
public enum ActiveSheet
{
    Connect,
    Preferences,
    NewFolder,
    Rename,
    GoToPath,
    ConfirmDelete,
    ConflictResolution,
    HostKeyChallenge,
    MultiRename,
    ArchiveBrowser,
    FolderSync,
    RecursiveSearch,
    Checksums,
    FileDiff,
    GitPanel,
    SmbMount
}

public enum PaneViewMode { List, Grid }

public enum FileSortField { Name, Size, ModificationDate, Extension }

public enum ToastKind { Info, Success, Warning, Error }

/// <summary>User choice in the conflict-resolution sheet, mapped onto the Core
/// ConflictResolution enum when the batch is enqueued.</summary>
public enum ConflictChoice { Overwrite, Skip, OverwriteIfNewer, KeepBoth }

public partial class ToastItem : ObservableObject
{
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private ToastKind _kind = ToastKind.Info;

    public ToastItem(string message, ToastKind kind)
    {
        _message = message;
        _kind = kind;
    }

    // Direct brush so MainWindow.xaml needs no Converter (Window is not a FrameworkElement, microsoft-ui-xaml#5902).
    public Microsoft.UI.Xaml.Media.Brush KindBrush => Kind switch
    {
        ToastKind.Success => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.ForestGreen),
        ToastKind.Warning => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.DarkOrange),
        ToastKind.Error => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.IndianRed),
        _ => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.SteelBlue),
    };

    partial void OnKindChanged(ToastKind value) => OnPropertyChanged(nameof(KindBrush));
}

// ---- XAML converters (kept here so Views stay declarative) ----

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is bool b && b ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        value is Visibility v && v == Visibility.Visible;
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is bool b && b ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        value is Visibility v && v != Visibility.Visible;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class InverseNullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is null ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

/// <summary>Glyph for a file item, mirroring the macOS SF-symbol choices.</summary>
public sealed class FileGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not FileItem item) return "\uE8C3"; // generic document
        return item.IsDirectory ? "\uE8B7" : GlyphFor(item); // E8B7 = folder
    }

    private static string GlyphFor(FileItem item)
    {
        if (item.IsDirectory) return "\uE8B7";
        var ext = (item.FileExtension ?? "").ToLowerInvariant();
        return ext switch
        {
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".svg" or ".webp" or ".ico" => "\uEB9F", // photo
            ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm" => "\uE173", // video
            ".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg" => "\uE189", // music
            ".zip" or ".tar" or ".gz" or ".rar" or ".7z" or ".bz2" or ".xz" => "\uE8E5", // archive? fallback below
            ".pdf" => "\uEA90",
            ".cs" or ".swift" or ".py" or ".js" or ".ts" or ".json" or ".xml" or ".html" or ".css" or ".md" or ".txt" or ".log" or ".sh" or ".yml" or ".yaml" => "\uE943", // code
            ".doc" or ".docx" or ".rtf" => "\uE8A5",
            ".xls" or ".xlsx" or ".csv" => "\uE9F9",
            _ => "\uE8C3",
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class ToastKindBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var color = value is ToastKind kind ? kind switch
        {
            ToastKind.Success => Microsoft.UI.Colors.ForestGreen,
            ToastKind.Warning => Microsoft.UI.Colors.DarkOrange,
            ToastKind.Error => Microsoft.UI.Colors.IndianRed,
            _ => Microsoft.UI.Colors.SteelBlue,
        } : Microsoft.UI.Colors.SteelBlue;
        return new Microsoft.UI.Xaml.Media.SolidColorBrush(color);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class SizeTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is FileItem item ? (item.IsDirectory ? "—" : Format.Bytes(item.Size)) :
        value is long size ? Format.Bytes(size) : "";
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class DateTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is FileItem item ? Format.DateShort(item.ModificationDate) :
        value is DateTimeOffset d ? Format.DateShort(d) : "";
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class FolderBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is bool isDir && isDir
            ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.DodgerBlue)
            : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray);
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class FolderWeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is bool isDir && isDir ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

/// <summary>Generic ToString() converter (e.g. enums bound to TextBlock.Text).</summary>
public sealed class ToStringConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value?.ToString() ?? "";
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class DiffKindBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value as string switch
        {
            "added" => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.ForestGreen),
            "removed" => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.IndianRed),
            _ => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray),
        };
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class FolderGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is bool isDir && isDir ? "\uE8B7" : "\uE8C3";
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class SpeedTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is double speed ? Format.Speed(speed) :
        value is TransferTaskItem task ? Format.Speed(task.SpeedBytesPerSecond) : "";
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class ImagePathConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is string path && !string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try { return new BitmapImage(new Uri(path, UriKind.Absolute)); }
            catch { return null!; }
        }
        return null!;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

/// <summary>Status → glyph for the transfer queue.</summary>
public sealed class TransferStatusGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value is TransferStatus s ? s switch
        {
            TransferStatus.Queued => "\uE81C",
            TransferStatus.Running => "\uE768",
            TransferStatus.Completed => "\uE73E",
            TransferStatus.Failed => "\uE783",
            TransferStatus.Cancelled => "\uE711",
            _ => "\uE946",
        } : "\uE946";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed class TransferStatusTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value is TransferStatus s ? s switch
        {
            TransferStatus.Queued => L.Get("Transfer.Status.Queued"),
            TransferStatus.Running => L.Get("Transfer.Status.Running"),
            TransferStatus.Completed => L.Get("Transfer.Status.Completed"),
            TransferStatus.Failed => L.Get("Transfer.Status.Failed"),
            TransferStatus.Cancelled => L.Get("Transfer.Status.Cancelled"),
            _ => "",
        } : "";
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

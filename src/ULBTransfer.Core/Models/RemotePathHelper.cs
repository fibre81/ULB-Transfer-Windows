namespace ULBTransfer.Core.Models;

/// <summary>
/// Helpers de chemins POSIX distants — portage direct de RemotePathHelper.swift.
/// Toute normalisation produit un chemin absolu commençant par '/'.
/// </summary>
public static class RemotePathHelper
{
    public static string Normalize(string path)
    {
        var trimmed = (path ?? string.Empty).Trim();
        if (trimmed.Length == 0) return "/";

        var components = new List<string>();
        var isAbsolute = trimmed.StartsWith('/');
        foreach (var part in trimmed.Split('/'))
        {
            if (part.Length == 0 || part == ".") continue;
            if (part == "..")
            {
                if (components.Count > 0) components.RemoveAt(components.Count - 1);
            }
            else
            {
                components.Add(part);
            }
        }
        var joined = string.Join("/", components);
        return isAbsolute ? "/" + joined : (joined.Length == 0 ? "/" : "/" + joined);
    }

    public static string Joining(string basePath, string name)
    {
        var cleanBase = Normalize(basePath);
        var cleanName = (name ?? string.Empty).Trim('/');
        if (cleanName.Length == 0) return cleanBase;
        var combined = cleanBase == "/" ? "/" + cleanName : cleanBase + "/" + cleanName;
        return Normalize(combined);
    }

    public static string Parent(string path)
    {
        var norm = Normalize(path);
        if (norm == "/") return "/";
        var parts = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 1) return "/";
        return "/" + string.Join("/", parts.Take(parts.Length - 1));
    }

    public static string LastComponent(string path)
    {
        var norm = Normalize(path);
        if (norm == "/") return "/";
        var parts = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? "/" : parts[^1];
    }
}

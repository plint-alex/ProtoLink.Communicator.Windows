using System.IO;

namespace LocalFolderTreeSpike;

/// <summary>
/// Maps absolute paths under a root to relative path keys used in the SQLite store (LDB1).
/// Root itself is empty relative path ""; parent of a direct child is "".
/// </summary>
public static class RelativePathKey
{
    public static string NormalizeRoot(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        return Path.GetFullPath(rootPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string ToRelative(string rootPath, string fullPath)
    {
        var root = NormalizeRoot(rootPath);
        var full = Path.GetFullPath(fullPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        var prefix = root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Path '{fullPath}' is not under root '{rootPath}'.",
                nameof(fullPath));
        }

        return full[prefix.Length..].Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
    }

    public static string ToAbsolute(string rootPath, string relativePath)
    {
        var root = NormalizeRoot(rootPath);
        if (string.IsNullOrEmpty(relativePath))
        {
            return root;
        }

        return Path.GetFullPath(Path.Combine(root, relativePath));
    }

    public static string ParentRelative(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
        {
            return "";
        }

        var parent = Path.GetDirectoryName(
            relativePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));
        return parent ?? "";
    }
}

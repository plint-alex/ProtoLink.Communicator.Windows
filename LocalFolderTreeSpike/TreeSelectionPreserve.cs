using System.IO;

namespace LocalFolderTreeSpike;

/// <summary>
/// Non-destructive refresh helpers: keep TreeView selection across Roots rebuild.
/// </summary>
public static class TreeSelectionPreserve
{
    public static FolderNode? FindByPath(IEnumerable<FolderNode> roots, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string normalized;
        try
        {
            normalized = NormalizePath(path);
        }
        catch (Exception)
        {
            return null;
        }

        foreach (var root in roots)
        {
            var found = FindRecursive(root, normalized);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    public static void ClearSelection(IEnumerable<FolderNode> roots)
    {
        foreach (var root in roots)
        {
            ClearRecursive(root);
        }
    }

    /// <summary>
    /// Clears prior selection flags and selects the node matching <paramref name="path"/>.
    /// Returns true when a node was selected.
    /// </summary>
    public static bool RestoreSelection(IEnumerable<FolderNode> roots, string? path)
    {
        ClearSelection(roots);
        var node = FindByPath(roots, path);
        if (node is null)
        {
            return false;
        }

        node.IsSelected = true;
        return true;
    }

    /// <summary>
    /// Adds ancestor folder paths of the selected folder so a rebuild can materialize that node.
    /// </summary>
    public static void EnsureAncestorsExpanded(
        HashSet<string> expandPaths,
        string? selectedPath,
        IEnumerable<string> rootPaths)
    {
        ArgumentNullException.ThrowIfNull(expandPaths);
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        string selected;
        try
        {
            selected = NormalizePath(selectedPath);
        }
        catch (Exception)
        {
            return;
        }

        foreach (var rootPath in rootPaths)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
            {
                continue;
            }

            string root;
            try
            {
                root = NormalizePath(rootPath);
            }
            catch (Exception)
            {
                continue;
            }

            if (!IsUnderOrEqual(root, selected))
            {
                continue;
            }

            var cursor = selected;
            while (!string.Equals(cursor, root, StringComparison.OrdinalIgnoreCase))
            {
                var parent = Path.GetDirectoryName(cursor);
                if (parent is null)
                {
                    break;
                }

                string parentNorm;
                try
                {
                    parentNorm = NormalizePath(parent);
                }
                catch (Exception)
                {
                    break;
                }

                if (!IsUnderOrEqual(root, parentNorm))
                {
                    break;
                }

                expandPaths.Add(parentNorm);
                cursor = parentNorm;
            }

            return;
        }
    }

    private static FolderNode? FindRecursive(FolderNode node, string normalizedPath)
    {
        if (PathsEqual(node.FullPath, normalizedPath))
        {
            return node;
        }

        foreach (var child in node.Children)
        {
            if (child.DisplayName == "…")
            {
                continue;
            }

            var found = FindRecursive(child, normalizedPath);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static void ClearRecursive(FolderNode node)
    {
        if (node.IsSelected)
        {
            node.IsSelected = false;
        }

        foreach (var child in node.Children)
        {
            if (child.DisplayName == "…")
            {
                continue;
            }

            ClearRecursive(child);
        }
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(NormalizePath(left), NormalizePath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool IsUnderOrEqual(string ancestor, string path) =>
        string.Equals(ancestor, path, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(ancestor + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string NormalizePath(string path) =>
        Path.GetFullPath(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
}

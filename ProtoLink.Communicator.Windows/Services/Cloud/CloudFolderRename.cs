using System.IO;
using ProtoLink.Communicator.Windows.Navigation;

namespace ProtoLink.Communicator.Windows.Services;

/// <summary>
/// QFR1: Rename on Quick store / Cloud Folders tree — sanitize + can-rename gates.
/// Durable persist is AddValue(NAME) and/or local Directory.Move under maps / Notes roots.
/// </summary>
public static class CloudFolderRename
{
    /// <summary>Invalid filename chars → <c>_</c>; trim; empty when blank.</summary>
    public static string SanitizeFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        var invalidChars = Path.GetInvalidFileNameChars();
        return string.Join("_", name.Split(invalidChars, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    public static bool NamesEqual(string? a, string? b) =>
        string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Writable folder only — not virtual / BrowseHub / My Cloud / known CloudRoot.
    /// Write gate matches delete (SWM read-only → false).
    /// </summary>
    public static bool CanRenameFolder(
        bool isFolder,
        bool isVirtualEntry,
        Guid itemId,
        bool allowsWrite,
        Guid myCloudRootId,
        IReadOnlySet<Guid> knownCloudRootIds)
    {
        if (!isFolder) return false;
        if (isVirtualEntry || CloudVirtualNodes.IsVirtual(itemId)) return false;
        if (QuickStoreLocalRoot.IsBrowseHubId(itemId)) return false;
        if (itemId != Guid.Empty && itemId == myCloudRootId) return false;
        if (knownCloudRootIds.Contains(itemId)) return false;
        return allowsWrite;
    }

    /// <summary>Sibling path after rename; null when parent missing or collision.</summary>
    public static string? TrySiblingPath(string? oldFullPath, string newName)
    {
        if (string.IsNullOrWhiteSpace(oldFullPath) || string.IsNullOrWhiteSpace(newName))
            return null;
        string full;
        try
        {
            full = Path.GetFullPath(oldFullPath.Trim());
        }
        catch
        {
            return null;
        }

        var parent = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(parent))
            return null;

        var dest = Path.Combine(parent, newName.Trim());
        if (string.Equals(full, dest, StringComparison.OrdinalIgnoreCase))
            return null;
        return dest;
    }

    /// <summary>Replace one NotesRootPaths entry after a local root Directory.Move.</summary>
    public static List<string> ReplaceRootPath(
        IReadOnlyList<string> roots,
        string oldFullPath,
        string newFullPath)
    {
        var result = new List<string>(roots.Count);
        foreach (var r in roots)
        {
            if (NotesRootSettings.PathsEqual(r, oldFullPath))
                result.Add(newFullPath);
            else
                result.Add(r);
        }

        return result;
    }
}

using System.Windows.Threading;

namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// LFB1: resolve Folders-tree kids from listing-cache, sync metadata, and mapped disk
/// so expand/nav does not wait on GetEntities when the local store already knows kids.
/// FNU1 unknown stays until at least one store source is present.
/// </summary>
public static class FolderTreeLocalStore
{
    /// <summary>Post-Sync listing/tree reload yields to Input clicks.</summary>
    public static DispatcherPriority ReloadPriority { get; } = DispatcherPriority.Background;

    public readonly record struct StoreKid(Guid Id, string Name, bool IsFolder);

    /// <summary>
    /// True when listing-cache, metadata, or known disk kids can paint folder children
    /// (including known-empty). False = store unknown — caller may GetEntities.
    /// Disk directory alone with zero folder kids is not proof a cloud folder is empty.
    /// </summary>
    public static bool TryResolveFolderKids(
        bool listingCachePresent,
        IReadOnlyList<StoreKid>? listingKids,
        bool metaKnown,
        IReadOnlyList<StoreKid>? metaKids,
        IReadOnlyList<StoreKid>? diskFolderKids,
        out IReadOnlyList<CloudFolderTree.Node> folderKids)
    {
        folderKids = Array.Empty<CloudFolderTree.Node>();
        var diskHasFolders = diskFolderKids is { Count: > 0 };
        if (!listingCachePresent && !metaKnown && !diskHasFolders)
            return false;

        var byId = new Dictionary<Guid, string>();
        AddFolderKids(byId, listingKids);
        AddFolderKids(byId, metaKids);
        AddFolderKids(byId, diskFolderKids);

        folderKids = byId
            .Select(kv => new CloudFolderTree.Node(kv.Key, kv.Value))
            .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Id)
            .ToList();
        return true;
    }

    public static IReadOnlyList<StoreKid> FolderKidsFromListing(
        IEnumerable<(Guid Id, string Name, bool IsFolder)>? rows)
    {
        if (rows == null) return Array.Empty<StoreKid>();
        return rows
            .Where(r => r.IsFolder && r.Id != Guid.Empty)
            .Select(r => new StoreKid(
                r.Id,
                string.IsNullOrWhiteSpace(r.Name) ? r.Id.ToString("N")[..8] : r.Name.Trim(),
                true))
            .ToList();
    }

    private static void AddFolderKids(Dictionary<Guid, string> byId, IReadOnlyList<StoreKid>? kids)
    {
        if (kids == null) return;
        foreach (var kid in kids)
        {
            if (!kid.IsFolder || kid.Id == Guid.Empty) continue;
            if (CloudFolderTree.IsStartupLoadingPlaceholder(kid.Id)) continue;
            if (byId.ContainsKey(kid.Id)) continue;
            byId[kid.Id] = string.IsNullOrWhiteSpace(kid.Name)
                ? kid.Id.ToString("N")[..8]
                : kid.Name.Trim();
        }
    }
}

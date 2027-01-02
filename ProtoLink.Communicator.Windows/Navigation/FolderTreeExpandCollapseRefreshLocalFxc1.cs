using ProtoLink.Communicator.Windows.Services;

namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// FXC1: Folders-tree expand/collapse only show or hide already-known children.
/// Refresh paints the current folder from the local DB only.
/// </summary>
public static class FolderTreeExpandCollapseRefreshLocalFxc1
{
    public static bool ExpandLoadsChildren => false;
    public static bool ExpandRereadsLocalDb => false;
    public static bool ExpandStartsSync => false;
    public static bool RefreshStartsLiveFill => false;
    public static bool RefreshScansDisk => false;
    public static bool RefreshStartsSync => false;
    public static bool ListingPersistKeepsProvisionalLocalOnly => true;
    public static bool NameOpenKeepsExistingNav => true;

    public readonly record struct StoredListingRow(
        Guid Id,
        string Name,
        bool IsFolder,
        string? Presence,
        bool IsLocalProvisional,
        string? RelativePath,
        DateTime UpdateTimeUtc);

    /// <summary>
    /// AT-FXC1-2: Refresh listing is listing-cache ∪ bound meta ∪ stored LocalOnly.
    /// Leaf-name match keeps the listing-cache / bound row; unmatched LocalOnly stays.
    /// </summary>
    public static List<StoredListingRow> UnionStoredListing(
        IEnumerable<StoredListingRow> listingCache,
        IEnumerable<StoredListingRow> boundMeta,
        IEnumerable<StoredListingRow> storedLocalOnly)
    {
        var result = new List<StoredListingRow>();
        var seenIds = new HashSet<Guid>();
        var seenLeaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(StoredListingRow row, bool localOnly)
        {
            if (row.Id == Guid.Empty && !localOnly)
                return;
            if (row.Id != Guid.Empty && !seenIds.Add(row.Id))
                return;
            var leaf = row.Name ?? "";
            if (!string.IsNullOrWhiteSpace(leaf) && !seenLeaves.Add(leaf) && localOnly)
                return;
            if (!string.IsNullOrWhiteSpace(leaf))
                seenLeaves.Add(leaf);
            result.Add(row);
        }

        foreach (var row in listingCache ?? Array.Empty<StoredListingRow>())
            Add(row, row.IsLocalProvisional || CloudInteractiveListing.IsProvisionalLocalId(row.Id));
        foreach (var row in boundMeta ?? Array.Empty<StoredListingRow>())
            Add(row, localOnly: false);
        foreach (var row in storedLocalOnly ?? Array.Empty<StoredListingRow>())
            Add(row, localOnly: true);

        return result
            .OrderByDescending(r => r.IsFolder)
            .ThenByDescending(r => r.UpdateTimeUtc)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool ShouldPersistListingItem(bool isVirtualEntry) =>
        !isVirtualEntry;

    public static Guid StoredLocalOnlyId(string? relativePath, Guid fallbackId)
    {
        if (!string.IsNullOrWhiteSpace(relativePath))
            return CloudInteractiveListing.ProvisionalLocalId(relativePath);
        return fallbackId;
    }
}

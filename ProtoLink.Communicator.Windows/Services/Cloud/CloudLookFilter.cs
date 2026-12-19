using System.Collections.Generic;
using System.Linq;

namespace ProtoLink.Communicator.Windows.Services.Cloud;

/// <summary>
/// LCO2 presence projection onto CML1 <see cref="CloudInteractiveListing.CloudPresenceKind"/>.
/// Local omits CloudOnly (+ Unknown); Cloud omits LocalOnly (+ Unknown); Combined = full union.
/// Projection only — does not rewrite SyncEngine / Soft Ready state.
/// </summary>
public static class CloudLookFilter
{
    /// <summary>
    /// Local-present ⇔ LocalOnly or Both (on disk / QSL1 local).
    /// Cloud-present ⇔ CloudOnly or Both (cloud inventory).
    /// Unknown Incomplete: Combined only until presence known.
    /// </summary>
    public static bool IsVisible(
        CloudInteractiveListing.CloudPresenceKind presence,
        FolderLookMode mode)
    {
        return mode switch
        {
            FolderLookMode.Local => IsLocalPresent(presence),
            FolderLookMode.Cloud => IsCloudPresent(presence),
            _ => true
        };
    }

    public static bool IsLocalPresent(CloudInteractiveListing.CloudPresenceKind presence) =>
        presence is CloudInteractiveListing.CloudPresenceKind.LocalOnly
            or CloudInteractiveListing.CloudPresenceKind.Both;

    public static bool IsCloudPresent(CloudInteractiveListing.CloudPresenceKind presence) =>
        presence is CloudInteractiveListing.CloudPresenceKind.CloudOnly
            or CloudInteractiveListing.CloudPresenceKind.Both;

    /// <summary>
    /// LCO2/FTD2: contents look must agree with the Folders tree. Listing Unknown
    /// (disk/Soft Ready before CML1 stamp) falls back to tree presence so Local/Cloud
    /// looks do not empty a mapped folder the tree still paints.
    /// </summary>
    public static CloudInteractiveListing.CloudPresenceKind ResolveLookPresence(
        CloudInteractiveListing.CloudPresenceKind listingPresence,
        CloudInteractiveListing.CloudPresenceKind? treePresence)
    {
        if (listingPresence != CloudInteractiveListing.CloudPresenceKind.Unknown)
            return listingPresence;
        if (treePresence is { } tree
            && tree != CloudInteractiveListing.CloudPresenceKind.Unknown)
            return tree;
        return listingPresence;
    }

    /// <summary>
    /// FTD2: a Cloud inventory Guid is cloud-present. Listing/tree LocalOnly or
    /// Unknown on that id is a disk-first stamp, not a true local-only twin
    /// (those use CML1 provisional / QSL1 ids). Upgrade so Cloud look keeps mapped kids.
    /// </summary>
    public static CloudInteractiveListing.CloudPresenceKind ResolveMappedLookPresence(
        CloudInteractiveListing.CloudPresenceKind listingPresence,
        CloudInteractiveListing.CloudPresenceKind? treePresence,
        bool cloudInventoryId)
    {
        var resolved = ResolveLookPresence(listingPresence, treePresence);
        if (!cloudInventoryId)
            return resolved;
        if (resolved is CloudInteractiveListing.CloudPresenceKind.LocalOnly
            or CloudInteractiveListing.CloudPresenceKind.Unknown)
        {
            if (treePresence is CloudInteractiveListing.CloudPresenceKind.Both
                    or CloudInteractiveListing.CloudPresenceKind.LocalOnly
                || listingPresence == CloudInteractiveListing.CloudPresenceKind.Both)
                return CloudInteractiveListing.CloudPresenceKind.Both;
            return CloudInteractiveListing.CloudPresenceKind.CloudOnly;
        }

        return resolved;
    }

    public static List<T> ProjectItems<T>(
        IEnumerable<T> items,
        FolderLookMode mode,
        Func<T, CloudInteractiveListing.CloudPresenceKind> presenceOf)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(presenceOf);

        if (mode == FolderLookMode.Combined)
            return items as List<T> ?? items.ToList();

        return items.Where(item => IsVisible(presenceOf(item), mode)).ToList();
    }
}

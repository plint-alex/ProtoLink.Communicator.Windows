using System.IO;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;
using ProtoLink.Communicator.Windows.Services.Sync;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel
{
    /// <summary>LFB1: cached Folders-tree content kind so rebuild/click does not re-probe disk.</summary>
    private readonly Dictionary<Guid, CloudInteractiveListing.FolderContentKind> _folderTreeContentKind = new();

    /// <summary>
    /// LFB1: stamp folder kids from listing-cache + sync metadata + mapped disk.
    /// Returns true when the store knows this parent (including known-empty).
    /// </summary>
    private bool TryApplyFolderTreeChildrenFromLocalStore(Guid parentId)
    {
        if (parentId == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(parentId))
            return false;
        if (QuickStoreLocalRoot.IsBrowseHubId(parentId)
            || QuickStoreLocalRoot.IsLocalBrowseId(parentId)
            || CloudInteractiveListing.IsProvisionalLocalId(parentId))
            return false;

        var listingPresent = _listingDiskCache.HasSavedListing(parentId);
        IReadOnlyList<CloudListingDiskCache.CachedListingItem> listing = listingPresent
            ? _listingDiskCache.TryLoad(parentId)
            : Array.Empty<CloudListingDiskCache.CachedListingItem>();
        var listingKids = FolderTreeLocalStore.FolderKidsFromListing(
            listing
                .Where(c => !_deletedRemoteIds.Contains(c.Id))
                .Select(c => (c.Id, c.Name, c.IsFolder)));

        var metaRows = _listingMetaStore.FindChildrenByParentRemoteId(parentId)
            .Where(c => !_deletedRemoteIds.Contains(c.RemoteId))
            .ToList();
        var metaKnown = _listingMetaStore.IsParentKnown(parentId);
        var metaKids = FolderTreeLocalStore.FolderKidsFromListing(
            metaRows.Select(c =>
            {
                var leaf = CloudInteractiveListing.LeafName(c.RelativePath);
                var name = string.IsNullOrWhiteSpace(leaf)
                    ? c.RemoteId.ToString("N")[..8]
                    : leaf;
                return (c.RemoteId, name, c.IsFolder);
            }));

        var diskHasFolders = false;
        if (TryGetFolderTreeLocalDirectory(parentId, out var localDir)
            && !string.IsNullOrWhiteSpace(localDir))
        {
            try
            {
                diskHasFolders = Directory.Exists(localDir)
                    && Directory.EnumerateDirectories(localDir).Any();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // NFR-SYNC-1: missing/locked path → skip disk, continue other sources.
            }
        }

        IReadOnlyList<CloudFolderTree.Node> storeKids;
        if (!FolderTreeLocalStore.TryResolveFolderKids(
                listingPresent,
                listingKids,
                metaKnown,
                metaKids,
                diskFolderKids: null,
                out storeKids))
        {
            if (!diskHasFolders)
                return false;
            storeKids = Array.Empty<CloudFolderTree.Node>();
        }

        _folderTreeChildren.TryGetValue(parentId, out var priorKids);
        if (priorKids != null)
            _folderTreeFolderCount = Math.Max(0, _folderTreeFolderCount - priorKids.Count);

        IReadOnlyList<CloudFolderTree.Node> folderKids = storeKids;
        var cloudLeafNames = listing
            .Select(c => c.Name)
            .Concat(metaRows.Select(c => CloudInteractiveListing.LeafName(c.RelativePath)))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (IsFolderTreeParentUnderMap(parentId))
            folderKids = ApplyMappedLocalUnionToFolderTreeKids(parentId, folderKids, cloudLeafNames);

        folderKids = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(priorKids, folderKids);
        folderKids = CoalesceCombinedFolderTreeKids(parentId, folderKids);

        // FTD2: known-empty My Cloud listing-cache must not skip SyncMapping Soft Ready roots.
        if (folderKids.Count == 0 && ShouldOmitFolderTreeBrowseParent(parentId))
        {
            var forcedKids = TryForceSoftReadyMappedTreeKids(parentId);
            if (forcedKids is { Count: > 0 })
                folderKids = forcedKids;
        }

        foreach (var n in folderKids)
        {
            if (n.Id == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(n.Id))
                continue;
            _folderTreeNames[n.Id] = n.Name;
            _folderTreeCodes.TryAdd(n.Id, CloudEntityCodes.CloudFolder);
        }

        _folderTreeFolderCount += folderKids.Count(
            n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id));
        _folderTreeChildren[parentId] = folderKids;
        _folderTreeLoaded.Add(parentId);
        _folderTreeLoading.Remove(parentId);
        _folderTreeLoading.Remove(CloudFolderTree.StartupLoadingPlaceholderId);
        return true;
    }

    private CloudInteractiveListing.FolderContentKind CachedFolderTreeContentKind(Guid folderId)
    {
        if (_folderTreeContentKind.TryGetValue(folderId, out var cached))
            return cached;
        var kind = ResolveFolderTreeContentKindUncached(folderId);
        _folderTreeContentKind[folderId] = kind;
        return kind;
    }
}

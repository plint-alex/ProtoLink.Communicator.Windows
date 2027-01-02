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

        // LDS1 AT-LDS1-4: mapped disk enum is background store fill, not the expand click path.
        IReadOnlyList<CloudFolderTree.Node> storeKids;
        if (!FolderTreeLocalStore.TryResolveFolderKids(
                listingPresent,
                listingKids,
                metaKnown,
                metaKids,
                diskFolderKids: null,
                out storeKids))
        {
            return false;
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
        if (IsFolderTreeParentUnderMap(parentId)
            && UiLocalDbSyncLds1.ShouldScanMappedDiskOnClickPath(storeHasFolder: true))
            folderKids = ApplyMappedLocalUnionToFolderTreeKids(parentId, folderKids, cloudLeafNames);

        folderKids = UnionStoredLeftoverLocalOnlyFolderKids(parentId, folderKids);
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

        HydrateFolderTreeChromeFromStore(parentId, listing, metaKnown);
        foreach (var n in folderKids)
        {
            if (CloudInteractiveListing.IsProvisionalLocalId(n.Id))
            {
                _folderTreePresence[n.Id] = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
                _folderTreeUnderMap.Add(n.Id);
            }
            HydrateFolderTreeChromeFromStore(n.Id);
        }

        _folderTreeFolderCount += folderKids.Count(
            n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id));
        _folderTreeChildren[parentId] = folderKids;
        _folderTreeLoaded.Add(parentId);
        _folderTreeLoading.Remove(parentId);
        _folderTreeLoading.Remove(CloudFolderTree.StartupLoadingPlaceholderId);
        return true;
    }

    private IReadOnlyList<CloudFolderTree.Node> UnionStoredLeftoverLocalOnlyFolderKids(
        Guid parentId,
        IReadOnlyList<CloudFolderTree.Node> folderKids)
    {
        var kids = folderKids?.ToList() ?? new List<CloudFolderTree.Node>();
        var seen = new HashSet<string>(kids.Select(k => k.Name ?? ""), StringComparer.OrdinalIgnoreCase);
        foreach (var meta in CollectFxc1StoredMetaChildren(parentId))
        {
            if (meta.RemoteId != Guid.Empty || !meta.IsFolder)
                continue;
            var leaf = CloudInteractiveListing.LeafName(meta.RelativePath);
            if (string.IsNullOrWhiteSpace(leaf) || !seen.Add(leaf))
                continue;
            var id = FolderTreeExpandCollapseRefreshLocalFxc1.StoredLocalOnlyId(meta.RelativePath, Guid.Empty);
            if (id == Guid.Empty)
                continue;
            kids.Add(new CloudFolderTree.Node(id, leaf));
            _folderTreeLocalRelPath[id] = meta.RelativePath;
            _folderTreePresence[id] = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
            _folderTreeUnderMap.Add(id);
        }

        return kids;
    }

    /// <summary>LDS1: paint uses stored content-kind; disk Decide is background fill only.</summary>
    private CloudInteractiveListing.FolderContentKind CachedFolderTreeContentKind(Guid folderId)
    {
        if (_folderTreeContentKind.TryGetValue(folderId, out var cached))
            return cached;

        _folderTreeContentKind[folderId] = CloudInteractiveListing.FolderContentKind.Plain;
        ScheduleFolderTreeContentKindFill(folderId);
        return CloudInteractiveListing.FolderContentKind.Plain;
    }

    private bool FolderTreeStoreHasRow(Guid folderId) =>
        folderId != Guid.Empty
        && (_listingDiskCache.HasSavedListing(folderId)
            || _listingMetaStore.IsParentKnown(folderId)
            || _folderTreePresence.ContainsKey(folderId)
            || _folderTreeLoaded.Contains(folderId));

    private bool TryGetStoredFolderContentKind(
        Guid folderId,
        out CloudInteractiveListing.FolderContentKind kind)
    {
        kind = CloudInteractiveListing.FolderContentKind.Plain;
        if (_listingDiskCache.TryGetFolderChrome(folderId, out var chrome)
            && FolderTreeStoredChrome.TryParseContentKind(chrome.ContentKind, out kind))
            return true;
        return false;
    }

    private void HydrateFolderTreeChromeFromStore(
        Guid folderId,
        IReadOnlyList<CloudListingDiskCache.CachedListingItem>? listing = null,
        bool? metaKnown = null)
    {
        if (folderId == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(folderId))
            return;

        listing ??= _listingDiskCache.HasSavedListing(folderId)
            ? _listingDiskCache.TryLoad(folderId)
            : Array.Empty<CloudListingDiskCache.CachedListingItem>();
        var parentKnown = metaKnown ?? _listingMetaStore.IsParentKnown(folderId);
        var listingPresent = listing.Count > 0 || _listingDiskCache.HasSavedListing(folderId);

        if (_listingDiskCache.TryGetFolderChrome(folderId, out var chrome))
        {
            if (FolderTreeStoredChrome.TryParsePresence(chrome.Presence, out var presence))
                _folderTreePresence[folderId] = presence;
            if (FolderTreeStoredChrome.TryParseContentKind(chrome.ContentKind, out var kind))
                _folderTreeContentKind[folderId] = kind;
            if (chrome.KidsKnown == true || listingPresent || parentKnown)
                _folderTreeLoaded.Add(folderId);
        }
        else if (listingPresent || parentKnown)
        {
            _folderTreeLoaded.Add(folderId);
        }

        foreach (var item in listing)
        {
            if (!item.IsFolder || item.Id == Guid.Empty) continue;
            if (FolderTreeStoredChrome.TryParsePresence(item.Presence, out var kidPresence))
                _folderTreePresence[item.Id] = kidPresence;
            if (FolderTreeStoredChrome.TryParseContentKind(item.ContentKind, out var kidKind))
                _folderTreeContentKind[item.Id] = kidKind;
            if (item.KidsKnown == true)
                _folderTreeLoaded.Add(item.Id);
        }
    }

    private readonly HashSet<Guid> _folderTreeContentKindFillQueued = new();

    private void ScheduleFolderTreeContentKindFill(Guid folderId)
    {
        if (folderId == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(folderId))
            return;
        if (!_folderTreeContentKindFillQueued.Add(folderId))
            return;
        if (!TryGetFolderTreeLocalDirectory(folderId, out var localDir)
            || string.IsNullOrWhiteSpace(localDir))
        {
            _folderTreeContentKindFillQueued.Remove(folderId);
            return;
        }

        _ = Task.Run(() =>
        {
            CloudInteractiveListing.FolderContentKind kind;
            try
            {
                kind = CloudInteractiveListing.FolderContentKindFromQuickStoreMode(
                    QuickStoreNotesPaneVisibility.Decide(localDir));
            }
            catch (IOException)
            {
                kind = CloudInteractiveListing.FolderContentKind.Plain;
            }
            catch (UnauthorizedAccessException)
            {
                kind = CloudInteractiveListing.FolderContentKind.Plain;
            }

            _listingDiskCache.SaveFolderChrome(
                folderId,
                new CloudListingDiskCache.FolderChrome(
                    ContentKind: FolderTreeStoredChrome.FormatContentKind(kind),
                    KidsKnown: true));
            return kind;
        }).ContinueWith(
            t =>
            {
                _ = InvokeOnUiAsync(() =>
                {
                    _folderTreeContentKindFillQueued.Remove(folderId);
                    if (t.Status != TaskStatus.RanToCompletion) return;
                    _folderTreeContentKind[folderId] = t.Result;
                    RebuildFolderTreeRows();
                });
            },
            TaskScheduler.Default);
    }
}

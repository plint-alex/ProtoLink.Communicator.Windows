using System.IO;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;
using ProtoLink.Communicator.Windows.Services.Sync;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel
{
    /// <summary>
    /// FXC1: Refresh paints the current folder listing and tree children from the local DB only.
    /// No Sync, no GetEntities, no disk scan, no live fill.
    /// </summary>
    private Task PaintCurrentFolderFromLocalDbAsync()
    {
        if (ListedFolderId is not Guid folderId)
            return Task.CompletedTask;

        try
        {
            var selectedId = SelectedItem?.Id;
            var listing = BuildFxc1StoredListing(folderId);
            ApplyCheapItemSizes(listing);
            PaintListingThroughLook(listing, selectedId, reset: false);
            PersistListingDiskAsap(folderId, listing);
            PersistLocalListingIfLocalBrowse(folderId, listing);
            StampFxc1TreeChildrenFromStoredListing(folderId, listing);
            RebuildFolderTreeRows();
            _listedFolderId = folderId;
            ClearNetworkBanner();
            if (!ShouldKeepMappedSyncStatus(_statusText))
                StatusText = "Ready";
            NotifyListingChrome();
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or DirectoryNotFoundException
            or FileNotFoundException)
        {
            // NFR-SYNC-1: missing mapped path soft-fails this Refresh item and continues.
            System.Diagnostics.Debug.WriteLine(ex);
        }

        return Task.CompletedTask;
    }

    private List<CloudItemViewModel> BuildFxc1StoredListing(Guid folderId)
    {
        var listingCache = new List<FolderTreeExpandCollapseRefreshLocalFxc1.StoredListingRow>();
        try
        {
            foreach (var item in BuildListingCacheItems(folderId))
            {
                listingCache.Add(new FolderTreeExpandCollapseRefreshLocalFxc1.StoredListingRow(
                    item.Id,
                    item.Name,
                    item.IsFolder,
                    FolderTreeStoredChrome.FormatPresence(item.Presence),
                    item.IsLocalProvisional || CloudInteractiveListing.IsProvisionalLocalId(item.Id),
                    item.LocalRelativePath,
                    item.UpdateTime.Kind == DateTimeKind.Utc
                        ? item.UpdateTime
                        : item.UpdateTime.ToUniversalTime()));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        var bound = new List<FolderTreeExpandCollapseRefreshLocalFxc1.StoredListingRow>();
        var localOnly = new List<FolderTreeExpandCollapseRefreshLocalFxc1.StoredListingRow>();
        foreach (var meta in CollectFxc1StoredMetaChildren(folderId))
        {
            if (meta.RemoteId != Guid.Empty && _deletedRemoteIds.Contains(meta.RemoteId))
                continue;
            var leaf = CloudInteractiveListing.LeafName(meta.RelativePath);
            if (string.IsNullOrWhiteSpace(leaf))
                leaf = meta.RemoteId != Guid.Empty
                    ? meta.RemoteId.ToString("N")[..8]
                    : meta.RelativePath;
            var utc = meta.RemoteUpdateTime?.ToUniversalTime() ?? DateTime.UtcNow;
            if (meta.RemoteId == Guid.Empty)
            {
                var id = FolderTreeExpandCollapseRefreshLocalFxc1.StoredLocalOnlyId(
                    meta.RelativePath,
                    Guid.Empty);
                if (id == Guid.Empty)
                    continue;
                localOnly.Add(new FolderTreeExpandCollapseRefreshLocalFxc1.StoredListingRow(
                    id,
                    leaf,
                    meta.IsFolder,
                    "LocalOnly",
                    true,
                    meta.RelativePath,
                    utc));
            }
            else
            {
                bound.Add(new FolderTreeExpandCollapseRefreshLocalFxc1.StoredListingRow(
                    meta.RemoteId,
                    leaf,
                    meta.IsFolder,
                    null,
                    false,
                    meta.RelativePath,
                    utc));
            }
        }

        var union = FolderTreeExpandCollapseRefreshLocalFxc1.UnionStoredListing(
            listingCache,
            bound,
            localOnly);

        var items = new List<CloudItemViewModel>(union.Count);
        foreach (var row in union)
        {
            try
            {
                var item = new CloudItemViewModel
                {
                    Id = row.Id,
                    Name = row.Name,
                    IsFolder = row.IsFolder,
                    UpdateTime = row.UpdateTimeUtc,
                    IsLocalProvisional = row.IsLocalProvisional,
                    LocalRelativePath = row.RelativePath
                };
                if (FolderTreeStoredChrome.TryParsePresence(row.Presence, out var presence))
                    item.Presence = presence;
                else if (row.IsLocalProvisional)
                    item.Presence = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
                if (row.IsLocalProvisional)
                    item.UnderSyncMap = true;
                else
                    ApplyItemSyncPhase(item);
                items.Add(item);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        AppendUnmappedLocalRootRows(folderId, items);
        return items;
    }

    private List<SyncItemMeta> CollectFxc1StoredMetaChildren(Guid folderId)
    {
        var rows = new List<SyncItemMeta>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRange(IEnumerable<SyncItemMeta> incoming)
        {
            foreach (var row in incoming)
            {
                var key = row.MappingId + "|" + SyncPathUtil.Normalize(row.RelativePath);
                if (seen.Add(key))
                    rows.Add(row);
            }
        }

        if (folderId != Guid.Empty && !CloudInteractiveListing.IsProvisionalLocalId(folderId))
            AddRange(_listingMetaStore.FindStoredChildrenByParentRemoteId(folderId));

        var parentRel = "";
        if (_folderTreeLocalRelPath.TryGetValue(folderId, out var stampedRel)
            && !string.IsNullOrWhiteSpace(stampedRel))
            parentRel = stampedRel;
        else if (_listingMetaStore.FindByRemoteId(folderId) is { } self)
            parentRel = self.RelativePath;
        else
            parentRel = BuildFolderTreeMapRelPrefix(folderId);

        foreach (var mapping in SyncMappings)
        {
            if (!MappingOwnsSyn1Folder(mapping, folderId))
                continue;
            var mappingIdN = mapping.CloudFolderId.ToString("N");
            var mappingIdD = mapping.CloudFolderId.ToString("D");
            var rel = parentRel;
            if (mapping.CloudFolderId == folderId)
                rel = "";
            AddRange(_listingMetaStore.FindStoredChildrenByParentRelativePath(mappingIdN, rel));
            AddRange(_listingMetaStore.FindStoredChildrenByParentRelativePath(mappingIdD, rel));
        }

        return rows;
    }

    /// <summary>SYN1: mapped folder tree / navigate reads the local DB, not FS or remote.</summary>
    private bool IsSyn1MappedFolderNav(Guid folderId) =>
        folderId != Guid.Empty
        && !CloudVirtualNodes.IsVirtual(folderId)
        && (IsFolderSynced(folderId)
            || IsFolderTreeParentUnderMap(folderId)
            || CloudInteractiveListing.IsProvisionalLocalId(folderId));

    private bool MappingOwnsSyn1Folder(CloudSyncMapping mapping, Guid folderId)
    {
        if (mapping.CloudFolderId == folderId)
            return true;
        if (_listingMetaStore.FindByRemoteId(folderId) is { } self)
        {
            return string.Equals(self.MappingId, mapping.CloudFolderId.ToString("N"), StringComparison.OrdinalIgnoreCase)
                   || string.Equals(self.MappingId, mapping.CloudFolderId.ToString("D"), StringComparison.OrdinalIgnoreCase);
        }

        if (_folderTreeLocalRelPath.TryGetValue(folderId, out var rel)
            && !string.IsNullOrWhiteSpace(rel)
            && CloudMappingMirrorPaths.TryFindMappingCoveringLocalPath(
                Path.Combine(mapping.LocalPath, rel.Replace('/', Path.DirectorySeparatorChar)),
                SyncMappings,
                out var covering)
            && covering != null)
            return covering.CloudFolderId == mapping.CloudFolderId;

        return false;
    }

    private void PersistLocalListingIfLocalBrowse(Guid folderId, IReadOnlyList<CloudItemViewModel> listing)
    {
        if (QuickStoreLocalRoot.IsLocalBrowseId(folderId)
            || CloudInteractiveListing.IsProvisionalLocalId(folderId))
            PersistLocalListingAsap(folderId, listing);
    }

    private void StampFxc1TreeChildrenFromStoredListing(
        Guid folderId,
        IReadOnlyList<CloudItemViewModel> listing)
    {
        var kids = listing
            .Where(i => i.IsFolder && !i.IsVirtualEntry)
            .Select(i => new CloudFolderTree.Node(i.Id, i.Name))
            .ToList();

        _folderTreeChildren.TryGetValue(folderId, out var prior);
        if (prior != null)
            _folderTreeFolderCount = Math.Max(0, _folderTreeFolderCount - prior.Count);

        foreach (var item in listing.Where(i => i.IsFolder && !i.IsVirtualEntry))
        {
            _folderTreeNames[item.Id] = item.Name;
            _folderTreeCodes.TryAdd(item.Id, CloudEntityCodes.CloudFolder);
            if (item.IsLocalProvisional
                || item.Presence == CloudInteractiveListing.CloudPresenceKind.LocalOnly)
            {
                _folderTreePresence[item.Id] = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
                _folderTreeUnderMap.Add(item.Id);
            }
            else if (item.Presence != CloudInteractiveListing.CloudPresenceKind.Unknown)
                _folderTreePresence[item.Id] = item.Presence;
            if (!string.IsNullOrWhiteSpace(item.LocalRelativePath))
                _folderTreeLocalRelPath[item.Id] = item.LocalRelativePath!;
        }

        _folderTreeFolderCount += kids.Count;
        _folderTreeChildren[folderId] = kids;
        _folderTreeLoaded.Add(folderId);
        _folderTreeLoading.Remove(folderId);
    }

    /// <summary>
    /// NDR1 leftover: store-first last-open / Soft Ready union stored LocalOnly without disk scan.
    /// </summary>
    private List<CloudItemViewModel> UnionStoredLeftoverLocalOnly(
        Guid folderId,
        List<CloudItemViewModel> fresh)
    {
        fresh ??= new List<CloudItemViewModel>();
        var seen = new HashSet<string>(
            fresh.Select(i => i.Name ?? ""),
            StringComparer.OrdinalIgnoreCase);
        foreach (var meta in CollectFxc1StoredMetaChildren(folderId))
        {
            if (meta.RemoteId != Guid.Empty)
                continue;
            var leaf = CloudInteractiveListing.LeafName(meta.RelativePath);
            if (string.IsNullOrWhiteSpace(leaf) || !seen.Add(leaf))
                continue;
            var id = FolderTreeExpandCollapseRefreshLocalFxc1.StoredLocalOnlyId(
                meta.RelativePath,
                Guid.Empty);
            if (id == Guid.Empty)
                continue;
            fresh.Add(new CloudItemViewModel
            {
                Id = id,
                Name = leaf,
                IsFolder = meta.IsFolder,
                UpdateTime = meta.RemoteUpdateTime?.ToUniversalTime() ?? DateTime.UtcNow,
                IsLocalProvisional = true,
                LocalRelativePath = meta.RelativePath,
                Presence = CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                UnderSyncMap = true
            });
        }

        return fresh
            .OrderByDescending(x => x.IsFolder)
            .ThenByDescending(x => x.UpdateTime)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

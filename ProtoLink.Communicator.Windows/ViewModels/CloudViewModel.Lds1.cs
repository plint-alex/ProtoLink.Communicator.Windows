using System.Windows;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel
{
    /// <summary>
    /// LDS1: when the local store already has the folder (or this is local-only browse),
    /// settle listing from that store and fill live/disk in background. Returns true when
    /// the click/nav path must not await GetEntities or a disk walk.
    /// </summary>
    private bool TryCompleteStoreFirstNav(
        Guid folderId,
        Guid? selectedId,
        bool folderChanged,
        int loadGen)
    {
        var localBrowse = QuickStoreLocalRoot.IsLocalBrowseId(folderId)
            || IsLocalOnlyBrowseFolder(folderId);
        var listingPresent = _listingDiskCache.HasSavedListing(folderId);
        var metaKnown = _listingMetaStore.IsParentKnown(folderId);

        if (!localBrowse
            && UiLocalDbSyncLds1.ShouldAwaitLiveGetEntitiesOnNav(listingPresent, metaKnown))
            return false;

        if (listingPresent)
            TryPaintListingFromDisk(folderId, selectedId, reset: folderChanged);
        else if (metaKnown)
            TryApplySyncMetaSoftReady(folderId, selectedId, reset: folderChanged);
        else if (localBrowse)
            PaintListingThroughLook(new List<CloudItemViewModel>(), selectedId, reset: folderChanged);

        _listedFolderId = folderId;
        ClearNetworkBanner();
        if (!ShouldKeepMappedSyncStatus(_statusText))
            StatusText = "Ready";
        SeedFolderTreeFromSoftReadyItems(folderId, Items.ToList());
        _ = ContinueAfterListingReadyAsync(folderId, selectedId, loadGen);

        if (localBrowse)
            ScheduleLocalFolderScanBackground(folderId, selectedId, loadGen);
        else
            _ = FillListingFromLiveInBackgroundAsync(folderId, selectedId, loadGen);

        return loadGen == _listingLoadGeneration && ListedFolderId == folderId;
    }

    /// <summary>LDS1: UI observes Sync store writes and paints without awaiting GetEntities.</summary>
    private Task PaintListedFolderFromStoreAsync()
    {
        if (ListedFolderId is not { } folderId || CloudVirtualNodes.IsVirtual(folderId))
            return Task.CompletedTask;

        var selectedId = SelectedItem?.Id;
        if (_listingDiskCache.HasSavedListing(folderId))
            TryPaintListingFromDisk(folderId, selectedId, reset: false);
        else if (_listingMetaStore.IsParentKnown(folderId))
            TryApplySyncMetaSoftReady(folderId, selectedId, reset: false);

        TryPaintFolderTreeAsap();
        return Task.CompletedTask;
    }

    private async Task FillListingFromLiveInBackgroundAsync(
        Guid folderId,
        Guid? selectedId,
        int loadGen)
    {
        try
        {
            var list = await _api.GetEntitiesAsync(
                    new[] { folderId },
                    includeValues: false,
                    maxPages: CloudApiService.InteractiveListingMaxPages,
                    pageSize: CloudApiService.InteractiveListingPageSize)
                .ConfigureAwait(false);
            if (loadGen != _listingLoadGeneration || ListedFolderId != folderId)
                return;

            var syncedIds = new HashSet<Guid>(SyncMappings.Select(m => m.CloudFolderId));
            var fresh = (list ?? new List<GetEntitiesResult>())
                .Where(e => !_deletedRemoteIds.Contains(e.Id))
                .Select(e => ToListItem(e, syncedIds, ResolveListingMetaName))
                .OrderByDescending(x => x.IsFolder)
                .ThenByDescending(x => x.UpdateTime)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            await InvokeOnUiAsync(() =>
            {
                if (loadGen != _listingLoadGeneration || ListedFolderId != folderId)
                    return;
                PersistListingDiskAsap(folderId, fresh);
                TryPaintListingFromDisk(folderId, selectedId, reset: false);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private void ScheduleLocalFolderScanBackground(Guid folderId, Guid? selectedId, int loadGen)
    {
        if (!TryResolveLocalOnlyDirectory(folderId, out var localDir, out _, out _))
            return;

        _ = Task.Run(() =>
        {
            // NFR-SYNC-1: missing/locked path returns empty and continues.
            _ = CloudInteractiveListing.TryListLocalChildren(localDir);
        }).ContinueWith(
            _ =>
            {
                _ = InvokeOnUiAsync(() =>
                {
                    if (loadGen != _listingLoadGeneration || ListedFolderId != folderId)
                        return;
                    var fresh = BuildLocalOnlyListing(folderId);
                    PersistLocalListingAsap(folderId, fresh);
                    ApplyCheapItemSizes(fresh);
                    PaintListingThroughLook(fresh, selectedId, reset: false);
                });
            },
            TaskScheduler.Default);
    }

    private void ScheduleLocalFolderTreeScanBackground(Guid parentId)
    {
        _ = Task.Run(() =>
        {
            if (QuickStoreLocalRoot.IsLocalBrowseId(parentId)
                || IsLocalOnlyBrowseFolder(parentId))
            {
                if (TryResolveLocalOnlyDirectory(parentId, out var localDir, out _, out _))
                    _ = CloudInteractiveListing.TryListLocalChildren(localDir);
                return;
            }

            if (TryGetFolderTreeLocalDirectory(parentId, out var mappedDir)
                && !string.IsNullOrWhiteSpace(mappedDir))
                _ = CloudInteractiveListing.TryListLocalChildren(mappedDir);
        }).ContinueWith(
            _ =>
            {
                _ = InvokeOnUiAsync(() =>
                {
                    IReadOnlyList<CloudFolderTree.Node> kids;
                    if (CloudInteractiveListing.IsProvisionalLocalId(parentId))
                        kids = BuildMappedLocalOnlyFolderTreeKids(parentId);
                    else
                        kids = BuildQuickStoreLocalOnlyFolderTreeKids(parentId);

                    _folderTreeChildren.TryGetValue(parentId, out var prior);
                    kids = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(prior, kids);
                    _folderTreeChildren[parentId] = kids;
                    _folderTreeLoaded.Add(parentId);
                    RebuildFolderTreeRows();
                });
            },
            TaskScheduler.Default);
    }

    private IReadOnlyList<CloudFolderTree.Node> TryFolderTreeKidsFromListingCache(Guid parentId)
    {
        if (!_listingDiskCache.HasSavedListing(parentId))
            return Array.Empty<CloudFolderTree.Node>();
        var listing = _listingDiskCache.TryLoad(parentId);
        return FolderTreeLocalStore.FolderKidsFromListing(
                listing
                    .Where(c => !_deletedRemoteIds.Contains(c.Id))
                    .Select(c => (c.Id, c.Name, c.IsFolder)))
            .Select(k => new CloudFolderTree.Node(k.Id, k.Name))
            .ToList();
    }

    private void PersistLocalListingAsap(Guid folderId, IReadOnlyList<CloudItemViewModel> fresh)
    {
        _listingDiskCache.SaveAsap(
            folderId,
            fresh.Select(i => new CloudListingDiskCache.CachedListingItem(
                i.Id,
                i.Name,
                i.IsFolder,
                i.MimeType,
                i.UpdateTime.Kind == DateTimeKind.Utc ? i.UpdateTime : i.UpdateTime.ToUniversalTime())));
    }

    private static Task InvokeOnUiAsync(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(action, FolderTreeLocalStore.ReloadPriority).Task;
    }
}

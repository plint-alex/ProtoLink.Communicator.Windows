using System.IO;
using System.Linq;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel
{
    private void NewSubfolder(CloudItemViewModel parentFolder)
    {
        if (!parentFolder.IsFolder) return;
        if (TrySoftBlockMutatingOp()) return;
        if (!Dialogs.InputDialog.TryShow("Folder name:", "New subfolder", out var name) || string.IsNullOrWhiteSpace(name)) return;
        var nameTrim = name.Trim();
        var currentId = ListedFolderId!.Value;
        var parentName = parentFolder.Name;
        var breadcrumbSnapshot = BreadcrumbPath.ToList();
        var mappingsSnapshot = SyncMappings.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                if (CloudMappingMirrorPaths.TryGetSyncedMirrorForChildFolder(
                        currentId, parentName, breadcrumbSnapshot, mappingsSnapshot, out var root, out var parentLocal))
                {
                    Directory.CreateDirectory(Path.Combine(parentLocal, nameTrim));
                    await _mappedSync.RunFolderSynchronizeAsync(root.CloudFolderId, root.LocalPath);
                }
                else
                {
                    await _api.AddEntityAsync(CloudEntityCodes.CloudFolder, new[] { parentFolder.Id }, nameTrim);
                }

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => LoadCurrentAsync(quiet: true));
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => ReportCaughtException(ex));
            }
        });
    }

    private void UploadHere(CloudItemViewModel targetFolder)
    {
        if (!targetFolder.IsFolder) return;
        if (TrySoftBlockMutatingOp()) return;
        var dlg = new Microsoft.Win32.OpenFileDialog();
        if (dlg.ShowDialog() != true) return;
        var path = dlg.FileName;
        var currentId = ListedFolderId!.Value;
        var targetName = targetFolder.Name;
        var breadcrumbSnapshot = BreadcrumbPath.ToList();
        var mappingsSnapshot = SyncMappings.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                var fileName = Path.GetFileName(path);
                if (CloudMappingMirrorPaths.TryGetSyncedMirrorForChildFolder(
                        currentId, targetName, breadcrumbSnapshot, mappingsSnapshot, out var root, out var targetLocal))
                {
                    Directory.CreateDirectory(targetLocal);
                    File.Copy(path, Path.Combine(targetLocal, fileName), overwrite: true);
                    await _mappedSync.RunFolderSynchronizeAsync(root.CloudFolderId, root.LocalPath);
                }
                else
                {
                    await UploadNewCloudFileAsync(targetFolder.Id, path);
                }

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => LoadCurrentAsync(quiet: true));
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => ReportCaughtException(ex));
            }
        });
    }

    private void NewFolder()
    {
        if (ListedFolderId is not { } currentId) return;
        if (TrySoftBlockMutatingOp()) return;
        if (!Dialogs.InputDialog.TryShow("Folder name:", "New folder", out var name) || string.IsNullOrWhiteSpace(name)) return;
        var nameTrim = name.Trim();
        var breadcrumbSnapshot = BreadcrumbPath.ToList();
        var mappingsSnapshot = SyncMappings.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                if (CloudMappingMirrorPaths.TryGetSyncedMirror(currentId, breadcrumbSnapshot, mappingsSnapshot, out var root, out var localDir))
                {
                    Directory.CreateDirectory(Path.Combine(localDir, nameTrim));
                    await _mappedSync.RunFolderSynchronizeAsync(root.CloudFolderId, root.LocalPath);
                }
                else
                {
                    await _api.AddEntityAsync(CloudEntityCodes.CloudFolder, new[] { currentId }, nameTrim);
                }

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => LoadCurrentAsync(quiet: true));
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => ReportCaughtException(ex));
            }
        });
    }

    private void Upload()
    {
        if (ListedFolderId is not { } currentId) return;
        if (TrySoftBlockMutatingOp()) return;
        var dlg = new Microsoft.Win32.OpenFileDialog();
        if (dlg.ShowDialog() != true) return;
        var path = dlg.FileName;
        var breadcrumbSnapshot = BreadcrumbPath.ToList();
        var mappingsSnapshot = SyncMappings.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                var fileName = Path.GetFileName(path);
                if (CloudMappingMirrorPaths.TryGetSyncedMirror(currentId, breadcrumbSnapshot, mappingsSnapshot, out var root, out var localDir))
                {
                    Directory.CreateDirectory(localDir);
                    File.Copy(path, Path.Combine(localDir, fileName), overwrite: true);
                    await _mappedSync.RunFolderSynchronizeAsync(root.CloudFolderId, root.LocalPath);
                }
                else
                {
                    await UploadNewCloudFileAsync(currentId, path);
                }

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => LoadCurrentAsync(quiet: true));
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => ReportCaughtException(ex));
            }
        });
    }

    private async Task UploadNewCloudFileAsync(Guid parentFolderId, string localFilePath)
    {
        var fileName = Path.GetFileName(localFilePath);
        var entityId = await _api.AddEntityAsync(CloudEntityCodes.CloudFile, new[] { parentFolderId }, fileName);
        await using var stream = File.OpenRead(localFilePath);
        var mime = MimeTypes.GetMimeType(fileName);
        await _api.AddFileAsync(entityId, fileName, stream, mime);
    }

    private async Task DeleteAsync(CloudItemViewModel item) =>
        await DeleteCloudTreeAsync(item, forAllShared: false);

    /// <summary>E12 For all users — revoke grants + cascade delete (Api DeleteSharedForAll).</summary>
    public async Task DeleteSharedForAllAsync(CloudItemViewModel item) =>
        await DeleteCloudTreeAsync(item, forAllShared: true);

    /// <summary>E12 For me only — Leave (SWM) or DetachFromMyCloud (owner outbound).</summary>
    public async Task DeleteSharedForMeOnlyAsync(CloudItemViewModel item)
    {
        try
        {
            if (item.IsVirtualEntry || CloudVirtualNodes.IsVirtual(item.Id)) return;
            var lang = _settingsService.LoadSettings().UiLanguage;
            var crumbIds = BreadcrumbPath.Select(b => b.Id).ToList();
            // Crumb/virtual SWM only — do not treat "row in SWM list" as Leave scope (AT-SFD-4).
            var inSwmScope = CloudSharedScope.IsInSharedWithMeScope(crumbIds);
            var outbound = _outboundShareRootIds.Contains(item.Id);
            // AT-SFD-4: creator LeaveSharedWithMe is Left=false / MainParent no-op. Only Leave
            // when clearly inbound SWM; known outbound or My Cloud listing → DetachFromMyCloud.
            if (!CloudSharedDelete.PreferDetachForMeOnly(
                    IsSwmShareRootItem(item),
                    inSwmScope,
                    outbound))
            {
                await LeaveSharedAsync(item.Id);
                return;
            }

            StatusText = "Removing…";
            // PreferDetach tip 1.0.138 still left MainParent on CloudRoot — verify + one retry.
            if (!await TryDetachFromMyCloudVerifiedAsync(item.Id))
            {
                StatusText = CloudSharedDeleteStrings.DetachFailed(lang, item.Name);
                return;
            }

            _outboundShareRootIds.Remove(item.Id);
            _shareRootCaptions.Remove(item.Id);
            _shareRootCanWrite.Remove(item.Id);
            // Soft Ready / disk listing must not keep painting the detached id under My Cloud.
            _listingMetaStore.RemoveByRemoteIds(new[] { item.Id });
            _listingDiskCache.RemoveRemoteIds(new[] { item.Id });
            _deletedRemoteIds.Add(item.Id);
            PurgeDeletedFromFolderTree(new[] { item.Id });
            Items.Remove(item);
            _locations.Remove(item.Id);

            var statusOk = CloudSharedDeleteStrings.DetachedStatus(lang, item.Name);
            // When Delete ran from inside the folder (More on open entity), parent crumb is My Cloud.
            var viewingDetached =
                CurrentEntity?.Id == item.Id
                || ListedFolderId == item.Id
                || crumbIds.Contains(item.Id);
            if (viewingDetached)
            {
                var parent = crumbIds.LastOrDefault(id => id != item.Id && !CloudVirtualNodes.IsVirtual(id));
                if (parent == Guid.Empty && _myCloudRootId != Guid.Empty)
                    parent = _myCloudRootId;
                if (parent != Guid.Empty
                    && _locations.TryGetValue(parent, out var parentLoc))
                {
                    StatusText = statusOk;
                    await OpenAsync(parentLoc.Entity, parentLoc.Breadcrumb.ToList(), pushHistory: false);
                    return;
                }

                if (_myCloudRootId != Guid.Empty)
                {
                    StatusText = statusOk;
                    await EnsureRootAsync();
                    return;
                }
            }

            StatusText = statusOk;
            await LoadCurrentAsync();
        }
        catch (Exception ex)
        {
            ReportCaughtException(ex);
        }
    }

    /// <summary>
    /// AT-SFD-4: Detach must self-root MainParentId. Api can claim detached=true while
    /// GetEntities still shows CloudRoot — verify via ids listing and retry once.
    /// Fail-closed: require readable MainParentId == entityId (do not trust MainParentCleared alone).
    /// </summary>
    private async Task<bool> TryDetachFromMyCloudVerifiedAsync(Guid entityId)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var result = await _api.DetachFromMyCloudAsync(entityId);
            if (!result.Detached)
                continue;

            var rows = await _api.GetEntitiesByIdsAsync(new[] { entityId }, includeValues: false);
            var mp = rows.FirstOrDefault(r => r.Id == entityId)?.MainParentId;
            if (mp == entityId)
                return true;

            // Card fallback when listing omits mainParentId (older Api).
            var card = await _api.GetEntityCardAsync(entityId, fromCache: false);
            if (card?.MainParentId == entityId)
                return true;
        }

        return false;
    }

    /// <summary>BF1 AT-BF1-6: soft-block Delete/Add while exclusive Sync/Force/mutation holds the map.</summary>
    private bool TrySoftBlockMutatingOp()
    {
        if (!_mappedSync.IsExclusiveLaneBusy) return false;
        StatusText = CloudBigFolderOpControl.SoftBlockBusyMessage;
        return true;
    }

    private async Task DeleteCloudTreeAsync(CloudItemViewModel item, bool forAllShared)
    {
        var backgroundStarted = false;
        CancellationTokenSource? mutationCts = null;
        HashSet<Guid>? pendingAbortIds = null;
        try
        {
            if (!CanDeleteItem(item))
            {
                StatusText = "You don't have permission to delete this item.";
                return;
            }

            // Soft-block while Sync/Force/another mutation owns the lane (AT-BF1-6).
            if (_mappedSync.IsExclusiveLaneBusy)
            {
                StatusText = CloudBigFolderOpControl.SoftBlockBusyMessage;
                return;
            }

            // Disk may have dedicated maps written after start (AT-CFD inject / heal) — merge before mirror resolve.
            CloudSyncMappingsMerge.UnionFromStore(SyncMappings, _syncStore.Load());
            var localMirror = CloudMappingMirrorPaths.GetLocalPathForCloudItem(item, BreadcrumbPath, SyncMappings);
            var wasMappedRoot = item.IsFolder && IsFolderSynced(item.Id);
            // Known local subtree ids (UI tree / Soft Ready meta / listing) — for purge + progressive scale + CDC1 abort.
            var knownIds = new HashSet<Guid>();
            if (item.IsFolder)
                CollectKnownLocalSubtreeIds(item.Id, knownIds);
            else
                knownIds.Add(item.Id);
            pendingAbortIds = knownIds;

            // CMS1: Pending delete honesty immediately; browse stays free while DeleteEntity runs.
            // CDC1: abort in-flight upload/download for deleted id + known descendants at confirm
            // (before DeleteEntity / progressive steps) — not after chrome Done CancelAndWaitIdle.
            StatusText = "Deleting…";
            foreach (var id in knownIds)
                _pendingDeleteIds.Add(id);
            item.SyncPhase = CloudItemSyncStatus.PhasePendingDelete;
            OnPropertyChanged(nameof(CurrentEntitySyncStatusText));
            OnPropertyChanged(nameof(HasCurrentEntitySyncStatus));
            CloudTransferAbortGate.AbortTransfers(knownIds);
            DiscardIncompletePartialsForAbortedIds(knownIds);

            mutationCts = new CancellationTokenSource();
            _userMutationCts = mutationCts;
            var ct = mutationCts.Token;

            _mappedSync.SuspendMappedRootWatchers();
            try
            {
                // Fail-closed: if this throws, do not pretend gone / purge as success.
                // Do not await Sync idle / Soft Ready / LoadCurrent before chrome Done —
                // those padded Win UI wall ~4× Api (1.0.134: 20.71s vs Api 4.8s).
                // CMS1: DeleteEntity continues after Pending delete paint; await keeps Cancel honest (BF1).
                var deletedIds = new HashSet<Guid>();
                if (forAllShared)
                {
                    await _api.DeleteSharedForAllAsync(item.Id);
                    deletedIds.Add(item.Id);
                }
                else if (item.IsFolder
                         && CloudBigFolderOpControl.ShouldUseProgressiveDelete(knownIds.Count))
                {
                    // BF1-R: progressive known-subtree deletes stay under interactive timeout;
                    // Cancel aborts between steps; Api cascade on folders covers remote-only leftovers.
                    await CloudFolderDelete.DeleteKnownSubtreeProgressiveAsync(
                        item.Id,
                        id => EnumerateKnownChildrenForDelete(id),
                        (id, token) => _api.DeleteEntityAsync(id, token),
                        deletedIds,
                        (done, total) =>
                        {
                            StatusText = CloudBigFolderOpControl.FormatDeletingProgress(done, total);
                        },
                        ct);
                }
                else
                {
                    await CloudFolderDelete.DeleteSingleRootAsync(
                        item.Id,
                        id => _api.DeleteEntityAsync(id, ct),
                        deletedIds);
                }

                // Union known locals so Soft Ready purge covers kids even after single-root cascade.
                foreach (var id in knownIds)
                    deletedIds.Add(id);

                _outboundShareRootIds.Remove(item.Id);
                _shareRootCaptions.Remove(item.Id);
                _shareRootCanWrite.Remove(item.Id);

                // NDR1: persist durable tombstones before dropping present binds.
                foreach (var id in deletedIds)
                {
                    var bound = _listingMetaStore.FindByRemoteId(id);
                    if (bound == null) continue;
                    _listingMetaStore.Tombstones.PersistDelete(
                        bound.MappingId, bound.RelativePath, bound.RemoteId, bound.IsFolder);
                }

                // Optimistic local purge — Soft Ready must not resurrect (tombstones + meta).
                _listingMetaStore.RemoveByRemoteIds(deletedIds);
                _listingDiskCache.RemoveRemoteIds(deletedIds);
                foreach (var id in deletedIds)
                    _deletedRemoteIds.Add(id);
                PurgeDeletedFromFolderTree(deletedIds);

                if (!string.IsNullOrWhiteSpace(localMirror))
                    PurgeCoveringParentMetaForMirror(localMirror);

                Items.Remove(item);
                _locations.Remove(item.Id);
                if (CurrentEntity?.Id == item.Id && ListedFolderId is { } listedId && _locations.TryGetValue(listedId, out var folder))
                    CurrentEntity = folder.Entity;

                // Chrome Done = Api success + local purge (IsUiComplete). Soft Ready / LoadCurrent background.
                StatusText = CloudFolderDelete.DeletedStatus;
                foreach (var id in knownIds)
                    _pendingDeleteIds.Remove(id);
                CloudTransferAbortGate.ClearAborted(deletedIds);

                // Background: Sync idle + mirror (AT-CFD-6) + quiet refresh. Resume watchers there.
                backgroundStarted = true;
                _ = FinishDeleteBackgroundAsync(item, localMirror, wasMappedRoot);
            }
            finally
            {
                if (ReferenceEquals(_userMutationCts, mutationCts))
                    _userMutationCts = null;
                mutationCts.Dispose();
                if (!backgroundStarted)
                    _mappedSync.ResumeMappedRootWatchers();
            }
        }
        catch (OperationCanceledException oce)
        {
            // AT-BF1-4: user Cancel mid-flight — local disk intact; no optimistic purge as success.
            // HttpClient timeout also surfaces as TaskCanceledException — paint fail, not Cancelled.
            ClearPendingDeleteMarks(pendingAbortIds, item.Id);
            item.SyncPhase = "";
            OnPropertyChanged(nameof(CurrentEntitySyncStatusText));
            OnPropertyChanged(nameof(HasCurrentEntitySyncStatus));
            if (mutationCts?.IsCancellationRequested == true)
                StatusText = CloudBigFolderOpControl.CancelledStatus;
            else
            {
                item.SyncPhase = CloudItemSyncStatus.PhaseFailed;
                ReportCaughtException(oce);
            }
        }
        catch (Exception ex)
        {
            ClearPendingDeleteMarks(pendingAbortIds, item.Id);
            item.SyncPhase = CloudItemSyncStatus.PhaseFailed;
            OnPropertyChanged(nameof(CurrentEntitySyncStatusText));
            OnPropertyChanged(nameof(HasCurrentEntitySyncStatus));
            ReportCaughtException(ex);
        }
    }

    private void ClearPendingDeleteMarks(HashSet<Guid>? knownIds, Guid fallbackId)
    {
        if (knownIds is { Count: > 0 })
        {
            foreach (var id in knownIds)
                _pendingDeleteIds.Remove(id);
        }
        else
            _pendingDeleteIds.Remove(fallbackId);
    }

    /// <summary>
    /// CDC1: discard incomplete download partials for aborted ids only (Transferring/Pending meta).
    /// Never wipe Synced siblings / whole-tree.
    /// </summary>
    private void DiscardIncompletePartialsForAbortedIds(IReadOnlyCollection<Guid> abortedIds)
    {
        if (abortedIds.Count == 0) return;
        foreach (var map in SyncMappings.ToList())
        {
            if (string.IsNullOrWhiteSpace(map.LocalPath)) continue;
            string root;
            try { root = Path.GetFullPath(map.LocalPath); }
            catch { continue; }

            var mappingId = map.CloudFolderId.ToString("N");
            var rows = _listingMetaStore.GetAll(mappingId)
                .Select(m => (m.RemoteId, m.RelativePath ?? "", m.IsFolder, (string?)m.SyncPhase));
            CloudDeleteCancelTransfers.DiscardIncompletePartialsForIds(root, rows, abortedIds);
        }
    }

    private IEnumerable<CloudFolderDelete.ChildRef> EnumerateKnownChildrenForDelete(Guid parentId)
    {
        var list = new List<CloudFolderDelete.ChildRef>();
        if (_folderTreeChildren.TryGetValue(parentId, out var nodes) && nodes != null)
        {
            foreach (var n in nodes)
                list.Add(new CloudFolderDelete.ChildRef(
                    n.Id, CloudEntityCodes.CloudFolder, CloudEntityCodes.TypeCloudFolderId));
        }

        foreach (var m in _listingMetaStore.FindChildrenByParentRemoteId(parentId))
        {
            if (m.RemoteId == Guid.Empty) continue;
            list.Add(new CloudFolderDelete.ChildRef(
                m.RemoteId,
                m.IsFolder ? CloudEntityCodes.CloudFolder : CloudEntityCodes.CloudFile,
                m.IsFolder ? CloudEntityCodes.TypeCloudFolderId : CloudEntityCodes.TypeCloudFileId));
        }

        if (ListedFolderId == parentId)
        {
            foreach (var row in Items)
            {
                list.Add(new CloudFolderDelete.ChildRef(
                    row.Id,
                    row.IsFolder ? CloudEntityCodes.CloudFolder : CloudEntityCodes.CloudFile,
                    row.IsFolder ? CloudEntityCodes.TypeCloudFolderId : CloudEntityCodes.TypeCloudFileId));
            }
        }

        return list;
    }

    /// <summary>
    /// After chrome Done: release Sync handles, delete local mirror (NFR-SYNC-1), quiet refresh.
    /// Must not gate UI Done (Soft Ready / tree hydrate stay off the confirm wall-clock).
    /// </summary>
    private async Task FinishDeleteBackgroundAsync(
        CloudItemViewModel item,
        string? localMirror,
        bool wasMappedRoot)
    {
        try
        {
            // IsBackgroundAfterUiComplete: CancelAndWaitIdle / DeleteLocalMirror / LoadCurrent.
            await _mappedSync.CancelAndWaitIdleAsync(TimeSpan.FromSeconds(8));

            await MappedFolderIoGate.RunSyncAsync(() =>
                CloudMappingMirrorPaths.DeleteLocalMirror(item, localMirror));

            if (!string.IsNullOrWhiteSpace(localMirror))
                Services.Sync.DeletedLocalMirrorTombstones.Remember(localMirror);

            if (wasMappedRoot)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                    () => RemoveMappingQuiet(item.Id));
            }

            await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                () => LoadCurrentAsync(quiet: true));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                () => ReportCaughtException(ex));
        }
        finally
        {
            _mappedSync.ResumeMappedRootWatchers();
        }
    }

    /// <summary>
    /// Gather folder/file ids under <paramref name="rootId"/> from local UI tree cache,
    /// Soft Ready sync-meta, and the current listing — no GetEntities. Used to purge after
    /// single-root DeleteEntity (Api cascade owns the remote subtree).
    /// </summary>
    private void CollectKnownLocalSubtreeIds(Guid rootId, HashSet<Guid> into)
    {
        CloudFolderDelete.CollectKnownSubtreeIds(
            rootId,
            id =>
            {
                var list = new List<CloudFolderDelete.ChildRef>();
                if (_folderTreeChildren.TryGetValue(id, out var nodes) && nodes != null)
                {
                    foreach (var n in nodes)
                        list.Add(new CloudFolderDelete.ChildRef(
                            n.Id, CloudEntityCodes.CloudFolder, CloudEntityCodes.TypeCloudFolderId));
                }

                foreach (var m in _listingMetaStore.FindChildrenByParentRemoteId(id))
                {
                    if (m.RemoteId == Guid.Empty) continue;
                    list.Add(new CloudFolderDelete.ChildRef(
                        m.RemoteId,
                        m.IsFolder ? CloudEntityCodes.CloudFolder : CloudEntityCodes.CloudFile,
                        m.IsFolder ? CloudEntityCodes.TypeCloudFolderId : CloudEntityCodes.TypeCloudFileId));
                }

                if (ListedFolderId == id)
                {
                    foreach (var row in Items)
                    {
                        list.Add(new CloudFolderDelete.ChildRef(
                            row.Id,
                            row.IsFolder ? CloudEntityCodes.CloudFolder : CloudEntityCodes.CloudFile,
                            row.IsFolder ? CloudEntityCodes.TypeCloudFolderId : CloudEntityCodes.TypeCloudFileId));
                    }
                }

                return list;
            },
            into);
    }

    /// <summary>
    /// When a dedicated map path sits under another mapping (MyNotesFolder), drop that relative
    /// prefix from sync-meta so Soft Ready / Compare cannot keep the deleted tree "alive".
    /// </summary>
    private void PurgeCoveringParentMetaForMirror(string localMirror)
    {
        string fullMirror;
        try { fullMirror = Path.GetFullPath(localMirror); }
        catch { fullMirror = localMirror; }

        foreach (var map in SyncMappings.ToList())
        {
            if (string.IsNullOrWhiteSpace(map.LocalPath)) continue;
            string fullRoot;
            try { fullRoot = Path.GetFullPath(map.LocalPath); }
            catch { continue; }

            if (string.Equals(fullRoot, fullMirror, StringComparison.OrdinalIgnoreCase))
            {
                _listingMetaStore.ClearMapping(map.CloudFolderId.ToString("N"));
                continue;
            }

            var rootPrefix = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                             + Path.DirectorySeparatorChar;
            if (!fullMirror.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            var rel = Path.GetRelativePath(fullRoot, fullMirror).Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(rel) || rel.StartsWith("..", StringComparison.Ordinal))
                continue;

            var mappingId = map.CloudFolderId.ToString("N");
            foreach (var twin in _listingMetaStore.GetAll(mappingId))
            {
                var path = Services.Sync.SyncPathUtil.Normalize(twin.RelativePath);
                var prefix = Services.Sync.SyncPathUtil.Normalize(rel);
                if (path != prefix && !path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                    continue;
                _listingMetaStore.Tombstones.PersistDelete(
                    mappingId, twin.RelativePath, twin.RemoteId, twin.IsFolder);
            }

            var twinIds = _listingMetaStore.RemoveByRelativePathPrefix(mappingId, rel);
            foreach (var id in twinIds)
                _deletedRemoteIds.Add(id);
        }
    }

    public async Task DownloadAsync(CloudItemViewModel item)
    {
        if (item.IsFolder) return;
        try
        {
            var stream = await _api.GetFileStreamAsync(item.Id);
            DownloadFile?.Invoke(item.Name, stream);
        }
        catch (Exception ex)
        {
            ReportCaughtException(ex);
        }
    }

    private async Task DownloadEntityAsync(CloudEntityRef file)
    {
        try
        {
            var stream = await _api.GetFileStreamAsync(file.Id);
            DownloadFile?.Invoke(file.Name, stream);
        }
        catch (Exception ex)
        {
            ReportCaughtException(ex);
        }
    }

    /// <summary>QFR1: Rename writable Cloud / mapped / local-only folder (tree + list menu).</summary>
    public bool CanRenameItem(CloudItemViewModel item)
    {
        if (item == null) return false;
        var allowsWrite = CanDeleteItem(item);
        return CloudFolderRename.CanRenameFolder(
            item.IsFolder,
            item.IsVirtualEntry || CloudVirtualNodes.IsVirtual(item.Id),
            item.Id,
            allowsWrite,
            _myCloudRootId,
            _knownCloudRootIds);
    }

    private void RenameFolder(CloudItemViewModel item)
    {
        if (!CanRenameItem(item))
        {
            StatusText = "You don't have permission to rename this folder.";
            return;
        }

        if (TrySoftBlockMutatingOp()) return;

        if (!Dialogs.InputDialog.TryShow("Folder name:", "Rename", item.Name, out var raw)
            || string.IsNullOrWhiteSpace(raw))
            return;

        var nameTrim = CloudFolderRename.SanitizeFolderName(raw);
        if (string.IsNullOrEmpty(nameTrim))
        {
            StatusText = "Invalid folder name.";
            return;
        }

        if (CloudFolderRename.NamesEqual(nameTrim, item.Name))
            return;

        var oldName = item.Name;
        var localPath = ResolveRenameLocalPath(item);
        var breadcrumbSnapshot = BreadcrumbPath.ToList();
        var mappingsSnapshot = SyncMappings.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                string? newLocal = null;
                CloudSyncMapping? syncRoot = null;

                if (!string.IsNullOrWhiteSpace(localPath) && Directory.Exists(localPath))
                {
                    newLocal = CloudFolderRename.TrySiblingPath(localPath, nameTrim);
                    if (newLocal == null)
                        throw new InvalidOperationException("Cannot rename to that name.");
                    if (Directory.Exists(newLocal) || File.Exists(newLocal))
                        throw new InvalidOperationException($"A folder named \"{nameTrim}\" already exists.");

                    Directory.Move(localPath, newLocal);

                    // Mapped root: LocalPath must follow the directory move.
                    var selfMap = mappingsSnapshot.FirstOrDefault(
                        m => m.CloudFolderId == item.Id && !string.IsNullOrWhiteSpace(m.LocalPath));
                    if (selfMap != null)
                    {
                        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            selfMap.LocalPath = newLocal;
                            selfMap.CloudFolderName = nameTrim;
                            _syncStore.Save(SyncMappings);
                        });
                        syncRoot = selfMap;
                    }
                    else if (CloudMappingMirrorPaths.TryGetSyncedMirror(
                                 ListedFolderId ?? item.Id,
                                 breadcrumbSnapshot,
                                 mappingsSnapshot,
                                 out var mapUnder,
                                 out _))
                    {
                        syncRoot = mapUnder;
                    }
                    else
                    {
                        // Walk mappings by path coverage when tree row ≠ listed tip.
                        foreach (var m in mappingsSnapshot)
                        {
                            if (string.IsNullOrWhiteSpace(m.LocalPath)) continue;
                            if (LocalPathCoverage.IsUnderOrEqual(localPath, m.LocalPath)
                                || LocalPathCoverage.IsUnderOrEqual(newLocal, m.LocalPath))
                            {
                                syncRoot = m;
                                break;
                            }
                        }
                    }

                    // QSL1 NotesRootPaths root rename — rewrite settings path.
                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        TryRewriteNotesRootAfterLocalRename(localPath, newLocal);
                    });
                }

                var isLocalBrowse = QuickStoreLocalRoot.IsLocalBrowseId(item.Id)
                    || CloudInteractiveListing.IsProvisionalLocalId(item.Id);

                if (syncRoot != null && !string.IsNullOrWhiteSpace(syncRoot.LocalPath))
                {
                    await _mappedSync.RunFolderSynchronizeAsync(
                        syncRoot.CloudFolderId, syncRoot.LocalPath);
                }
                else if (!isLocalBrowse)
                {
                    await _api.AddValueAsync(item.Id, nameTrim);
                }
                else if (string.IsNullOrWhiteSpace(newLocal))
                {
                    throw new InvalidOperationException("Local folder path not found.");
                }

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    ApplyRenamedFolderChrome(item.Id, oldName, nameTrim, newLocal);
                    StatusText = "Renamed";
                    _ = LoadCurrentAsync(quiet: true);
                });
            }
            catch (Exception ex)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => ReportCaughtException(ex));
            }
        });
    }

    private string? ResolveRenameLocalPath(CloudItemViewModel item)
    {
        if (_folderTreeLocalDirectory.TryGetValue(item.Id, out var cached)
            && !string.IsNullOrWhiteSpace(cached))
            return cached;

        if (TryResolveLocalOnlyDirectory(item.Id, out var qsl, out _, out _))
            return qsl;

        return CloudMappingMirrorPaths.GetLocalPathForCloudItem(
            item, BreadcrumbPath, SyncMappings);
    }

    private void TryRewriteNotesRootAfterLocalRename(string oldPath, string newPath)
    {
        if (!NotesRootSettings.TryNormalize(oldPath, out var oldFull)
            || !NotesRootSettings.TryNormalize(newPath, out var newFull))
            return;

        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        if (!roots.Any(r => NotesRootSettings.PathsEqual(r, oldFull)))
            return;

        var next = CloudFolderRename.ReplaceRootPath(roots, oldFull, newFull);
        var selected = NotesRootSettings.ResolveSelected(settings, roots);
        if (NotesRootSettings.PathsEqual(selected, oldFull))
            selected = newFull;
        NotesRootSettings.Write(settings, next, selected);
        _settingsService.SaveSettings(settings);
        LocalOnlyRootsChanged?.Invoke();
    }

    private void ApplyRenamedFolderChrome(Guid id, string oldName, string newName, string? newLocalPath)
    {
        _folderTreeNames[id] = newName;
        if (!string.IsNullOrWhiteSpace(newLocalPath))
            _folderTreeLocalDirectory[id] = newLocalPath;

        foreach (var row in FolderTreeRows)
        {
            if (row.Id == id)
                row.Name = newName;
        }

        foreach (var b in BreadcrumbPath)
        {
            if (b.Id == id)
                b.Name = newName;
        }

        OnPropertyChanged(nameof(BreadcrumbPath));

        var listItem = Items.FirstOrDefault(i => i.Id == id);
        if (listItem != null)
            listItem.Name = newName;

        if (CurrentEntity?.Id == id)
        {
            CurrentEntity = CurrentEntity with { Name = newName };
            OnPropertyChanged(nameof(CurrentEntity));
            OnPropertyChanged(nameof(HeaderTitle));
        }

        // Keep mapping display name when this id is a mapped root (path already updated).
        var map = SyncMappings.FirstOrDefault(m => m.CloudFolderId == id);
        if (map != null && !string.Equals(map.CloudFolderName, newName, StringComparison.Ordinal))
        {
            map.CloudFolderName = newName;
            _syncStore.Save(SyncMappings);
        }

        _ = oldName;
    }
}

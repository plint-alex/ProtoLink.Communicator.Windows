using System.IO;
using System.Net.Http;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Services;

namespace ProtoLink.Communicator.Windows.Services.Sync;

public sealed partial class SyncEngine
{
    /// <summary>
    /// Live PLRU walk holds the Sync lane, so AutoPush cannot heal a queue-move that
    /// happens after the root-start pass. AutoPush heals every mapped root; large-map
    /// walk heals once at the root listing; LFB1 full Sync heals each root after that
    /// root's local status, and ApplyLocal heals again after the walk.
    /// </summary>
    private async Task<int> HealAllMappedQueueMovesAsync(
        IReadOnlyList<SyncMappingInfo> mappings,
        CancellationToken ct)
    {
        var applied = 0;
        foreach (var mapping in mappings)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(mapping.LocalRootPath))
            {
                SyncMissingLocalPath.Log("HealMappedQueueMoves", "", mapping.LocalRootPath);
                continue;
            }

            var dirty = new HashSet<string>(StringComparer.Ordinal);
            applied += await HealMappedQueueMovesAsync(mapping, dirty, ct).ConfigureAwait(false);
        }

        return applied;
    }

    /// <summary>
    /// Live PLRU: bound queue-task meta can stay on a gone queue path after AgentTeam
    /// moves the leaf. Reparent the existing Cloud folder onto the unique on-disk sibling
    /// and rewrite descendant binds so leftover dest rows are not left with empty RemoteIds.
    /// Twin dest binds drop the gone source meta only — Force-prune wipe protect stays.
    /// Unbound dest rows adopt a same-named Cloud leftover listed under a sibling queue.
    /// </summary>
    private async Task<int> HealMappedQueueMovesAsync(
        SyncMappingInfo mapping,
        HashSet<string> dirty,
        CancellationToken ct)
    {
        var applied = 0;
        var siblingCache = new Dictionary<Guid, List<RemoteEntryInfo>>();
        var sources = _store.GetAll(mapping.Id)
            .Where(m => m.IsFolder && m.RemoteId != Guid.Empty)
            .Where(m => AgentsRoleQueuePaths.TryParseQueueTaskFolder(
                m.RelativePath ?? "", out _, out _, out _))
            .OrderBy(m => SyncPathUtil.Normalize(m.RelativePath), StringComparer.Ordinal)
            .ToList();

        foreach (var meta in sources)
        {
            ct.ThrowIfCancellationRequested();
            var oldPath = SyncPathUtil.Normalize(meta.RelativePath ?? "");
            if (LocalPathExists(mapping, oldPath, isFolder: true))
                continue;

            var destPath = AgentsRoleQueuePaths.TryFindLocalSiblingQueueLeafPath(
                mapping.LocalRootPath, oldPath);
            if (string.IsNullOrEmpty(destPath))
                continue;
            destPath = SyncPathUtil.Normalize(destPath);

            var destParentPath = SyncPathUtil.ParentOf(destPath);
            var newParentId = SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
                mapping.CloudFolderId, destParentPath, ResolveParentId(mapping, destParentPath));
            if (newParentId == null)
                continue;

            var destBound = _store.GetAll(mapping.Id).FirstOrDefault(m =>
                m.RemoteId != Guid.Empty
                && SyncPathUtil.Normalize(m.RelativePath) == destPath);
            if (destBound != null && destBound.RemoteId != meta.RemoteId)
            {
                DropGoneQueueMoveMeta(mapping, oldPath, dirty);
                continue;
            }

            try
            {
                await ReparentCloudFolderAsync(meta.RemoteId, meta.ParentRemoteId, newParentId.Value)
                    .ConfigureAwait(false);

                _store.Delete(mapping.Id, oldPath);
                DropUnboundPath(mapping, destPath);
                _store.Upsert(new SyncItemMeta
                {
                    MappingId = mapping.Id,
                    RemoteId = meta.RemoteId,
                    ParentRemoteId = newParentId.Value,
                    RelativePath = destPath,
                    IsFolder = true,
                    SizeBytes = meta.SizeBytes,
                    ContentHash = meta.ContentHash,
                    RemoteUpdateTime = meta.RemoteUpdateTime
                });
                RewriteDescendantMetaPaths(mapping, oldPath, destPath, dirty);
                dirty.Add(oldPath);
                dirty.Add(destPath);
                applied++;
            }
            catch (Exception ex) when (CloudFolderSynchronizer.IsAuthFailure(ex))
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or InvalidOperationException)
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "HealMappedQueueMoves",
                    oldPath,
                    meta.RemoteId.ToString("D"),
                    ex.Message);
            }
        }

        applied += await AdoptUnboundQueueTaskFoldersAsync(mapping, dirty, siblingCache, ct)
            .ConfigureAwait(false);
        // Live 1.2.114: large-map BindLeftover listed Cloud for every bound queue folder
        // with unbound descendants before leftover ApplyLocal. Protolink.ru CloudMeta
        // stalled at the root and nested progress evidence never uploaded.
        if (_store.GetAll(mapping.Id).Count <= SyncMappedHidePrune.AutoPushMaxBoundItems)
        {
            applied += await BindLeftoverQueueTaskFilesAsync(mapping, dirty, siblingCache, ct)
                .ConfigureAwait(false);
        }

        return applied;
    }

    /// <summary>
    /// Live leftover: Cloud still lists the leaf under the old queue while local meta
    /// never bound that folder. Dest inventory stays empty RemoteId until the leaf is
    /// adopted from the sibling queue listing.
    /// </summary>
    private async Task<int> AdoptUnboundQueueTaskFoldersAsync(
        SyncMappingInfo mapping,
        HashSet<string> dirty,
        Dictionary<Guid, List<RemoteEntryInfo>> siblingCache,
        CancellationToken ct)
    {
        var applied = 0;
        foreach (var destPath in AgentsRoleQueuePaths.EnumerateLocalQueueTaskFolders(mapping.LocalRootPath))
        {
            ct.ThrowIfCancellationRequested();
            if (!AgentsRoleQueuePaths.TryParseQueueTaskFolder(
                    destPath, out var scopeKey, out _, out var leaf))
                continue;

            var destBound = FindBoundFolder(mapping, destPath);
            if (destBound != null)
                continue;

            var destParentPath = SyncPathUtil.ParentOf(destPath);
            var newParentId = SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
                mapping.CloudFolderId, destParentPath, ResolveParentId(mapping, destParentPath));
            if (newParentId == null)
                continue;

            RemoteEntryInfo? match = null;
            Guid oldParentId = Guid.Empty;
            var ambiguous = false;
            foreach (var siblingParentPath in SiblingQueueParentPaths(destPath, scopeKey))
            {
                var siblingParentId = ResolveParentId(mapping, siblingParentPath);
                if (siblingParentId == null || siblingParentId == Guid.Empty)
                    continue;
                var (found, listingOk) = await ResolveExistingSiblingAsync(
                        siblingParentId.Value, leaf, isFolder: true, new List<RemoteLocated>(), siblingCache, ct)
                    .ConfigureAwait(false);
                if (!listingOk)
                    continue;
                if (found == null)
                    continue;
                if (match != null && match.Id != found.Id)
                {
                    ambiguous = true;
                    break;
                }

                match = found;
                oldParentId = siblingParentId.Value;
            }

            if (ambiguous || match == null)
                continue;

            var destOwner = _store.GetAll(mapping.Id).FirstOrDefault(m =>
                m.RemoteId == match.Id
                && SyncPathUtil.Normalize(m.RelativePath) != destPath);
            if (destOwner != null && LocalPathExists(mapping, destOwner.RelativePath, destOwner.IsFolder))
                continue;

            try
            {
                await ReparentCloudFolderAsync(match.Id, oldParentId, newParentId.Value)
                    .ConfigureAwait(false);
                if (destOwner != null)
                    DropGoneQueueMoveMeta(mapping, destOwner.RelativePath ?? "", dirty);
                DropUnboundPath(mapping, destPath);
                _store.Upsert(new SyncItemMeta
                {
                    MappingId = mapping.Id,
                    RemoteId = match.Id,
                    ParentRemoteId = newParentId.Value,
                    RelativePath = destPath,
                    IsFolder = true,
                    SizeBytes = 0
                });
                dirty.Add(destPath);
                applied++;
            }
            catch (Exception ex) when (CloudFolderSynchronizer.IsAuthFailure(ex))
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or InvalidOperationException)
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "HealMappedQueueMoves.Adopt",
                    destPath,
                    match.Id.ToString("D"),
                    ex.Message);
            }
        }

        return applied;
    }

    /// <summary>
    /// After the dest folder is bound, leftover local files still carry empty RemoteIds
    /// until Cloud listing writes the real ids. Bind without getFile so AutoPush budget
    /// cannot leave evidence unbound.
    /// </summary>
    private async Task<int> BindLeftoverQueueTaskFilesAsync(
        SyncMappingInfo mapping,
        HashSet<string> dirty,
        Dictionary<Guid, List<RemoteEntryInfo>> siblingCache,
        CancellationToken ct)
    {
        var applied = 0;
        foreach (var destPath in AgentsRoleQueuePaths.EnumerateLocalQueueTaskFolders(mapping.LocalRootPath))
        {
            ct.ThrowIfCancellationRequested();
            var folder = FindBoundFolder(mapping, destPath);
            if (folder == null)
                continue;
            if (!HasUnboundLocalDescendant(mapping, destPath))
                continue;

            try
            {
                applied += await BindLocalTreeFromCloudAsync(
                        mapping, destPath, folder.RemoteId, dirty, siblingCache, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (CloudFolderSynchronizer.IsAuthFailure(ex))
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or InvalidOperationException)
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "HealMappedQueueMoves.BindLeftover",
                    destPath,
                    folder.RemoteId.ToString("D"),
                    ex.Message);
            }
        }

        return applied;
    }

    private async Task<int> BindLocalTreeFromCloudAsync(
        SyncMappingInfo mapping,
        string relativeFolder,
        Guid folderRemoteId,
        HashSet<string> dirty,
        Dictionary<Guid, List<RemoteEntryInfo>> siblingCache,
        CancellationToken ct)
    {
        var applied = 0;
        var full = ToFull(mapping.LocalRootPath, relativeFolder);
        if (!Directory.Exists(full))
            return 0;

        IReadOnlyList<RemoteEntryInfo> kids;
        try
        {
            kids = await ListSiblingEntriesAsync(folderRemoteId, siblingCache, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "HealMappedQueueMoves.List",
                relativeFolder,
                folderRemoteId.ToString("D"),
                ex.Message);
            return 0;
        }

        foreach (var kid in kids)
        {
            ct.ThrowIfCancellationRequested();
            var childRel = SyncPathUtil.Join(relativeFolder, kid.Name);
            var childFull = ToFull(mapping.LocalRootPath, childRel);
            var localFolder = Directory.Exists(childFull);
            var localFile = File.Exists(childFull);
            if (kid.IsFolder && !localFolder)
                continue;
            if (!kid.IsFolder && !localFile)
                continue;

            var existing = _store.GetAll(mapping.Id).FirstOrDefault(m =>
                SyncPathUtil.Normalize(m.RelativePath) == childRel);
            if (existing != null && existing.RemoteId == kid.Id)
            {
                if (kid.IsFolder)
                    applied += await BindLocalTreeFromCloudAsync(
                            mapping, childRel, kid.Id, dirty, siblingCache, ct)
                        .ConfigureAwait(false);
                continue;
            }

            if (existing != null && existing.RemoteId != Guid.Empty && existing.RemoteId != kid.Id)
                continue;

            if (SyncMetaRemoteIdUniqueness.WouldCollapse(
                    _store.GetAll(mapping.Id), mapping.Id, childRel, kid.Id)
                && !TryReleaseGhostRemoteIdConflict(mapping, childRel, kid.Id))
                continue;

            DropUnboundPath(mapping, childRel);
            long size = 0;
            var hash = "";
            if (!kid.IsFolder && localFile)
            {
                size = new FileInfo(childFull).Length;
                try
                {
                    hash = ContentHashUtil.TrySha256HexFile(childFull) ?? "";
                }
                catch (Exception ex) when (SyncLockedFile.IsLocked(ex))
                {
                    hash = "";
                }
            }

            _store.Upsert(new SyncItemMeta
            {
                MappingId = mapping.Id,
                RemoteId = kid.Id,
                ParentRemoteId = folderRemoteId,
                RelativePath = childRel,
                IsFolder = kid.IsFolder,
                SizeBytes = size,
                ContentHash = hash,
                RemoteUpdateTime = kid.UpdateTime,
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
            if (!kid.IsFolder && localFile && FileBytesEnabled)
                await TryUploadLocalBytesAsync(kid.Id, childFull, childRel, ct).ConfigureAwait(false);
            dirty.Add(childRel);
            applied++;

            if (kid.IsFolder)
                applied += await BindLocalTreeFromCloudAsync(
                        mapping, childRel, kid.Id, dirty, siblingCache, ct)
                    .ConfigureAwait(false);
        }

        return applied;
    }

    private async Task ReparentCloudFolderAsync(Guid remoteId, Guid oldParentId, Guid newParentId)
    {
        if (newParentId == oldParentId)
            return;
        if (oldParentId != Guid.Empty)
            await _api.RemoveParentAsync(remoteId, oldParentId).ConfigureAwait(false);
        await _api.AddParentAsync(remoteId, newParentId).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<RemoteEntryInfo>> ListSiblingEntriesAsync(
        Guid parentId,
        Dictionary<Guid, List<RemoteEntryInfo>> siblingCache,
        CancellationToken ct)
    {
        if (siblingCache.TryGetValue(parentId, out var cached))
            return cached;

        var entities = await ListParentChildrenForSiblingMatchAsync(parentId, ct).ConfigureAwait(false);
        var kids = new List<RemoteEntryInfo>();
        foreach (var e in entities)
        {
            var isFolderCode = CloudEntityClassify.IsFolder(e.TypeEntityId, e.Code);
            var isFileCode = CloudEntityClassify.IsFile(e.TypeEntityId, e.Code);
            if (!isFolderCode && !isFileCode) continue;
            var name = CloudApiService.GetDisplayName(e);
            if (string.IsNullOrEmpty(name)) continue;
            if (isFileCode && CloudApiService.IsSyntheticCloudFileDisplayName(e, name))
                continue;
            if (isFolderCode && CloudApiService.IsSyntheticCloudFolderDisplayName(e, name))
                continue;
            kids.Add(new RemoteEntryInfo
            {
                Id = e.Id,
                ParentId = parentId,
                Name = name,
                IsFolder = isFolderCode,
                UpdateTime = e.UpdateTime == default ? null : e.UpdateTime
            });
        }

        siblingCache[parentId] = kids;
        return kids;
    }

    private void DropGoneQueueMoveMeta(SyncMappingInfo mapping, string oldPath, HashSet<string> dirty)
    {
        var prefix = SyncPathUtil.Normalize(oldPath);
        foreach (var row in _store.GetAll(mapping.Id))
        {
            var path = SyncPathUtil.Normalize(row.RelativePath ?? "");
            if (path != prefix && !path.StartsWith(prefix + "/", StringComparison.Ordinal))
                continue;
            _store.Delete(mapping.Id, path);
            dirty.Add(path);
        }
    }

    private void DropUnboundPath(SyncMappingInfo mapping, string relativePath)
    {
        var path = SyncPathUtil.Normalize(relativePath);
        var row = _store.GetAll(mapping.Id).FirstOrDefault(m =>
            SyncPathUtil.Normalize(m.RelativePath) == path);
        if (row == null || row.RemoteId != Guid.Empty)
            return;
        _store.Delete(mapping.Id, path);
    }

    private SyncItemMeta? FindBoundFolder(SyncMappingInfo mapping, string relativePath)
    {
        var path = SyncPathUtil.Normalize(relativePath);
        return _store.GetAll(mapping.Id).FirstOrDefault(m =>
            m.IsFolder
            && m.RemoteId != Guid.Empty
            && SyncPathUtil.Normalize(m.RelativePath) == path);
    }

    private bool HasUnboundLocalDescendant(SyncMappingInfo mapping, string folderPath)
    {
        var prefix = SyncPathUtil.Normalize(folderPath) + "/";
        var bound = new HashSet<string>(
            _store.GetAll(mapping.Id)
                .Where(m => m.RemoteId != Guid.Empty)
                .Select(m => SyncPathUtil.Normalize(m.RelativePath)),
            StringComparer.Ordinal);
        var full = ToFull(mapping.LocalRootPath, folderPath);
        if (!Directory.Exists(full))
            return false;

        try
        {
            foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
            {
                var rel = SyncPathUtil.Normalize(
                    Path.GetRelativePath(mapping.LocalRootPath, file).Replace('\\', '/'));
                if (!rel.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                if (!bound.Contains(rel))
                    return true;
            }

            foreach (var dir in Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories))
            {
                var rel = SyncPathUtil.Normalize(
                    Path.GetRelativePath(mapping.LocalRootPath, dir).Replace('\\', '/'));
                if (!rel.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                if (!bound.Contains(rel))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }

        return false;
    }

    private static IEnumerable<string> SiblingQueueParentPaths(string destPath, string scopeKey)
    {
        var destParent = SyncPathUtil.ParentOf(destPath);
        var queues = scopeKey.StartsWith("roles/", StringComparison.Ordinal)
            ? new[] { "todo", "progress", "hold", "done" }
            : new[] { "todo", "done" };
        var grand = SyncPathUtil.ParentOf(destParent);
        foreach (var queue in queues)
        {
            var siblingParent = string.IsNullOrEmpty(grand) ? queue : grand + "/" + queue;
            if (siblingParent.Equals(destParent, StringComparison.Ordinal))
                continue;
            yield return siblingParent;
        }
    }
}

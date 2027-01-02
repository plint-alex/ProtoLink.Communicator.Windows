using System.IO;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;

namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// AT-MHC: after a mapping walk, parent listing omit + GetEntities-by-id omit means the CloudFile is hidden.
/// Prune that local mirror without waiting for sibling mapping walks (Protolink.ru can take minutes).
/// Listing-miss kids that GetEntities-by-id still returns stay for later rematerialize.
/// Mapping-root listing still-visible kids stay even if by-id omits them.
/// </summary>
internal static class SyncMappedHidePrune
{
    /// <summary>
    /// AutoPush by-id hide prune stays on mappings whose bound inventory fits the 60s
    /// budget. User_Test_1 is tens of rows; Protolink.ru is ~20k and is pruned on full Sync.
    /// </summary>
    internal const int AutoPushMaxBoundItems = 500;

    public static async Task PruneOmittedHiddenAfterWalkAsync(
        JsonSyncMetadataStore store,
        CloudApiService api,
        SyncMappingInfo mapping,
        IReadOnlyList<RemoteLocated> remoteLocated,
        Func<string, string, string> toFull,
        CancellationToken ct)
    {
        var listed = remoteLocated
            .Where(x => x.MappingId == mapping.Id)
            .Select(x => x.Entry.Id)
            .ToHashSet();
        var omitted = store.GetAll(mapping.Id)
            .Where(m => m.RemoteId != Guid.Empty && !listed.Contains(m.RemoteId))
            .ToList();
        await PruneUnconfirmedAsync(
            store, api, mapping, omitted, toFull, "PruneHiddenAfterWalk.VisibleConfirm", ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// AT-MHC: GetEntities-by-id omit is hide proof. Run before leftover sibling Push so
    /// User_Test_1 leftovers do not wait for Protolink.ru upload/walk.
    /// Parent listing still-visible kids stay even if by-id omits them (live UT1 over-wipe).
    /// </summary>
    public static async Task PruneHiddenMappedByIdAsync(
        JsonSyncMetadataStore store,
        CloudApiService api,
        SyncMappingInfo mapping,
        Func<string, string, string> toFull,
        CancellationToken ct)
    {
        var bound = store.GetAll(mapping.Id)
            .Where(m => m.RemoteId != Guid.Empty)
            .ToList();
        HashSet<Guid> listedAtRoot;
        try
        {
            var kids = await api.GetEntitiesAsync(new[] { mapping.CloudFolderId }, includeValues: false)
                .ConfigureAwait(false);
            listedAtRoot = kids.Select(k => k.Id).ToHashSet();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "PruneHiddenById.ParentListing",
                mapping.LocalRootPath,
                mapping.CloudFolderId.ToString("D"),
                ex.Message);
            listedAtRoot = new HashSet<Guid>();
        }

        var candidates = bound
            .Where(m => !listedAtRoot.Contains(m.RemoteId))
            .ToList();
        await PruneUnconfirmedAsync(
            store, api, mapping, candidates, toFull, "PruneHiddenById.VisibleConfirm", ct)
            .ConfigureAwait(false);
    }

    private static async Task PruneUnconfirmedAsync(
        JsonSyncMetadataStore store,
        CloudApiService api,
        SyncMappingInfo mapping,
        List<SyncItemMeta> candidates,
        Func<string, string, string> toFull,
        string confirmPhase,
        CancellationToken ct)
    {
        if (candidates.Count == 0) return;

        HashSet<Guid> stillVisible;
        try
        {
            stillVisible = await SyncMappedVisibleConfirm.LoadVisibleIdsAsync(
                api, candidates.Select(m => m.RemoteId), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                confirmPhase,
                mapping.LocalRootPath,
                mapping.CloudFolderId.ToString("D"),
                ex.Message);
            return;
        }

        var boundCount = store.GetAll(mapping.Id).Count(m => m.RemoteId != Guid.Empty);
        // Empty/stub by-id that omits every bound kid must not mass-mark Agents no-resurrect.
        if (stillVisible.Count == 0 && candidates.Count > 0 && candidates.Count >= boundCount)
            return;

        foreach (var meta in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (stillVisible.Contains(meta.RemoteId)) continue;
            if (IsLocalDirty(mapping, meta, toFull)) continue;
            await TryDeleteLocalAndDropMetaAsync(store, mapping, meta, toFull, ct).ConfigureAwait(false);
        }
    }

    public static async Task<bool> TryDeleteLocalAndDropMetaAsync(
        JsonSyncMetadataStore store,
        SyncMappingInfo mapping,
        SyncItemMeta meta,
        Func<string, string, string> toFull,
        CancellationToken ct)
    {
        if (AgentsRoleQueuePaths.IsUnderAgentsTree(meta.RelativePath) ||
            AgentsRoleQueuePaths.IsForcePruneProtected(meta.RelativePath, mapping.LocalRootPath))
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "ApplyRemotePhase.AgentsTreeSkipRemoved",
                meta.RelativePath,
                meta.RemoteId.ToString("D"),
                "skip Sync Removed under Agents tree");
            // AT-NDR1-22: keep leftover local; persist no-resurrect, leftover LocalOnly, then drop the stale bind.
            PersistAgentsLeftoverNoResurrect(store, mapping, meta, toFull);
            return false;
        }

        var full = toFull(mapping.LocalRootPath, meta.RelativePath);
        try
        {
            if (meta.IsFolder) await MappedFolderIoGate.DeleteDirectoryAsync(full).ConfigureAwait(false);
            else await MappedFolderIoGate.DeleteFileAsync(full).ConfigureAwait(false);
        }
        catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex)
                                  || ex is IOException or UnauthorizedAccessException)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "ApplyRemotePhase.Removed",
                meta.RelativePath,
                meta.RemoteId.ToString("D"),
                ex.Message);
        }

        ct.ThrowIfCancellationRequested();
        var stillLocal = meta.IsFolder ? Directory.Exists(full) : File.Exists(full);
        if (stillLocal)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "ApplyRemotePhase.Removed",
                meta.RelativePath,
                meta.RemoteId.ToString("D"),
                "local path still present after prune");
            return false;
        }

        store.Tombstones.PersistHide(mapping.Id, meta.RelativePath, meta.RemoteId, meta.IsFolder);
        DeletedLocalMirrorTombstones.Remember(full);
        store.Delete(mapping.Id, meta.RelativePath);
        DropListingCacheKids(store, new[] { meta.RemoteId });
        return true;
    }

    internal static void PersistAgentsLeftoverNoResurrect(
        JsonSyncMetadataStore store,
        SyncMappingInfo mapping,
        SyncItemMeta meta,
        Func<string, string, string> toFull)
    {
        var prefix = SyncPathUtil.Normalize(meta.RelativePath ?? "");
        var rows = store.GetAll(mapping.Id)
            .Where(row =>
            {
                var path = SyncPathUtil.Normalize(row.RelativePath ?? "");
                return path == prefix
                    || (!string.IsNullOrEmpty(prefix)
                        && path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase));
            })
            .ToList();
        if (rows.Count == 0)
            rows.Add(meta);

        store.Tombstones.BeginBatch();
        var droppedIds = new List<Guid>();
        var leftover = new List<SyncItemMeta>();
        try
        {
            foreach (var row in rows)
            {
                store.Tombstones.PersistNoResurrect(mapping.Id, row.RelativePath, row.RemoteId, row.IsFolder);
                if (row.RemoteId != Guid.Empty)
                    droppedIds.Add(row.RemoteId);
                var full = toFull(mapping.LocalRootPath, row.RelativePath);
                var localStays = row.IsFolder ? Directory.Exists(full) : File.Exists(full);
                store.Delete(mapping.Id, row.RelativePath);
                if (!localStays)
                    continue;
                leftover.Add(new SyncItemMeta
                {
                    MappingId = mapping.Id,
                    RemoteId = Guid.Empty,
                    ParentRemoteId = row.ParentRemoteId,
                    RelativePath = row.RelativePath,
                    IsFolder = row.IsFolder,
                    SizeBytes = row.SizeBytes,
                    ContentHash = row.ContentHash,
                    SyncPhase = CloudItemSyncStatus.PhaseSynced
                });
            }
        }
        finally
        {
            store.Tombstones.EndBatch();
        }

        foreach (var row in leftover)
            store.Upsert(row);
        DropListingCacheKids(store, droppedIds);
    }

    private static void DropListingCacheKids(JsonSyncMetadataStore store, IEnumerable<Guid> remoteIds)
    {
        var ids = remoteIds.Where(id => id != Guid.Empty).ToList();
        if (ids.Count == 0) return;
        new CloudListingDiskCache(Path.Combine(store.DirectoryPath, "cloud-listing-cache"))
            .RemoveRemoteIds(ids);
    }

    private static bool IsLocalDirty(
        SyncMappingInfo mapping,
        SyncItemMeta meta,
        Func<string, string, string> toFull)
    {
        if (meta.IsFolder) return false;
        var full = toFull(mapping.LocalRootPath, meta.RelativePath);
        if (!File.Exists(full)) return false;
        if (new FileInfo(full).Length != meta.SizeBytes)
            return true;
        // Last-sync SizeBytes stays the prune baseline. Same-size local edits must
        // still skip prune when the last-sync hash no longer matches disk.
        if (string.IsNullOrEmpty(meta.ContentHash))
            return false;
        try
        {
            var hashed = ContentHashUtil.TrySha256HexFile(full);
            return hashed != null && ContentHashUtil.IsLocalContentChanged(meta.ContentHash, hashed);
        }
        catch (Exception ex) when (SyncLockedFile.IsLocked(ex))
        {
            return true;
        }
    }
}

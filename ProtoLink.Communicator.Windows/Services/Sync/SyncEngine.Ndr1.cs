using System.IO;
using ProtoLink.Communicator.Windows.Services.Cloud;

namespace ProtoLink.Communicator.Windows.Services.Sync;

public sealed partial class SyncEngine
{
    private CloudListingDiskCache ListingCache =>
        new(Path.Combine(_store.DirectoryPath, "cloud-listing-cache"));

    /// <summary>
    /// Previously landed bind whose local path is gone while the mapping root stays.
    /// Transferring / never-landed stays first-materialize (AT-NDR1-3).
    /// </summary>
    private static bool IsLandedMissingLocal(SyncMappingInfo mapping, SyncItemMeta meta)
    {
        if (meta.RemoteId == Guid.Empty) return false;
        if (CloudItemSyncStatus.IsAwaitingLocalBytes(meta.SyncPhase)) return false;
        var full = ToFull(mapping.LocalRootPath, meta.RelativePath);
        if (meta.IsFolder)
            return !Directory.Exists(full);
        if (File.Exists(full))
            return false;
        // Walk listing / first-materialize can bind a never-landed CloudFile with empty
        // hash and empty (legacy Synced) phase. That is not a previously landed delete.
        return !string.IsNullOrEmpty(meta.ContentHash);
    }

    private bool IsDurableTombstoned(SyncMappingInfo mapping, string? relativePath, Guid remoteId)
    {
        if (_store.Tombstones.Contains(mapping.Id, relativePath, remoteId))
            return true;
        return _store.Tombstones.IsUnderTombstone(mapping.Id, relativePath);
    }

    private bool AllowsStillVisibleRematerialize(SyncMappingInfo mapping, string? relativePath, Guid remoteId) =>
        _store.Tombstones.IsHideTombstone(mapping.Id, relativePath, remoteId);

    private bool BlocksMappedMaterialize(SyncMappingInfo mapping, string? relativePath, Guid remoteId, string full)
    {
        if (DeletedLocalMirrorTombstones.IsUnderTombstone(full))
            return true;
        return IsDurableTombstoned(mapping, relativePath, remoteId);
    }

    /// <summary>
    /// Cloud listing still has the kid and a previously landed local is gone —
    /// leave the path missing so ApplyLocal can record NDR1. Listing-omit +
    /// stillVisible rematerialize stays MHC.
    /// </summary>
    private bool ShouldSkipLandedMissingRematerialize(
        SyncMappingInfo mapping,
        SyncItemMeta meta,
        bool listingStillHasKid)
    {
        if (IsDurableTombstoned(mapping, meta.RelativePath, meta.RemoteId))
            return true;
        return listingStillHasKid && IsLandedMissingLocal(mapping, meta);
    }

    private void PersistNdr1DeleteThenDropBind(
        SyncMappingInfo mapping,
        SyncItemMeta meta,
        bool dropDescendants)
    {
        var relativePath = meta.RelativePath ?? "";
        _store.Tombstones.PersistDelete(mapping.Id, relativePath, meta.RemoteId, meta.IsFolder);
        var ids = new List<Guid>();
        if (meta.RemoteId != Guid.Empty)
            ids.Add(meta.RemoteId);

        if (dropDescendants && meta.IsFolder)
        {
            var prefix = SyncPathUtil.Normalize(relativePath).TrimEnd('/');
            foreach (var row in _store.GetAll(mapping.Id))
            {
                var path = SyncPathUtil.Normalize(row.RelativePath ?? "");
                if (path == prefix || (!string.IsNullOrEmpty(prefix)
                    && path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)))
                {
                    _store.Tombstones.PersistDelete(mapping.Id, path, row.RemoteId, row.IsFolder);
                    if (row.RemoteId != Guid.Empty)
                        ids.Add(row.RemoteId);
                    _store.Delete(mapping.Id, path);
                }
            }
        }
        else
        {
            _store.Delete(mapping.Id, relativePath);
        }

        if (ids.Count > 0)
            ListingCache.RemoveRemoteIds(ids);
        DeletedLocalMirrorTombstones.Remember(ToFull(mapping.LocalRootPath, relativePath));
    }

    /// <summary>
    /// SYN1: after the local DB records a local delete, Cloud-follow before metadata.
    /// Mapped rename pairing and SLK1 accidental dest stay. Missing mapped path soft-fails.
    /// </summary>
    private async Task FollowLocalDeletesToRemoteAsync(SyncMappingInfo mapping, CancellationToken ct)
    {
        if (!Directory.Exists(mapping.LocalRootPath))
        {
            SyncMissingLocalPath.Log("FollowLocalDeletesToRemote", "", mapping.LocalRootPath);
            return;
        }

        List<FsEntry> snap;
        try
        {
            snap = SnapshotMappedFs(mapping.LocalRootPath, computeContentHashes: false);
        }
        catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex)
                                   || ex is IOException or UnauthorizedAccessException)
        {
            SyncMissingLocalPath.Log("FollowLocalDeletesToRemote", "", mapping.LocalRootPath, ex);
            return;
        }

        var meta = _store.GetAll(mapping.Id);
        IReadOnlyList<LocalChange> changes = _localClassifier.Classify(snap, meta);
        var alreadyDeleted = new HashSet<Guid>();
        foreach (var rm in changes.OfType<LocalChange.Removed>()
                     .OrderByDescending(x => x.Meta.RelativePath.Count(c => c == '/')))
        {
            ct.ThrowIfCancellationRequested();
            if (CloudItemSyncStatus.IsAwaitingLocalBytes(rm.Meta.SyncPhase))
                continue;
            if (rm.Meta.RemoteId == Guid.Empty)
            {
                _store.Delete(mapping.Id, rm.Meta.RelativePath ?? "");
                continue;
            }

            if (_store.GetAll(mapping.Id).Any(row =>
                    row.RemoteId == rm.Meta.RemoteId
                    && SyncPathUtil.Normalize(row.RelativePath)
                        != SyncPathUtil.Normalize(rm.Meta.RelativePath ?? "")
                    && LocalPathExists(mapping, row.RelativePath, row.IsFolder)))
            {
                _store.Delete(mapping.Id, rm.Meta.RelativePath ?? "");
                continue;
            }

            if (AgentsRoleQueuePaths.LocalSiblingQueueLeafExists(
                    mapping.LocalRootPath, rm.Meta.RelativePath ?? ""))
            {
                _store.Delete(mapping.Id, rm.Meta.RelativePath ?? "");
                continue;
            }

            if (HasSamePassRenameDest(changes, rm))
                continue;

            if (!(IsLandedMissingLocal(mapping, rm.Meta)
                  || IsDurableTombstoned(mapping, rm.Meta.RelativePath, rm.Meta.RemoteId)))
                continue;
            // Never-landed Cloud folders can be bound by a cancelled walk. Those are
            // first-materialize, not a recorded local delete (SRC1 / LFB1).
            if (rm.Meta.IsFolder
                && rm.Meta.LocalUpdateTime == null
                && _store.GetLastSyncUtc(mapping.Id) == null
                && !IsDurableTombstoned(mapping, rm.Meta.RelativePath, rm.Meta.RemoteId))
                continue;

            PersistNdr1DeleteThenDropBind(mapping, rm.Meta, dropDescendants: rm.Meta.IsFolder);
            if (!alreadyDeleted.Add(rm.Meta.RemoteId))
                continue;

            try
            {
                if (rm.Meta.IsFolder)
                {
                    var cascadeDeleted = new HashSet<Guid> { rm.Meta.RemoteId };
                    await CloudFolderDelete.DeleteSingleRootAsync(
                        rm.Meta.RemoteId,
                        id => _api.DeleteEntityAsync(id),
                        cascadeDeleted).ConfigureAwait(false);
                }
                else
                {
                    await _api.DeleteEntityAsync(rm.Meta.RemoteId).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (!CloudFolderSynchronizer.IsAuthFailure(ex))
            {
                System.Diagnostics.Debug.WriteLine(
                    $"SYN1 local-delete Cloud follow soft-fail: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private bool HasSamePassRenameDest(IReadOnlyList<LocalChange> changes, LocalChange.Removed removed)
    {
        foreach (var added in changes.OfType<LocalChange.Added>())
        {
            if (added.Entry.IsFolder != removed.Meta.IsFolder) continue;
            if (added.Entry.SizeBytes != removed.Meta.SizeBytes) continue;
            return true;
        }

        return false;
    }
}

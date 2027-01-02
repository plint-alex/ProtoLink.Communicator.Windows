using System.IO;

namespace ProtoLink.Communicator.Windows.Services.Sync;

public sealed partial class SyncEngine
{
    /// <summary>
    /// AutoPush LastSync on a warm mapped root used to skip the Cloud walk, so Cloud-only
    /// kids never landed and LastSync still stamped. Small maps walk and materialize Adds,
    /// then rematerialize Cloud-listed missing locals. Large maps only rematerialize
    /// awaiting-local-bytes rows so the 60s budget holds.
    /// Walk/list failure soft-continues into ApplyLocal (NFR-SYNC-1 adjacent).
    /// </summary>
    private async Task<(List<RemoteLocated> Located, int Applied)> MaterializeMappedCloudKidsForAutoPushAsync(
        SyncMappingInfo mapping,
        Dictionary<string, SyncMappingInfo> mappingsById,
        HashSet<string> dirty,
        CancellationToken ct)
    {
        await MaterializeTransferringFilesAsync(mapping, ct).ConfigureAwait(false);

        var boundCount = _store.GetAll(mapping.Id).Count(m => m.RemoteId != Guid.Empty);
        if (boundCount > SyncMappedHidePrune.AutoPushMaxBoundItems)
            return (new List<RemoteLocated>(), 0);

        var remoteLocated = new List<RemoteLocated>();
        try
        {
            await WalkRemoteAsync(mapping.CloudFolderId, mapping.Id, "", remoteLocated, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "AutoPush.WalkRemote",
                mapping.LocalRootPath,
                mapping.CloudFolderId.ToString("D"),
                ex.Message);
            return (remoteLocated, 0);
        }

        var applied = await ApplyRemotePhaseAsync(
                mapping, mappingsById, remoteLocated, dirty, ct, autoPushMaterializeOnly: true)
            .ConfigureAwait(false);
        await MaterializeTransferringFilesAsync(mapping, ct).ConfigureAwait(false);
        return (remoteLocated, applied);
    }

    /// <summary>
    /// Small mapped roots must first-materialize Cloud-only kids even when a sibling
    /// large-map walk holds Sync. Rematerialize of bound missing locals is not enough:
    /// a newly planted Cloud kid has no meta row yet.
    /// </summary>
    private async Task MaterializeSmallMapsCloudKidsAsync(CancellationToken ct)
    {
        var mappings = _reconcileMappings;
        if (mappings == null || mappings.Count == 0)
            return;

        var byId = mappings.ToDictionary(m => m.Id);
        foreach (var mapping in mappings)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(mapping.LocalRootPath))
            {
                SyncMissingLocalPath.Log("MaterializeSmallMaps", "", mapping.LocalRootPath);
                continue;
            }

            var boundCount = _store.GetAll(mapping.Id).Count(m => m.RemoteId != Guid.Empty);
            if (boundCount > SyncMappedHidePrune.AutoPushMaxBoundItems)
                continue;

            var dirty = new HashSet<string>(StringComparer.Ordinal);
            await MaterializeMappedCloudKidsForAutoPushAsync(mapping, byId, dirty, ct)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Bound Cloud-visible kids whose local bytes are gone rematerialize even when a
    /// sibling large-map walk holds the Sync lane. Failed unrestorable rows stay on
    /// the owning root pass so Protolink.ru listing cannot getFile-storm them.
    /// </summary>
    private async Task RematerializeSmallMapsMissingLocalsAsync(
        IReadOnlyList<SyncMappingInfo> mappings,
        CancellationToken ct)
    {
        foreach (var mapping in mappings)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(mapping.LocalRootPath))
            {
                SyncMissingLocalPath.Log("RematerializeSmallMaps", "", mapping.LocalRootPath);
                continue;
            }

            var bound = _store.GetAll(mapping.Id).Where(m => m.RemoteId != Guid.Empty).ToList();
            if (bound.Count > SyncMappedHidePrune.AutoPushMaxBoundItems)
                continue;

            var missing = new List<SyncItemMeta>();
            foreach (var row in bound)
            {
                if (string.Equals(row.SyncPhase, CloudItemSyncStatus.PhaseFailed, StringComparison.OrdinalIgnoreCase))
                    continue;
                var full = ToFull(mapping.LocalRootPath, row.RelativePath);
                var gone = row.IsFolder ? !Directory.Exists(full) : !File.Exists(full);
                if (!gone) continue;
                if (IsDurableTombstoned(mapping, row.RelativePath, row.RemoteId)
                    && !AllowsStillVisibleRematerialize(mapping, row.RelativePath, row.RemoteId))
                    continue;
                if (IsLandedMissingLocal(mapping, row))
                    continue;
                missing.Add(row);
            }

            if (missing.Count == 0)
                continue;

            HashSet<Guid> visible;
            try
            {
                visible = await SyncMappedVisibleConfirm.LoadVisibleIdsAsync(
                    _api, missing.Select(m => m.RemoteId), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "RematerializeSmallMaps.VisibleConfirm",
                    mapping.LocalRootPath,
                    mapping.CloudFolderId.ToString("D"),
                    ex.Message);
                continue;
            }

            var dirty = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in missing)
            {
                if (!visible.Contains(row.RemoteId))
                    continue;
                await RematerializeMappedLocalAsync(mapping, row, dirty, ct, downloadBytes: true)
                    .ConfigureAwait(false);
            }

            await MaterializeTransferringFilesAsync(mapping, ct).ConfigureAwait(false);
        }
    }

    private async Task<bool> CloudStillVisibleAsync(Guid remoteId, CancellationToken ct)
    {
        if (remoteId == Guid.Empty)
            return false;
        try
        {
            var visible = await SyncMappedVisibleConfirm.LoadVisibleIdsAsync(_api, new[] { remoteId }, ct)
                .ConfigureAwait(false);
            return visible.Contains(remoteId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "ApplyLocalPhase.VisibleConfirm",
                remoteId.ToString("D"),
                remoteId.ToString("D"),
                ex.Message);
            // Fail closed: do not DeleteEntity when visibility cannot be confirmed.
            return true;
        }
    }
}

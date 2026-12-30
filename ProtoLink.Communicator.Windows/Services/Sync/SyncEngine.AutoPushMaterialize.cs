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
    private async Task MaterializeMappedCloudKidsForAutoPushAsync(
        SyncMappingInfo mapping,
        Dictionary<string, SyncMappingInfo> mappingsById,
        HashSet<string> dirty,
        CancellationToken ct)
    {
        await MaterializeTransferringFilesAsync(mapping, ct).ConfigureAwait(false);

        var boundCount = _store.GetAll(mapping.Id).Count(m => m.RemoteId != Guid.Empty);
        if (boundCount > SyncMappedHidePrune.AutoPushMaxBoundItems)
            return;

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
            return;
        }

        await ApplyRemotePhaseAsync(
                mapping, mappingsById, remoteLocated, dirty, ct, autoPushMaterializeOnly: true)
            .ConfigureAwait(false);
        await MaterializeTransferringFilesAsync(mapping, ct).ConfigureAwait(false);
    }
}

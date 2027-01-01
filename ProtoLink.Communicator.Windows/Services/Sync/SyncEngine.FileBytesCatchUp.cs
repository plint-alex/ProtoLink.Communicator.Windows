using System.IO;
using ProtoLink.Communicator.Windows.Services;

namespace ProtoLink.Communicator.Windows.Services.Sync;

public sealed partial class SyncEngine
{
    /// <summary>
    /// Live 1.2.121: FileBytes resume skipped leftover bind, then FileBytes walked for
    /// minutes. New roles progress evidence stayed empty RemoteId, and a sibling UT1
    /// todo→done never reparented while PLRU held Sync. After FileBytes starts, bind
    /// leftover queue-task trees and heal sibling queue-moves. Native AddFile stays deferred.
    /// MSC3: sibling User_Test_1 unbound first-upload must run while leftover FileBytes continues.
    /// </summary>
    private async Task CatchUpLargeMapLeftoverAndQueueMovesAsync(
        SyncMappingInfo mapping,
        HashSet<string> dirty,
        CancellationToken ct)
    {
        if (_store.GetAll(mapping.Id).Count <= SyncMappedHidePrune.AutoPushMaxBoundItems)
            return;

        if (_reconcileMappings != null)
        {
            await HealAllMappedQueueMovesAsync(_reconcileMappings, ct).ConfigureAwait(false);
            foreach (var sibling in _reconcileMappings)
            {
                ct.ThrowIfCancellationRequested();
                if (string.Equals(sibling.Id, mapping.Id, StringComparison.Ordinal))
                    continue;
                // MSC3: sibling unbound first-upload must not wait for leftover FileBytes
                // to finish. Sibling full FileBytes walk still waits (ReconcileAll defer).
                if (!Directory.Exists(sibling.LocalRootPath))
                {
                    SyncMissingLocalPath.Log("FileBytesCatchUp", "", sibling.LocalRootPath);
                    continue;
                }

                var boundCount = _store.GetAll(sibling.Id).Count(m => m.RemoteId != Guid.Empty);
                if (boundCount > SyncMappedHidePrune.AutoPushMaxBoundItems)
                    continue;

                var siblingDirty = new HashSet<string>(StringComparer.Ordinal);
                var siblingRemote = new List<RemoteLocated>();
                ReconstructRemoteFromStore(sibling, siblingRemote);
                await BindActivityMappingAsync(
                        sibling,
                        async () =>
                        {
                            await ApplyLocalUntilSettledAsync(
                                    sibling,
                                    siblingDirty,
                                    skipSizeUpdates: true,
                                    siblingRemote,
                                    ct)
                                .ConfigureAwait(false);
                            await StampLastSyncIfSettledAsync(sibling, ct).ConfigureAwait(false);
                        })
                    .ConfigureAwait(false);
            }
        }

        if (!HasUnboundQueueTaskWork(mapping))
            return;

        try
        {
            await BindUnboundMappedQueueLeftoversAsync(
                    mapping, dirty, ct, deferBuildOutputUpload: true)
                .ConfigureAwait(false);
            _store.FlushBatchCheckpoint();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (!CloudFolderSynchronizer.IsAuthFailure(ex))
        {
            System.Diagnostics.Debug.WriteLine(
                $"MSC3 FileBytes leftover catch-up soft-fail: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private bool HasUnboundQueueTaskWork(SyncMappingInfo mapping) =>
        _store.GetAll(mapping.Id).Any(row =>
            row.RemoteId == Guid.Empty
            && AgentsRoleQueuePaths.IsQueueTaskWork(row.RelativePath ?? "")
            && !AgentsRoleQueuePaths.IsDeferredLeftoverBuildOutput(row.RelativePath ?? ""));
}

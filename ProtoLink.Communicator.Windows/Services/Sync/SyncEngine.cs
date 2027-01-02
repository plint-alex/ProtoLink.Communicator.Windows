using System.IO;
using System.Net.Http;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;

namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>3-way reconcile: FS ↔ metadata store ↔ remote. Cloud-first materialize; mirrors Android SyncEngine.</summary>
public sealed partial class SyncEngine
{
    private readonly JsonSyncMetadataStore _store;
    private readonly CloudApiService _api;
    private readonly LocalChangeClassifier _localClassifier = new();
    private readonly RemoteChangeClassifier _remoteClassifier = new();

    /// <summary>LFB1: default bytes-on. When false, step 5 (compare/getFile/upload) is skipped.</summary>
    internal bool FileBytesEnabled { get; set; } = true;

    /// <summary>LFB1: UI refresh after local-store and after cloud-meta, before the next root.</summary>
    internal Func<SyncMappingInfo, MappedSyncPipelineStep, Task>? OnRootPipelineStepAsync { get; set; }

    /// <summary>LFB1 AT-LFB1-7: live folder / step / file-direction status.</summary>
    internal Action<MappedSyncLiveStatus>? OnLiveStatus { get; set; }

    private SyncMappingInfo? _activityMapping;
    private MappedSyncPipelineStep _activityStep;
    private IReadOnlyList<SyncMappingInfo>? _reconcileMappings;
    private readonly MappedSyncLiveStatusStore _liveStatusStore;

    public SyncEngine(JsonSyncMetadataStore store, CloudApiService api)
    {
        _store = store;
        _api = api;
        _liveStatusStore = new MappedSyncLiveStatusStore(store.DirectoryPath);
        _resumeStore = new MappedSyncResumeCursorStore(store.DirectoryPath);
    }

    public Task ReconcileAllAsync(
        IReadOnlyList<SyncMappingInfo> mappings,
        CancellationToken ct = default) =>
        RunWithLockedIoHooksAsync(() =>
            _store.RunInBatchAsync(() => ReconcileAllCoreAsync(mappings, ct)));

    /// <summary>
    /// AT-MHC: prune hidden mapped CloudFiles by GetEntities-by-id before leftover sibling Push.
    /// This pass does not stamp LastSync. AutoPush uses <paramref name="maxBoundItems"/> so a
    /// 20k-row Protolink.ru by-id confirm cannot consume the 60s upload budget.
    /// </summary>
    public async Task PruneHiddenMappedCloudFilesAsync(
        IReadOnlyList<SyncMappingInfo> mappings,
        CancellationToken ct = default,
        int? maxBoundItems = null)
    {
        foreach (var mapping in mappings)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(mapping.LocalRootPath)) continue;
            if (maxBoundItems is int max && _store.GetAll(mapping.Id).Count > max)
                continue;
            await SyncMappedHidePrune.PruneHiddenMappedByIdAsync(
                _store, _api, mapping, ToFull, ct).ConfigureAwait(false);
        }
    }

    private async Task ReconcileAllCoreAsync(
        IReadOnlyList<SyncMappingInfo> mappings,
        CancellationToken ct)
    {
        var byId = mappings.ToDictionary(m => m.Id);
        // LFB1: one root at a time — local store → UI → cloud meta → UI → file bytes.
        // Cite CLOSED CMS1/SMP1: cloud meta still materializes missing remote kids before bytes.
        var anyRootCompleted = false;
        Exception? lastRootError = null;
        _reconcileMappings = mappings;
        try
        {
        // LFB1: first root must emit local status before any all-maps queue-move
        // heal or rematerialize. Installed 1.2.102 cold start ran HealAll on
        // Protolink.ru (~2891 Agents queue folders) first, so status stayed
        // generic Syncing…, Sync log stayed empty, and metadata LastWrite froze.
        // Per-root HealMappedQueueMoves still runs after that root's local status.
        // Mid-walk drain still rematerializes small maps while a large sibling walk holds Sync.
        foreach (var mapping in OrderMappingsUnfinishedFirst(mappings))
        {
            ct.ThrowIfCancellationRequested();
            if (ShouldDeferSiblingWhileFileBytesUnfinished(mapping, mappings))
                continue;
            try
            {
                await ReconcileOneRootAsync(mapping, byId, ct);
                anyRootCompleted = true;
            }
            catch (OperationCanceledException)
            {
                FlushResumeCursor();
                throw;
            }
            catch (Exception ex) when (CloudFolderSynchronizer.IsAuthFailure(ex))
            {
                FlushResumeCursor();
                throw;
            }
            catch (Exception ex)
            {
                // Installed 1.2.99: a Protolink.ru timeout aborted the pass, LastSync stayed
                // frozen, and the next interval restarted User_Test_1. Keep sibling roots.
                lastRootError = ex;
                System.Diagnostics.Debug.WriteLine(
                    $"LFB1 root soft-fail {MappedSyncStatusFormat.FolderLabel(mapping)}: {ex.GetType().Name}: {ex.Message}");
                FlushResumeCursor();
                await StampLastSyncAfterPipelineAsync(mapping, ct).ConfigureAwait(false);
                _store.FlushBatchCheckpoint();
            }
        }
        }
        finally
        {
            _reconcileMappings = null;
        }

        _activityMapping = null;
        _activityStep = default;
        if (!anyRootCompleted && lastRootError != null)
            throw lastRootError;
    }

    private async Task ReconcileOneRootAsync(
        SyncMappingInfo mapping,
        Dictionary<string, SyncMappingInfo> byId,
        CancellationToken ct)
    {
        _activityMapping = mapping;
        _deferredLocked.Clear();
        BeginRootCursor(mapping);
        try
        {
        // Emit local status before disk inventory so live UI/log leave generic Syncing….
        // SRC1 resume must still inventory: live 1.2.114 skipped inventory on unfinished
        // CloudMeta, so a roles progress leaf that moved todo→progress never entered meta.
        // Resume CloudMeta still inventories (MSC3) so queue-move leaves enter meta.
        // That inventory is local status. CloudMeta LastWrite follows the later walk.
        await NotifyRootPipelineStepAsync(mapping, MappedSyncPipelineStep.LocalStore);
        if (ResumeSkipsLocalInventory())
            EmitWalkFolder(_activeCursor?.RelativePath);

        InventoryLocalIntoStore(mapping);
        _store.FlushBatchCheckpoint();
        if (!ResumeSkipsLocalInventory())
            SetCursorStep(MappedSyncPipelineStep.CloudMeta, relativePath: "");
        // MSC3 live PLRU: AgentTeam queue moves must reparent before the Cloud walk.
        // Walk of Protolink.ru can outlive the tester wait / AutoPush budget, which
        // left bound meta on the old queue while dest inventory stayed unbound.
        var queueMoveDirty = new HashSet<string>(StringComparer.Ordinal);
        await HealMappedQueueMovesAsync(mapping, queueMoveDirty, ct);
        // SYN1: after local scan + queue-move pairing, Cloud-follow recorded local
        // deletes before metadata / FileBytes of a from-start pass. SRC1 FileBytes
        // resume does not rewind to a from-start local-delete walk.
        if (!ResumeSkipsCloudWalk())
            await FollowLocalDeletesToRemoteAsync(mapping, ct).ConfigureAwait(false);

        var meta = _store.GetAll(mapping.Id);
        // Empty / folders-only / near-empty file inventory → seed remote inventory (no getFile).
        if (SyncMetaInventoryHeal.NeedsRemoteBootstrap(meta, mapping.LocalRootPath))
            await SeedInventoryFromRemoteAsync(mapping, ct);

        var remoteLocated = new List<RemoteLocated>();
        var largeMap = _store.GetAll(mapping.Id).Count > SyncMappedHidePrune.AutoPushMaxBoundItems;
        // Live first materialize: a Cloud-only kid planted while Protolink.ru holds Sync
        // has no meta row, so missing-local rematerialize cannot see it. Walk small maps
        // before this root's Cloud listing when this root is the large map.
        // SRC1: sibling Cloud-kid first-materialize waits until unfinished FileBytes finishes.
        if (largeMap && !AnyFileBytesUnfinished(_reconcileMappings))
            await MaterializeSmallMapsCloudKidsAsync(ct).ConfigureAwait(false);

        // Live 1.2.116: leftover ApplyLocal waited behind by-id hide prune of every
        // bound Protolink.ru row not listed at the map root (~27k). Status stayed
        // cloud meta on leftover live-verify/bin native; nested evidence stayed empty
        // RemoteId. Upload leftover after heal, before that prune. Small maps stay
        // walk-then-ApplyLocal. LastSync still refuses unbound files.
        // Live 1.2.118: full leftover ApplyLocal re-snapshotted ~22k files and leftover
        // native AddFile kept LocalStore on the last snapshot folder. Live 1.2.119:
        // CloudMeta resume skipped leftover before WalkRemote, so nested evidence
        // stayed empty RemoteId until FileBytes. Bind leftover queue-task trees only,
        // including CloudMeta resume, and defer bin/obj/native AddFile to FileBytes.
        // Live 1.2.120: after FileBytes restart, leftover bind re-snapshotted leftover
        // native local and never resumed FileBytes. FileBytes resume skips that bind
        // before FileBytes starts; leftover queue-task bind runs after FileBytes starts.
        // Leftover native AddFile stays deferred so native upload cannot stall FileBytes.
        if (FileBytesEnabled && largeMap && !ResumeSkipsCloudWalk())
        {
            var leftoverDirty = new HashSet<string>(StringComparer.Ordinal);
            await BindUnboundMappedQueueLeftoversAsync(
                    mapping, leftoverDirty, ct, deferBuildOutputUpload: true)
                .ConfigureAwait(false);
            _store.FlushBatchCheckpoint();
        }

        // AT-MHC: small maps by-id prune after local status, before walk/upload.
        // Large maps skip this pre-walk confirm of ~27k rows; after-walk omitted
        // listing prune still runs. Do not wait on sibling all-maps by-id prune.
        if (!largeMap)
        {
            try
            {
                await SyncMappedHidePrune.PruneHiddenMappedByIdAsync(
                    _store, _api, mapping, ToFull, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (!CloudFolderSynchronizer.IsAuthFailure(ex))
            {
                System.Diagnostics.Debug.WriteLine(
                    $"LFB1 hide-prune soft-fail: {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (!ResumeSkipsCloudWalk())
        {
            SetCursorStep(MappedSyncPipelineStep.CloudMeta, _activeCursor?.RelativePath ?? "");
            await WalkRemoteAsync(mapping.CloudFolderId, mapping.Id, "", remoteLocated, ct);
            await SyncMappedHidePrune.PruneOmittedHiddenAfterWalkAsync(
                _store, _api, mapping, remoteLocated, ToFull, ct);
            await EnrichRemoteSizesAsync(remoteLocated, ct);

            var dirtyAfterWalk = new HashSet<string>(StringComparer.Ordinal);
            // Cloud materialize of missing remote children before bytes (1.0.71 / CMS1).
            await ApplyRemotePhaseAsync(mapping, byId, remoteLocated, dirtyAfterWalk, ct);
            if (_store.GetAll(mapping.Id).Count > SyncMappedHidePrune.AutoPushMaxBoundItems)
            {
                await BindLeftoverQueueTaskFilesAsync(
                        mapping,
                        dirtyAfterWalk,
                        new Dictionary<Guid, List<RemoteEntryInfo>>(),
                        ct)
                    .ConfigureAwait(false);
            }

            _store.FlushBatchCheckpoint();
            await NotifyRootPipelineStepAsync(mapping, MappedSyncPipelineStep.CloudMeta);
            SetCursorStep(MappedSyncPipelineStep.FileBytes, relativePath: "", item: "");
        }
        else
        {
            ReconstructRemoteFromStore(mapping, remoteLocated);
        }

        var dirty = new HashSet<string>(StringComparer.Ordinal);
        if (FileBytesEnabled)
        {
            var fileBytesPath = ResumeSkipsCloudWalk()
                ? (_activeCursor?.RelativePath ?? "")
                : "";
            await NotifyRootPipelineStepAsync(
                    mapping, MappedSyncPipelineStep.FileBytes, fileBytesPath)
                .ConfigureAwait(false);
            if (ResumeSkipsCloudWalk())
                EmitWalkFolder(_activeCursor?.RelativePath);
            // MSC3: FileBytes resume skips leftover bind before FileBytes (SRC1). After
            // nested FileBytes starts, bind leftover queue-task evidence, heal sibling
            // queue-moves, and first-upload sibling unbound files while FileBytes
            // continues. Sibling full FileBytes walk waits until that unfinished
            // FileBytes root finishes.
            await CatchUpLargeMapLeftoverAndQueueMovesAsync(mapping, dirty, ct)
                .ConfigureAwait(false);

            // Hash-compare / download / upload after this root's meta is navigable.
            await ApplyComparePhaseAsync(mapping, remoteLocated, dirty, ct);
            await MaterializeTransferringFilesAsync(mapping, ct);
            var remoteForMapping = remoteLocated.Where(x => x.MappingId == mapping.Id).ToList();
            // MSC3: ordinary Sync still uploads every mapped path including Agents queues.
            await ApplyLocalUntilSettledAsync(
                mapping,
                dirty,
                skipSizeUpdates: true,
                remoteForMapping,
                ct);
        }

        if (_activeCursor != null)
        {
            _activeCursor.Complete = true;
            PersistActiveCursor();
        }

        await StampLastSyncAfterPipelineAsync(mapping, ct).ConfigureAwait(false);
        if (_store.GetLastSyncUtc(mapping.Id) != null)
            CompleteRootCursor(mapping.Id);
        else if (_activeCursor != null)
        {
            _activeCursor.Complete = false;
            PersistActiveCursor();
        }

        _store.FlushBatchCheckpoint();
        }
        catch (OperationCanceledException)
        {
            FlushResumeCursor();
            throw;
        }
    }

    /// <summary>
    /// LFB1 step 1: local disk inventory into the sync-meta store. Does not upload bytes
    /// and does not rewrite last-sync SizeBytes/ContentHash on bound rows — those stay the
    /// Compare/prune baseline until step 5. SYN1 writes LocalUpdateTime from the scan.
    /// New local paths become unbound LocalOnly rows so step 2 can paint them from the store;
    /// ApplyLocal still treats those rows as Adds.
    /// Missing mapped path soft-fails and continues (NFR-SYNC-1).
    /// </summary>
    private void InventoryLocalIntoStore(SyncMappingInfo mapping)
    {
        if (!Directory.Exists(mapping.LocalRootPath))
        {
            SyncMissingLocalPath.Log("InventoryLocalIntoStore", "", mapping.LocalRootPath);
            return;
        }

        List<FsEntry> snap;
        try
        {
            snap = SnapshotMappedFs(
                mapping.LocalRootPath,
                computeContentHashes: false,
                skipRelativePath: ResumeSkipsCloudWalk()
                    ? AgentsRoleQueuePaths.IsDeferredLeftoverBuildOutput
                    : null);
        }
        catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex)
                                   || ex is IOException or UnauthorizedAccessException)
        {
            SyncMissingLocalPath.Log("InventoryLocalIntoStore", "", mapping.LocalRootPath, ex);
            return;
        }

        var onDisk = snap
            .GroupBy(e => SyncPathUtil.Normalize(e.RelativePath), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var existing = _store.GetAll(mapping.Id);
        var byPath = existing
            .GroupBy(e => SyncPathUtil.Normalize(e.RelativePath), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var item in existing)
        {
            if (item.RemoteId != Guid.Empty)
                continue;
            var path = SyncPathUtil.Normalize(item.RelativePath);
            if (!onDisk.ContainsKey(path))
                _store.Delete(mapping.Id, path);
        }

        foreach (var fs in onDisk.Values)
        {
            var path = SyncPathUtil.Normalize(fs.RelativePath);
            var observed = fs.LastWriteUtc ?? DateTime.UtcNow;
            if (byPath.TryGetValue(path, out var boundRow))
            {
                // SYN1: record local changed-at. Last-sync SizeBytes / ContentHash stay Compare baseline.
                if (boundRow.LocalUpdateTime != observed)
                {
                    boundRow.LocalUpdateTime = observed;
                    _store.Upsert(boundRow);
                }

                continue;
            }

            var parentPath = SyncPathUtil.ParentOf(path);
            var parentRemoteId = Guid.Empty;
            if (string.IsNullOrEmpty(parentPath))
                parentRemoteId = mapping.CloudFolderId;
            else if (byPath.TryGetValue(SyncPathUtil.Normalize(parentPath), out var parent)
                     && parent.RemoteId != Guid.Empty)
                parentRemoteId = parent.RemoteId;

            _store.Upsert(new SyncItemMeta
            {
                MappingId = mapping.Id,
                RemoteId = Guid.Empty,
                ParentRemoteId = parentRemoteId,
                RelativePath = path,
                IsFolder = fs.IsFolder,
                SizeBytes = fs.SizeBytes,
                LocalUpdateTime = observed,
                ContentHash = ""
            });
        }
    }

    /// <summary>
    /// LFB1 cold start: emit first-root local status/sidecar/log before same-named heal HTTP.
    /// Installed 1.2.107/1.2.109 stayed generic Syncing… while heal GetEntities ignored the 12s bound.
    /// </summary>
    internal void EmitColdStartLocalStatus(SyncMappingInfo mapping)
    {
        _activityMapping = mapping;
        _activityStep = MappedSyncPipelineStep.LocalStore;
        EmitLive(mapping, MappedSyncPipelineStep.LocalStore, fileName: null, MappedSyncByteDirection.None, relativePath: "");
    }

    private async Task NotifyRootPipelineStepAsync(
        SyncMappingInfo mapping,
        MappedSyncPipelineStep step,
        string? relativePath = null)
    {
        _activityMapping = mapping;
        _activityStep = step;
        EmitLive(
            mapping,
            step,
            fileName: null,
            MappedSyncByteDirection.None,
            relativePath: relativePath ?? "");
        if (OnRootPipelineStepAsync == null)
            return;
        try
        {
            await OnRootPipelineStepAsync(mapping, step).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine(
                $"LFB1 pipeline UI step {step}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void EmitLive(
        SyncMappingInfo mapping,
        MappedSyncPipelineStep step,
        string? fileName,
        MappedSyncByteDirection direction,
        string? relativePath = null)
    {
        var live = new MappedSyncLiveStatus(
            MappedSyncStatusFormat.FolderLabel(mapping),
            step,
            fileName,
            direction,
            MappedSyncStatusFormat.DisplayRelativePath(relativePath));
        PublishLive(live);
    }

    private void PublishLive(MappedSyncLiveStatus live)
    {
        _lastLiveStatus = live;
        _hasLastLiveStatus = true;
        try
        {
            _liveStatusStore.Write(live);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine(
                $"SPS1 live status store: {ex.GetType().Name}: {ex.Message}");
        }

        var cb = OnLiveStatus;
        if (cb == null)
            return;
        try
        {
            cb(live);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine(
                $"LFB1 live status: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void EmitWalkFolder(string? relativePath)
    {
        if (_activityMapping == null)
            return;
        var step = _activityStep == default ? MappedSyncPipelineStep.LocalStore : _activityStep;
        if (step == MappedSyncPipelineStep.FileBytes)
            PersistFileBytesWalkCursor(_activityMapping.Id, relativePath);
        EmitLive(
            _activityMapping,
            step,
            fileName: null,
            MappedSyncByteDirection.None,
            relativePath);
    }

    /// <summary>
    /// Sibling catch-up / small-map work must paint that sibling’s folderName.
    /// Restore the large-map FileBytes activity afterwards so the unfinished
    /// large-map cursor stays on the owning root.
    /// </summary>
    private async Task BindActivityMappingAsync(SyncMappingInfo mapping, Func<Task> work)
    {
        var prevMap = _activityMapping;
        var prevStep = _activityStep;
        _activityMapping = mapping;
        try
        {
            await work().ConfigureAwait(false);
        }
        finally
        {
            _activityMapping = prevMap;
            _activityStep = prevStep;
        }
    }

    private List<FsEntry> SnapshotMappedFs(
        string rootPath,
        bool computeContentHashes = true,
        Func<string, bool>? skipRelativePath = null) =>
        SnapshotFs(rootPath, computeContentHashes, skipRelativePath, EmitWalkFolder);

    private void ReportByteActivity(string? relativePath, MappedSyncByteDirection direction)
    {
        if (_activityMapping == null || _activityStep != MappedSyncPipelineStep.FileBytes)
            return;
        if (string.IsNullOrWhiteSpace(relativePath))
            return;
        MarkItemEntered(_activityMapping.Id, relativePath);
        var fileName = SyncPathUtil.NameOf(relativePath);
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = relativePath.Trim();
        EmitLive(
            _activityMapping,
            MappedSyncPipelineStep.FileBytes,
            fileName,
            direction,
            SyncPathUtil.ParentOf(relativePath));
    }

    /// <summary>
    /// Upload local FS changes vs meta only (no remote walk / download).
    /// Mappings with empty metadata are fully reconciled first (never blind-create remote entities).
    /// Returns number of local structural/content ops applied from pure push passes.
    /// </summary>
    public Task<int> PushLocalChangesAsync(
        IReadOnlyList<SyncMappingInfo> mappings,
        CancellationToken ct = default) =>
        RunWithLockedIoHooksAsync(() => PushLocalChangesBatchedAsync(mappings, ct));

    private async Task<int> PushLocalChangesBatchedAsync(
        IReadOnlyList<SyncMappingInfo> mappings,
        CancellationToken ct)
    {
        var applied = 0;
        var needFull = new List<SyncMappingInfo>();
        var ready = new List<SyncMappingInfo>();
        foreach (var mapping in mappings)
        {
            if (!Directory.Exists(mapping.LocalRootPath)) continue;
            var meta = _store.GetAll(mapping.Id);
            // Empty / folders-only / near-empty file inventory → full reconcile before push.
            if (SyncMetaInventoryHeal.NeedsRemoteBootstrap(meta, mapping.LocalRootPath))
                needFull.Add(mapping);
            else
                ready.Add(mapping);
        }

        if (needFull.Count > 0)
            await ReconcileAllAsync(needFull, ct);

        // AT-MHC: live Win ordinary hide often only sees AutoPush LastSync while PLRU
        // full walk stays unfinished. Prune small maps (User_Test_1) before upload.
        await PruneHiddenMappedCloudFilesAsync(
            ready, ct, SyncMappedHidePrune.AutoPushMaxBoundItems).ConfigureAwait(false);

        var byId = mappings.ToDictionary(m => m.Id);
        _reconcileMappings = mappings;
        try
        {
        applied += await HealAllMappedQueueMovesAsync(ready, ct).ConfigureAwait(false);
        if (!AnyFileBytesUnfinished(mappings))
            await RematerializeSmallMapsMissingLocalsAsync(ready, ct).ConfigureAwait(false);
        await _store.RunInBatchAsync(async () =>
        {
            foreach (var mapping in OrderMappingsUnfinishedFirst(ready))
            {
                // MSC3: AutoPush uploads sibling unbound files while leftover FileBytes
                // is unfinished. FileBytes-unfinished roots still run first.
                var started = false;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    started = true;
                    _deferredLocked.Clear();
                    _activityMapping = mapping;
                    _activityStep = MappedSyncPipelineStep.FileBytes;
                    var dirty = new HashSet<string>(StringComparer.Ordinal);
                    // Live UT1 LastSync is often AutoPush while PLRU walk is unfinished.
                    // Cloud-only kids must land here. Cloud-listed missing locals rematerialize
                    // before ApplyLocal so a gone local kid is not DeleteEntity.
                    var (remoteLocated, materialized) = await MaterializeMappedCloudKidsForAutoPushAsync(
                            mapping, byId, dirty, ct)
                        .ConfigureAwait(false);
                    applied += materialized;
                    applied += await HealMappedQueueMovesAsync(mapping, dirty, ct).ConfigureAwait(false);
                    // MSC3: AutoPush uploads every mapped path including Agents queue churn.
                    // Size-only snapshot: hashing ~15k / 1.2GB Protolink.ru files exceeds the 60s
                    // AutoPush budget and used to stamp LastSync while roles files stayed unset.
                    applied += await ApplyLocalUntilSettledAsync(
                        mapping,
                        dirty,
                        skipSizeUpdates: false,
                        remoteInMapping: remoteLocated.Where(x => x.MappingId == mapping.Id).ToList(),
                        ct);
                    await StampLastSyncIfSettledAsync(mapping, ct).ConfigureAwait(false);
                    _store.FlushBatchCheckpoint();
                }
                catch (OperationCanceledException)
                {
                    // Budget/preempt: stamp LastSync only when mapped local paths are settled.
                    // Unset leftover must not look finished (MSC3 AT leftover-after-LastSync).
                    if (started)
                    {
                        await StampLastSyncIfSettledAsync(mapping, ct).ConfigureAwait(false);
                        _store.FlushBatchCheckpoint();
                    }
                    throw;
                }
            }
        });
        }
        finally
        {
            _reconcileMappings = null;
        }
        return applied;
    }

    /// <summary>
    /// Per-item getFile budget. HttpClient.Timeout alone did not abort a live blackholed getFile
    /// (1.0.77 dump: ApplyCompare stuck &gt;35m with Timeout=100s) — link CancelAfter so one hung
    /// download cannot keep the meta batch open past the daily-use LastSync window.
    /// </summary>
    /// <summary>Test hook may shorten; production default 45s.</summary>
    internal static TimeSpan RemoteDownloadBudget { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>Buffer a remote file in memory so the disk write stays short and ungated during transfer.</summary>
    private async Task<byte[]?> DownloadBytesOrNullAsync(
        Guid remoteId,
        CancellationToken ct,
        string? relativePath = null)
    {
        ReportByteActivity(relativePath, MappedSyncByteDirection.Download);
        // CDC1: Delete confirm aborted this id — do not fetch bytes (soft-skip; siblings continue).
        if (CloudTransferAbortGate.IsAborted(remoteId))
            return null;

        using var itemLease = CloudTransferAbortGate.BeginItem(remoteId, ct);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(itemLease.Token);
        timeoutCts.CancelAfter(RemoteDownloadBudget);
        try
        {
            await using var stream = await _api.GetFileStreamOrNotFoundAsync(remoteId, timeoutCts.Token);
            if (stream == null) return null;
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, timeoutCts.Token);
            return ms.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // CDC1 abort mid-download or per-item timeout — soft-fail like null (NFR-SYNC-1 adjacent).
            // Do not let HttpClient TaskCanceledException abort the whole reconcile before LastSync.
            if (CloudTransferAbortGate.IsAborted(remoteId))
                return null;
            SyncRemoteDownload.LogFailed("DownloadBytesOrNullAsync.Timeout", remoteId.ToString("D"), remoteId);
            return null;
        }
    }

    private Task EnrichRemoteSizesAsync(List<RemoteLocated> located, CancellationToken ct)
    {
        // OpenResty serves getFile as chunked (no Content-Length). Header-only probes still
        // open a body stream per file and stalled mapped sync for minutes, so Films never
        // uploaded. Decide uses UpdateTime + ContentHash (unseeded remote hash probe) instead.
        _ = located;
        _ = ct;
        return Task.CompletedTask;
    }

    private async Task ApplyComparePhaseAsync(
        SyncMappingInfo mapping,
        List<RemoteLocated> allRemote,
        HashSet<string> dirty,
        CancellationToken ct)
    {
        // Do not SnapshotFs here — compare hashes per meta row only. A full-tree snapshot
        // (esp. legacy O(dirs×files) folder sizes) starved LastSync on ~10k MyNotesFolder.
        var remoteById = allRemote
            .GroupBy(r => r.Entry.Id)
            .ToDictionary(g => g.Key, g => g.First());

        var fileBytesItemsSeen = 0;
        foreach (var meta in _store.GetAll(mapping.Id))
        {
            ct.ThrowIfCancellationRequested();
            if (fileBytesItemsSeen > 0 && fileBytesItemsSeen % 32 == 0)
            {
                await CatchUpLargeMapLeftoverAndQueueMovesAsync(mapping, dirty, ct)
                    .ConfigureAwait(false);
            }

            if (meta.IsFolder) continue;
            fileBytesItemsSeen++;
            if (!remoteById.TryGetValue(meta.RemoteId, out var located)) continue;
            if (located.MappingId != mapping.Id) continue;
            if (SyncPathUtil.Normalize(located.RelativePath) != SyncPathUtil.Normalize(meta.RelativePath))
                continue;

            var path = SyncPathUtil.Normalize(meta.RelativePath);
            if (ShouldSkipSettledItem(mapping.Id, path))
                continue;
            MarkItemEntered(mapping.Id, path);
            var full = ToFull(mapping.LocalRootPath, meta.RelativePath);
            try
            {
            long? localSize = File.Exists(full) ? new FileInfo(full).Length : null;

            // CMS1 Transferring: bytes not local yet — MaterializeTransferringFilesAsync owns download.
            // Other missing locals (Synced meta) stay for structural Removed / rename.
            if (localSize == null) continue;

            // Empty / tiny stubs: prefer remote when cloud likely has real content.
            if (localSize == 0L || (localSize < 64L && (located.Entry.SizeBytes ?? 0L) > localSize))
            {
                var stubBytes = await DownloadBytesOrNullAsync(meta.RemoteId, ct, meta.RelativePath);
                if (stubBytes is { Length: > 0 })
                {
                    await MappedFolderIoGate.WriteAllBytesAsync(full, stubBytes, ct);
                    meta.SizeBytes = stubBytes.Length;
                    meta.ContentHash = ContentHashUtil.Sha256Hex(stubBytes);
                    meta.RemoteUpdateTime = located.Entry.UpdateTime ?? DateTime.UtcNow;
                    _store.Upsert(meta);
                    dirty.Add(path);
                }
                continue;
            }

            // Size+baseline+listing fast path: avoid SHA-256 of every unchanged MyNotesFolder file
            // before getFile skip (1.0.75 quiet-meta hang class after WalkRemote/DevTools).
            if (ContentHashUtil.CanSkipCompareWithoutHash(
                    localSize.Value,
                    meta.SizeBytes,
                    meta.ContentHash,
                    located.Entry.UpdateTime,
                    meta.RemoteUpdateTime))
                continue;

            string localHash;
            try
            {
                var hashed = ContentHashUtil.TrySha256HexFile(full);
                if (hashed == null)
                {
                    SyncMissingLocalPath.Log("ApplyComparePhase", path, full);
                    continue;
                }
                localHash = hashed;
            }
            catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex))
            {
                SyncMissingLocalPath.Log("ApplyComparePhase", path, full, ex);
                continue;
            }

            // Unchanged local + remote listing not newer → skip getFile (bounded reconcile on
            // large MyNotesFolder trees after autopush preempt). Still download when local
            // diverged from meta or remote UpdateTime is newer — never forge remoteHash.
            if (ContentHashUtil.CanSkipRemoteContentDownload(
                    localHash,
                    meta.ContentHash,
                    located.Entry.UpdateTime,
                    meta.RemoteUpdateTime))
                continue;

            // null = failed/not-found → soft-fail this item; Length==0 is legitimate empty content.
            var remoteBytes = await DownloadBytesOrNullAsync(meta.RemoteId, ct, meta.RelativePath);
            if (remoteBytes == null)
            {
                // Listed CloudFile with no blob (live MSC3 leftover: AddEntity without AddFile).
                // Local bytes are the source of truth — upload, bind hash, keep LastSync honest.
                if (await TryUploadLocalBytesAsync(meta.RemoteId, full, meta.RelativePath, ct))
                {
                    meta.SizeBytes = localSize.Value;
                    meta.ContentHash = localHash;
                    meta.RemoteUpdateTime = DateTime.UtcNow;
                    meta.SyncPhase = CloudItemSyncStatus.PhaseSynced;
                    _store.Upsert(meta);
                    dirty.Add(path);
                }
                else
                    SyncRemoteDownload.LogFailed("ApplyComparePhase", path, meta.RemoteId);
                continue;
            }

            var remoteHash = ContentHashUtil.Sha256Hex(remoteBytes);
            try
            {
                switch (ContentHashUtil.DecideByHash(
                    localHash,
                    remoteHash,
                    meta.ContentHash,
                    located.Entry.UpdateTime,
                    meta.RemoteUpdateTime))
                {
                    case SyncDirectionDecide.Action.Write:
                    {
                        var name = SyncPathUtil.NameOf(meta.RelativePath);
                        var len = new FileInfo(full).Length;
                        ReportByteActivity(meta.RelativePath, MappedSyncByteDirection.Upload);
                        await using var content = await MappedFolderIoGate.OpenUploadStreamAsync(full, ct);
                        await _api.AddFileAsync(meta.RemoteId, name, content, MimeTypes.GetMimeType(name));
                        meta.SizeBytes = len;
                        meta.ContentHash = localHash;
                        // Prefer listing time after upload is unknown; stamp now then next sync verifies.
                        meta.RemoteUpdateTime = DateTime.UtcNow;
                        _store.Upsert(meta);
                        dirty.Add(path);
                        break;
                    }
                    case SyncDirectionDecide.Action.Read:
                    {
                        await MappedFolderIoGate.WriteAllBytesAsync(full, remoteBytes, ct);
                        meta.SizeBytes = remoteBytes.Length;
                        meta.ContentHash = remoteHash;
                        meta.RemoteUpdateTime = located.Entry.UpdateTime ?? DateTime.UtcNow;
                        _store.Upsert(meta);
                        dirty.Add(path);
                        break;
                    }
                    case SyncDirectionDecide.Action.Skip:
                    {
                        meta.ContentHash = localHash;
                        if (located.Entry.UpdateTime is DateTime listed)
                            meta.RemoteUpdateTime = listed;
                        _store.Upsert(meta);
                        break;
                    }
                }
            }
            catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex))
            {
                SyncMissingLocalPath.Log("ApplyComparePhase", path, full, ex);
            }
            }
            catch (Exception ex) when (TrySoftFailMappedByteIo("ApplyComparePhase", path, full, ex))
            {
            }
        }
    }

    /// <summary>
    /// CMS1: rebuild sync-meta folders + file rows from remote listing without getFile.
    /// Missing remote files are upserted as Transferring so Soft Ready can paint names before
    /// bytes; <see cref="MaterializeTransferringFilesAsync"/> downloads afterward.
    /// Progressive checkpoints survive budget cancel.
    /// </summary>
    private async Task SeedInventoryFromRemoteAsync(SyncMappingInfo mapping, CancellationToken ct)
    {
        var located = new List<RemoteLocated>();
        var checkpointCounter = new int[1];
        await WalkRemoteAsync(
            mapping.CloudFolderId,
            mapping.Id,
            "",
            located,
            ct,
            onFolderListed: batch =>
            {
                SeedDiscoveredInventory(mapping, batch);
                // Parallel WalkRemote folders — Interlocked so cancel still sees disk progress.
                if (Interlocked.Increment(ref checkpointCounter[0]) % 8 == 0)
                    _store.FlushBatchCheckpoint();
            });
        // Final inventory persist before Compare/Apply* (or cancel) so disk leaves folders-nearly-only.
        _store.FlushBatchCheckpoint();
        RecomputeFolderSizes(mapping);
        _store.FlushBatchCheckpoint();
    }

    private void SeedDiscoveredInventory(SyncMappingInfo mapping, IReadOnlyList<RemoteLocated> batch)
    {
        var bound = _store.GetAll(mapping.Id);
        foreach (var loc in batch)
        {
            var full = Path.Combine(
                mapping.LocalRootPath,
                loc.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            var boundRow = bound.FirstOrDefault(m =>
                m.RemoteId == loc.Entry.Id
                || string.Equals(
                    SyncPathUtil.Normalize(m.RelativePath),
                    SyncPathUtil.Normalize(loc.RelativePath),
                    StringComparison.OrdinalIgnoreCase));
            if (IsDurableTombstoned(mapping, loc.RelativePath, loc.Entry.Id)
                && !AllowsStillVisibleRematerialize(mapping, loc.RelativePath, loc.Entry.Id))
                continue;
            if (boundRow != null && IsLandedMissingLocal(mapping, boundRow))
                continue;

            if (loc.Entry.IsFolder)
            {
                try { Directory.CreateDirectory(full); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    SyncMissingLocalPath.Log("SeedInventory", loc.RelativePath, full, ex);
                }

                _store.Upsert(new SyncItemMeta
                {
                    MappingId = mapping.Id,
                    RemoteId = loc.Entry.Id,
                    ParentRemoteId = loc.Entry.ParentId,
                    RelativePath = loc.RelativePath,
                    IsFolder = true,
                    SizeBytes = 0,
                    RemoteUpdateTime = loc.Entry.UpdateTime,
                    SyncPhase = CloudItemSyncStatus.PhaseSynced
                });
                continue;
            }

            // CMS1: meta-first — missing locals get Transferring rows (Soft Ready) before getFile.
            if (!File.Exists(full))
            {
                _store.Upsert(new SyncItemMeta
                {
                    MappingId = mapping.Id,
                    RemoteId = loc.Entry.Id,
                    ParentRemoteId = loc.Entry.ParentId,
                    RelativePath = loc.RelativePath,
                    IsFolder = false,
                    SizeBytes = loc.Entry.SizeBytes ?? 0,
                    ContentHash = "",
                    RemoteUpdateTime = loc.Entry.UpdateTime,
                    SyncPhase = CloudItemSyncStatus.PhaseTransferring
                });
                continue;
            }

            long len;
            try { len = new FileInfo(full).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SyncMissingLocalPath.Log("SeedInventory", loc.RelativePath, full, ex);
                continue;
            }

            string? hashed;
            try
            {
                hashed = ContentHashUtil.TrySha256HexFile(full);
            }
            catch (Exception ex) when (TrySoftFailMappedByteIo("SeedInventory", loc.RelativePath, full, ex))
            {
                continue;
            }
            if (hashed == null)
            {
                SyncMissingLocalPath.Log("SeedInventory", loc.RelativePath, full);
                continue;
            }

            _store.Upsert(new SyncItemMeta
            {
                MappingId = mapping.Id,
                RemoteId = loc.Entry.Id,
                ParentRemoteId = loc.Entry.ParentId,
                RelativePath = loc.RelativePath,
                IsFolder = false,
                SizeBytes = len,
                ContentHash = hashed,
                RemoteUpdateTime = loc.Entry.UpdateTime,
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
        }
    }

    private void RecomputeFolderSizes(SyncMappingInfo mapping)
    {
        var snap = SnapshotMappedFs(mapping.LocalRootPath)
            .GroupBy(e => SyncPathUtil.Normalize(e.RelativePath), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var item in _store.GetAll(mapping.Id).Where(i => i.IsFolder))
        {
            if (snap.TryGetValue(SyncPathUtil.Normalize(item.RelativePath), out var fs) && fs.SizeBytes != item.SizeBytes)
            {
                item.SizeBytes = fs.SizeBytes;
                _store.Upsert(item);
            }
        }
    }

    /// <summary>
    /// Large-map leftover bind before the Cloud walk. Queue-task trees only, so
    /// leftover native AddFile cannot stall WalkRemote. FileBytes still uploads
    /// deferred <c>bin/**</c> / <c>obj/**</c> leftovers.
    /// </summary>
    private Task BindUnboundMappedQueueLeftoversAsync(
        SyncMappingInfo mapping,
        HashSet<string> dirty,
        CancellationToken ct,
        bool deferBuildOutputUpload = true) =>
        ApplyLocalUntilSettledAsync(
            mapping,
            dirty,
            skipSizeUpdates: true,
            remoteInMapping: new List<RemoteLocated>(),
            ct,
            leftoverQueueTaskOnly: true,
            deferBuildOutputUpload: deferBuildOutputUpload);

    /// <summary>
    /// SFC1: run <see cref="ApplyLocalPhaseAsync"/> until nested local Adds settle or progress stops
    /// (bounded). Remaining unset paths stay LocalOnly for UAM1/CMS1 honesty — not fake Synced.
    /// </summary>
    private async Task<int> ApplyLocalUntilSettledAsync(
        SyncMappingInfo mapping,
        HashSet<string> dirty,
        bool skipSizeUpdates,
        List<RemoteLocated> remoteInMapping,
        CancellationToken ct,
        bool leftoverQueueTaskOnly = false,
        bool deferBuildOutputUpload = false)
    {
        var totalApplied = 0;
        for (var pass = 0; pass < SyncFolderCompleteSettle.MaxLocalSettlePasses; pass++)
        {
            ct.ThrowIfCancellationRequested();
            var last = await ApplyLocalPhaseAsync(
                mapping,
                dirty,
                skipSizeUpdates,
                remoteInMapping,
                ct,
                leftoverQueueTaskOnly,
                deferBuildOutputUpload);
            totalApplied += last.Applied;
            // Persist leftover uploads so AutoPush budget cancel cannot drop file RemoteIds.
            _store.FlushBatchCheckpoint();
            if (!SyncFolderCompleteSettle.ShouldRunAnotherPass(pass + 1, last))
                break;
        }

        return totalApplied;
    }

    private static string LocalChangePath(LocalChange change) => change switch
    {
        LocalChange.Added added => added.Entry.RelativePath,
        LocalChange.Renamed renamed => renamed.NewRelativePath,
        LocalChange.Removed removed => removed.Meta.RelativePath ?? "",
        LocalChange.Updated updated => updated.Meta.RelativePath ?? "",
        _ => ""
    };

    private async Task<SyncFolderCompleteSettle.PassResult> ApplyLocalPhaseAsync(
        SyncMappingInfo mapping,
        HashSet<string> dirty,
        bool skipSizeUpdates,
        List<RemoteLocated> remoteInMapping,
        CancellationToken ct,
        bool leftoverQueueTaskOnly = false,
        bool deferBuildOutputUpload = false)
    {
        var applied = 0;
        var retriableSkips = 0;
        applied += await HealMappedQueueMovesAsync(mapping, dirty, ct).ConfigureAwait(false);
        // Size/structure snapshot. ApplyCompare owns content hashes on full Sync.
        // AutoPush must not SHA-256 the whole Protolink.ru tree (~71s) inside a 60s budget.
        // Same-size local edits still classify on the next full Sync hash compare.
        // MSC3: snapshot every mapped path (Agents queues included).
        // Live 1.2.123 leftover bind must not walk leftover native; queue-task trees only.
        var snap = leftoverQueueTaskOnly
            ? SnapshotLeftoverQueueTaskFs(mapping.LocalRootPath)
            : SnapshotMappedFs(
                mapping.LocalRootPath,
                computeContentHashes: false);
        var meta = _store.GetAll(mapping.Id);

        IReadOnlyList<LocalChange> changes = _localClassifier.Classify(snap, meta);
        if (leftoverQueueTaskOnly)
        {
            changes = changes
                .Where(c => AgentsRoleQueuePaths.IsQueueTaskWork(LocalChangePath(c))
                            && !AgentsRoleQueuePaths.IsDeferredLeftoverBuildOutput(LocalChangePath(c)))
                .ToList();
        }
        // Cloud can list the same display name twice (or multi-parent graphs); keep newest.
        var remoteByPath = remoteInMapping
            .GroupBy(x => SyncPathUtil.Normalize(x.RelativePath), StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(x => x.Entry.UpdateTime ?? DateTime.MinValue).First(),
                StringComparer.Ordinal);
        // Parent→children cache for match-before-create (push / walk miss / synthetic skip).
        var siblingCache = new Dictionary<Guid, List<RemoteEntryInfo>>();

        foreach (var r in changes.OfType<LocalChange.Renamed>()
                     .OrderBy(x => x.Meta.IsFolder ? 0 : 1)
                     .ThenBy(x => SyncPathUtil.Normalize(x.NewRelativePath).Count(c => c == '/')))
        {
            ct.ThrowIfCancellationRequested();
            var newParentPath = SyncPathUtil.ParentOf(r.NewRelativePath);
            // Missing nested parent meta → skip (do not hoist under map root / flatten-to-root).
            var newParentId = SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
                mapping.CloudFolderId, newParentPath, ResolveParentId(mapping, newParentPath));
            if (newParentId == null)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[Sync] skip rename {r.Meta.RelativePath} → {r.NewRelativePath}: missing parent '{newParentPath}'");
                continue;
            }
            if (newParentId != r.Meta.ParentRemoteId)
            {
                await _api.RemoveParentAsync(r.Meta.RemoteId, r.Meta.ParentRemoteId);
                await _api.AddParentAsync(r.Meta.RemoteId, newParentId.Value);
            }
            if (!string.Equals(SyncPathUtil.NameOf(r.Meta.RelativePath), r.NewName, StringComparison.OrdinalIgnoreCase))
                await _api.AddValueAsync(r.Meta.RemoteId, r.NewName);
            _store.Delete(mapping.Id, r.Meta.RelativePath);
            _store.Upsert(new SyncItemMeta
            {
                MappingId = mapping.Id,
                RemoteId = r.Meta.RemoteId,
                ParentRemoteId = newParentId.Value,
                RelativePath = r.NewRelativePath,
                IsFolder = r.Meta.IsFolder,
                SizeBytes = r.Meta.SizeBytes,
                ContentHash = r.Meta.ContentHash,
                RemoteUpdateTime = r.Meta.RemoteUpdateTime
            });
            if (r.Meta.IsFolder)
                RewriteDescendantMetaPaths(mapping, r.Meta.RelativePath, r.NewRelativePath, dirty);
            dirty.Add(r.NewRelativePath);
            dirty.Add(SyncPathUtil.Normalize(r.Meta.RelativePath));
            applied++;
        }

        // Buffer same-pass Creates → one AddEntities when planting parent+children (listing lag).
        var pendingCreates = new List<PendingLocalCreate>();
        var pendingCreatesByPath = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var pendingCreateIds = new HashSet<Guid>();

        foreach (var a in OrderLocalAddsForSettle(changes.OfType<LocalChange.Added>()))
        {
            ct.ThrowIfCancellationRequested();
            var path = SyncPathUtil.Normalize(a.Entry.RelativePath);
            var addFullProbe = ToFull(mapping.LocalRootPath, a.Entry.RelativePath);
            // AT-MHC-2: leftover disk after mapped CloudFile hide must not AddEntity.
            if (DeletedLocalMirrorTombstones.IsUnderTombstone(addFullProbe)
                || _store.Tombstones.BlocksAddEntity(mapping.Id, a.Entry.RelativePath))
            {
                var hide = _store.Tombstones.IsHideTombstone(mapping.Id, a.Entry.RelativePath, Guid.Empty);
                var noResurrect = string.Equals(
                    _store.Tombstones.KindOf(mapping.Id, a.Entry.RelativePath, Guid.Empty),
                    SyncTombstoneStore.KindNoResurrect,
                    StringComparison.OrdinalIgnoreCase);
                if (hide || noResurrect)
                    continue;
                if (_store.Tombstones.Contains(mapping.Id, a.Entry.RelativePath, Guid.Empty))
                {
                    // User recreate of a recorded delete after Cloud follow: lift and upload.
                    _store.Tombstones.LiftPath(mapping.Id, a.Entry.RelativePath);
                }
                else
                    continue;
            }
            if (deferBuildOutputUpload
                && AgentsRoleQueuePaths.IsDeferredLeftoverBuildOutput(path))
                continue;
            try
            {
                RemoteLocated? existingRemote = null;
                if (remoteByPath.TryGetValue(path, out var byPath))
                    existingRemote = byPath;
                else
                {
                    // Path miss (synthetic skip / push with empty walk): match by name under parent.
                    var parentPathProbe = SyncPathUtil.ParentOf(a.Entry.RelativePath);
                    var parentPathNorm = SyncPathUtil.Normalize(parentPathProbe);
                    var parentResolvedProbe = pendingCreatesByPath.TryGetValue(
                            parentPathNorm, out var pendingParentProbe)
                        ? pendingParentProbe
                        : ResolveParentId(mapping, parentPathProbe);
                    var parentIdProbe = SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
                        mapping.CloudFolderId, parentPathProbe, parentResolvedProbe);
                    if (parentIdProbe == null)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[Sync] skip name-match {path}: missing parent '{parentPathNorm}'");
                        // Fall through without existingRemote — create path will also skip (+retriable).
                    }
                    else
                    {
                    var nameProbe = SyncPathUtil.NameOf(a.Entry.RelativePath);
                    RemoteEntryInfo? byName;
                    bool listingOk;
                    if (pendingCreatesByPath.ContainsKey(parentPathNorm)
                        || pendingCreateIds.Contains(parentIdProbe.Value))
                    {
                        listingOk = true;
                        byName = siblingCache.TryGetValue(parentIdProbe.Value, out var kidsProbe)
                            ? SameNamedCloudSibling.PreferExisting(
                                parentIdProbe.Value, nameProbe, a.Entry.IsFolder, kidsProbe)
                            : null;
                    }
                    else
                    {
                        (byName, listingOk) = await ResolveExistingSiblingAsync(
                            parentIdProbe.Value, nameProbe, a.Entry.IsFolder, remoteInMapping, siblingCache, ct);
                    }
                    if (byName != null)
                    {
                        existingRemote = new RemoteLocated
                        {
                            Entry = byName,
                            MappingId = mapping.Id,
                            RelativePath = path
                        };
                    }
                    else if (!listingOk && remoteInMapping.Count == 0)
                    {
                        // Push with empty walk: cannot prove absence — soft-fail (do not mint sibling).
                        System.Diagnostics.Debug.WriteLine(
                            $"[Sync] skip create {path}: sibling listing failed under {parentIdProbe.Value:D}");
                        retriableSkips++;
                        continue;
                    }
                    }
                }

                if (existingRemote != null
                    && SyncMetaRemoteIdUniqueness.WouldCollapse(
                        _store.GetAll(mapping.Id), mapping.Id, path, existingRemote.Entry.Id)
                    && !TryReleaseGhostRemoteIdConflict(mapping, path, existingRemote.Entry.Id))
                {
                    // PreferExisting/path matched a sibling, but meta already maps that RemoteId
                    // elsewhere — refuse create (null-and-fallthrough minted same-name siblings).
                    // MSR1: ghost meta (local path gone) is released above so adopt can proceed.
                    System.Diagnostics.Debug.WriteLine(
                        $"[Sync] skip adopt+create {path}: RemoteId {existingRemote.Entry.Id:D} already backs another path");
                    continue;
                }

                if (existingRemote != null)
                {
                    var name = SyncPathUtil.NameOf(a.Entry.RelativePath);
                    var full = addFullProbe;
                    if (a.Entry.IsFolder)
                    {
                        _store.Upsert(new SyncItemMeta
                        {
                            MappingId = mapping.Id,
                            RemoteId = existingRemote.Entry.Id,
                            ParentRemoteId = existingRemote.Entry.ParentId,
                            RelativePath = path,
                            IsFolder = true,
                            SizeBytes = a.Entry.SizeBytes,
                            RemoteUpdateTime = existingRemote.Entry.UpdateTime
                        });
                    }
                    else
                    {
                        if (!File.Exists(full))
                        {
                            SyncMissingLocalPath.Log("ApplyLocalPhase.Added", path, full);
                            continue;
                        }
                        var len = new FileInfo(full).Length;
                        // MSC3 leftover: Cloud evidence files can land while AutoPush getFile
                        // (45s/file) starves the 60s budget before RemoteId meta write.
                        // Bind first so leftover clears; bytes follow.
                        BindLocalFileMeta(
                            mapping, path, existingRemote.Entry.Id, existingRemote.Entry.ParentId,
                            full, len, existingRemote.Entry.UpdateTime);
                        dirty.Add(path);
                        applied++;
                        if (remoteInMapping.Count == 0)
                        {
                            // AutoPush has no Walk inventory. Listing already proved the CloudFile.
                            // AddFile keeps a missing blob honest without a getFile per leftover.
                            if (len > 0)
                                await TryUploadLocalBytesAsync(existingRemote.Entry.Id, full, path, ct);
                            continue;
                        }
                        var remoteSize = existingRemote.Entry.SizeBytes;
                        var localLooksStub = len == 0 || (len < 64 && remoteSize is > 0 && remoteSize > len);
                        if (localLooksStub)
                        {
                            var cloudBytes = await DownloadBytesOrNullAsync(existingRemote.Entry.Id, ct, path);
                            if (cloudBytes != null)
                            {
                                await MappedFolderIoGate.WriteAllBytesAsync(full, cloudBytes, ct);
                                BindLocalFileMeta(
                                    mapping, path, existingRemote.Entry.Id, existingRemote.Entry.ParentId,
                                    full, cloudBytes.Length, existingRemote.Entry.UpdateTime,
                                    ContentHashUtil.Sha256Hex(cloudBytes));
                            }
                            continue;
                        }
                        // Adopt existing remote id: converge by content hash (never upload solely because size is unknown).
                        // null = failed/not-found. Live MSC3 leftover CloudFiles list without a blob
                        // (getFile 404) — upload local bytes and bind RemoteId so AutoPush can settle.
                        var remoteBytes = await DownloadBytesOrNullAsync(existingRemote.Entry.Id, ct, path);
                        if (remoteBytes == null)
                        {
                            var uploaded = await TryUploadLocalBytesAsync(
                                existingRemote.Entry.Id, full, path, ct);
                            if (!uploaded)
                            {
                                SyncRemoteDownload.LogFailed(
                                    "ApplyLocalPhase.Added", path, existingRemote.Entry.Id);
                            }
                            continue;
                        }
                        var localHash = ContentHashUtil.TrySha256HexFile(full);
                        if (localHash == null)
                        {
                            SyncMissingLocalPath.Log("ApplyLocalPhase.Added", path, full);
                            continue;
                        }
                        var remoteHash = ContentHashUtil.Sha256Hex(remoteBytes);
                        var action = ContentHashUtil.DecideByHash(
                            localHash, remoteHash, metaHash: null,
                            existingRemote.Entry.UpdateTime, metaUpdateTime: null);
                        if (action == SyncDirectionDecide.Action.Write)
                        {
                            ReportByteActivity(path, MappedSyncByteDirection.Upload);
                            await using var content = await MappedFolderIoGate.OpenUploadStreamAsync(full, ct);
                            await _api.AddFileAsync(existingRemote.Entry.Id, name, content, MimeTypes.GetMimeType(name));
                            _store.Upsert(new SyncItemMeta
                            {
                                MappingId = mapping.Id,
                                RemoteId = existingRemote.Entry.Id,
                                ParentRemoteId = existingRemote.Entry.ParentId,
                                RelativePath = path,
                                IsFolder = false,
                                SizeBytes = len,
                                ContentHash = localHash,
                                RemoteUpdateTime = DateTime.UtcNow
                            });
                            applied++;
                        }
                        else
                        {
                            // Read / Skip → adopt cloud bytes when hashes differ (cloud-wins).
                            if (action != SyncDirectionDecide.Action.Skip)
                                await MappedFolderIoGate.WriteAllBytesAsync(full, remoteBytes, ct);
                            _store.Upsert(new SyncItemMeta
                            {
                                MappingId = mapping.Id,
                                RemoteId = existingRemote.Entry.Id,
                                ParentRemoteId = existingRemote.Entry.ParentId,
                                RelativePath = path,
                                IsFolder = false,
                                SizeBytes = remoteBytes.Length,
                                ContentHash = remoteHash,
                                RemoteUpdateTime = existingRemote.Entry.UpdateTime ?? DateTime.UtcNow
                            });
                            applied++;
                        }
                    }
                    dirty.Add(path);
                    continue;
                }
                var parentPath = SyncPathUtil.ParentOf(a.Entry.RelativePath);
                // Overlay: parent may be a same-pass buffered create (TempId not yet on server).
                var parentResolved = pendingCreatesByPath.TryGetValue(
                        SyncPathUtil.Normalize(parentPath), out var pendingParent)
                    ? pendingParent
                    : ResolveParentId(mapping, parentPath);
                var parentId = SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
                    mapping.CloudFolderId, parentPath, parentResolved);
                if (parentId == null)
                {
                    // Missing parent meta — do not hoist under map root (same-name leaf RemoteId collapse).
                    // SFC1: retriable — later settle pass may unlock after parent Create/Adopt.
                    System.Diagnostics.Debug.WriteLine(
                        $"[Sync] skip create {path}: missing parent '{parentPath}'");
                    retriableSkips++;
                    continue;
                }
                var addName = SyncPathUtil.NameOf(a.Entry.RelativePath);
                var addFull = addFullProbe;
                // Final match-before-create (cache may have been filled by earlier Adds).
                // New parents in this pass: skip live GetEntities (id not on server yet) — siblingCache only.
                RemoteEntryInfo? reuse;
                bool listingOkCreate;
                if (pendingCreatesByPath.ContainsKey(SyncPathUtil.Normalize(parentPath))
                    || pendingCreateIds.Contains(parentId.Value))
                {
                    listingOkCreate = true;
                    reuse = siblingCache.TryGetValue(parentId.Value, out var kids)
                        ? SameNamedCloudSibling.PreferExisting(parentId.Value, addName, a.Entry.IsFolder, kids)
                        : null;
                }
                else
                {
                    (reuse, listingOkCreate) = await ResolveExistingSiblingAsync(
                        parentId.Value, addName, a.Entry.IsFolder, remoteInMapping, siblingCache, ct);
                }
                var collapseReuse = reuse != null
                    && SyncMetaRemoteIdUniqueness.WouldCollapse(
                        _store.GetAll(mapping.Id), mapping.Id, path, reuse.Id);
                var beforeCreate = SameNamedCloudSibling.DecideMatchBeforeCreate(
                    reuse, listingOkCreate, collapseReuse);
                if (beforeCreate == SameNamedCloudSibling.MatchBeforeCreateDecision.Skip
                    && collapseReuse
                    && reuse != null
                    && TryReleaseGhostRemoteIdConflict(mapping, path, reuse.Id))
                {
                    // MSR1: ghost conflict released — PreferExisting is safe to Adopt.
                    beforeCreate = SameNamedCloudSibling.MatchBeforeCreateDecision.Adopt;
                    collapseReuse = false;
                }
                if (beforeCreate == SameNamedCloudSibling.MatchBeforeCreateDecision.Skip)
                {
                    System.Diagnostics.Debug.WriteLine(
                        collapseReuse
                            ? $"[Sync] skip create {path}: PreferExisting RemoteId {reuse!.Id:D} already backs another path"
                            : $"[Sync] skip create {path}: sibling listing failed under {parentId.Value:D}");
                    // Listing fail is retriable (SFC1 multi-pass). WouldCollapse without ghost = honest unfinished.
                    if (!collapseReuse)
                        retriableSkips++;
                    continue;
                }
                if (beforeCreate == SameNamedCloudSibling.MatchBeforeCreateDecision.Adopt && reuse != null)
                {
                    var id = reuse.Id;
                    if (!a.Entry.IsFolder)
                    {
                        if (!File.Exists(addFull))
                        {
                            SyncMissingLocalPath.Log("ApplyLocalPhase.Added", path, addFull);
                            continue;
                        }
                        BindLocalFileMeta(
                            mapping, path, id, parentId.Value, addFull,
                            a.Entry.SizeBytes, DateTime.UtcNow, a.Entry.ContentHash);
                        dirty.Add(path);
                        applied++;
                        // Empty local: still adopt meta (honest Local-only→Both link); skip AddFile
                        // so we do not upload empty over a possibly non-empty sibling body.
                        if (new FileInfo(addFull).Length > 0)
                        {
                            if (CloudTransferAbortGate.IsAborted(id))
                                continue;
                            await TryUploadLocalBytesAsync(id, addFull, path, ct);
                        }
                        continue;
                    }
                    _store.Upsert(new SyncItemMeta
                    {
                        MappingId = mapping.Id,
                        RemoteId = id,
                        ParentRemoteId = parentId.Value,
                        RelativePath = SyncPathUtil.Normalize(a.Entry.RelativePath),
                        IsFolder = true,
                        SizeBytes = a.Entry.SizeBytes,
                        RemoteUpdateTime = DateTime.UtcNow
                    });
                    dirty.Add(SyncPathUtil.Normalize(a.Entry.RelativePath));
                    applied++;
                    continue;
                }

                if (!a.Entry.IsFolder)
                {
                    if (!File.Exists(addFull))
                    {
                        SyncMissingLocalPath.Log("ApplyLocalPhase.Added", path, addFull);
                        continue;
                    }
                    // MSR1: empty local files still get cloud meta (recursive completeness);
                    // FlushPendingLocalCreates uploads 0-byte body when present.
                }

                // Buffer new entities — flush via AddEntities (≥2) or AddEntity (1) after the pass.
                var tempId = Guid.NewGuid();
                var code = a.Entry.IsFolder ? CloudEntityCodes.CloudFolder : CloudEntityCodes.CloudFile;
                pendingCreates.Add(new PendingLocalCreate(
                    tempId, code, parentId.Value, addName, path, addFull, a.Entry.IsFolder, a.Entry.SizeBytes,
                    a.Entry.ContentHash));
                pendingCreatesByPath[path] = tempId;
                pendingCreateIds.Add(tempId);
                RememberSibling(siblingCache, parentId.Value, tempId, addName, isFolder: a.Entry.IsFolder);
            }
            catch (Exception ex) when (TrySoftFailMappedByteIo("ApplyLocalPhase.Added", path, addFullProbe, ex))
            {
            }
        }

        if (pendingCreates.Count > 0)
        {
            applied += await FlushPendingLocalCreatesAsync(mapping, pendingCreates, ct);
            foreach (var p in pendingCreates)
                dirty.Add(p.RelativePath);
            _store.FlushBatchCheckpoint();
        }

        foreach (var u in changes.OfType<LocalChange.Updated>())
        {
            ct.ThrowIfCancellationRequested();
            var updatedPath = SyncPathUtil.Normalize(u.Meta.RelativePath);
            var full = ToFull(mapping.LocalRootPath, u.Meta.RelativePath);
            try
            {
                if (u.Meta.IsFolder)
                {
                    u.Meta.SizeBytes = u.NewSize;
                    _store.Upsert(u.Meta);
                    dirty.Add(updatedPath);
                    continue;
                }
                if (skipSizeUpdates)
                {
                    // Content convergence is owned by ApplyComparePhase (always hash-verify).
                    // Do not upload here — that overwrote unknown cloud content when download failed.
                    // SLK1: keep last-sync SizeBytes while this file is deferred locked so the
                    // later compare cannot skip-hash and leave the upload unsettled.
                    if (_deferredLocked.Contains(updatedPath))
                        continue;
                    u.Meta.SizeBytes = u.NewSize;
                    _store.Upsert(u.Meta);
                    continue;
                }
                if (!File.Exists(full))
                {
                    SyncMissingLocalPath.Log("ApplyLocalPhase.Updated", updatedPath, full);
                    continue;
                }
                // CDC1: Delete confirm aborted upload for this id — skip AddFile (siblings continue).
                if (CloudTransferAbortGate.IsAborted(u.Meta.RemoteId))
                    continue;
                var name = SyncPathUtil.NameOf(u.Meta.RelativePath);
                ReportByteActivity(u.Meta.RelativePath, MappedSyncByteDirection.Upload);
                using var uploadLease = CloudTransferAbortGate.BeginItem(u.Meta.RemoteId, ct);
                await using var content2 = await MappedFolderIoGate.OpenUploadStreamAsync(full, uploadLease.Token);
                await _api.AddFileAsync(
                    u.Meta.RemoteId, name, content2, MimeTypes.GetMimeType(name),
                    progress: null, cancellationToken: uploadLease.Token);
                if (CloudTransferAbortGate.IsAborted(u.Meta.RemoteId))
                    continue;
                u.Meta.SizeBytes = u.NewSize;
                var hashed = ContentHashUtil.TrySha256HexFile(full);
                if (hashed == null)
                    SyncMissingLocalPath.Log("ApplyLocalPhase.Updated", updatedPath, full);
                else
                    u.Meta.ContentHash = hashed;
                u.Meta.RemoteUpdateTime = DateTime.UtcNow;
                _store.Upsert(u.Meta);
                dirty.Add(updatedPath);
                applied++;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested
                                                    && CloudTransferAbortGate.IsAborted(u.Meta.RemoteId))
            {
                // CDC1 mid-upload abort — soft-skip this id only.
            }
            catch (Exception ex) when (TrySoftFailMappedByteIo("ApplyLocalPhase.Updated", updatedPath, full, ex))
            {
            }
        }

        // Deepest-first so child meta rows usually go first; folder Removed uses single-root
        // DeleteEntity (Api cascade) + local sync-meta ids for alreadyDeleted tracking.
        var alreadyDeleted = new HashSet<Guid>();
        foreach (var rm in changes.OfType<LocalChange.Removed>().OrderByDescending(x => x.Meta.RelativePath.Count(c => c == '/')))
        {
            ct.ThrowIfCancellationRequested();
            // CMS1: Transferring/Pending meta without local bytes must not DeleteEntity.
            if (CloudItemSyncStatus.IsAwaitingLocalBytes(rm.Meta.SyncPhase))
                continue;
            if (rm.Meta.RemoteId == Guid.Empty)
            {
                var unboundPath = rm.Meta.RelativePath ?? "";
                _store.Delete(mapping.Id, unboundPath);
                dirty.Add(SyncPathUtil.Normalize(unboundPath));
                continue;
            }
            // Queue-move already rebound this RemoteId onto the sibling leaf path.
            if (_store.GetAll(mapping.Id).Any(row =>
                    row.RemoteId == rm.Meta.RemoteId
                    && SyncPathUtil.Normalize(row.RelativePath)
                        != SyncPathUtil.Normalize(rm.Meta.RelativePath ?? "")
                    && LocalPathExists(mapping, row.RelativePath, row.IsFolder)))
            {
                var reboundPath = rm.Meta.RelativePath ?? "";
                _store.Delete(mapping.Id, reboundPath);
                dirty.Add(SyncPathUtil.Normalize(reboundPath));
                continue;
            }
            // AutoPush ApplyLocal has an empty walk. A queue-move must not DeleteEntity
            // nested evidence while the same leaf already lives under a sibling queue.
            if (AgentsRoleQueuePaths.LocalSiblingQueueLeafExists(
                    mapping.LocalRootPath, rm.Meta.RelativePath ?? ""))
            {
                var movedPath = rm.Meta.RelativePath ?? "";
                _store.Delete(mapping.Id, movedPath);
                dirty.Add(SyncPathUtil.Normalize(movedPath));
                continue;
            }
            if (HasSamePassRenameDest(changes, rm))
            {
                // Pairing-failure same-pass dest is not NDR1 delete.
                continue;
            }

            var cloudStillLists = remoteInMapping.Any(x => x.Entry.Id == rm.Meta.RemoteId)
                || await CloudStillVisibleAsync(rm.Meta.RemoteId, ct).ConfigureAwait(false);
            if (IsLandedMissingLocal(mapping, rm.Meta) || IsDurableTombstoned(mapping, rm.Meta.RelativePath, rm.Meta.RemoteId))
            {
                PersistNdr1DeleteThenDropBind(mapping, rm.Meta, dropDescendants: rm.Meta.IsFolder);
                dirty.Add(SyncPathUtil.Normalize(rm.Meta.RelativePath ?? ""));
            }
            else if (cloudStillLists)
            {
                // Never-landed / accidental dest: rematerialize, do not DeleteEntity.
                await RematerializeMappedLocalAsync(mapping, rm.Meta, dirty, ct);
                continue;
            }
            if (!alreadyDeleted.Add(rm.Meta.RemoteId))
            {
                var alreadyPath = rm.Meta.RelativePath ?? "";
                _store.Delete(mapping.Id, alreadyPath);
                dirty.Add(SyncPathUtil.Normalize(alreadyPath));
                continue;
            }

            if (rm.Meta.IsFolder)
            {
                // Known local sync-meta descendants (no GetEntities walk) + one DeleteEntity —
                // Api cascade owns the Cloud subtree (prod ≥1.0.92). Avoid N+1 re-cascade.
                var cascadeDeleted = new HashSet<Guid> { rm.Meta.RemoteId };
                var prefix = SyncPathUtil.Normalize(rm.Meta.RelativePath ?? "").TrimEnd('/');
                if (!string.IsNullOrEmpty(prefix))
                {
                    foreach (var row in _store.GetAll(mapping.Id))
                    {
                        if (row.RemoteId == Guid.Empty) continue;
                        var path = SyncPathUtil.Normalize(row.RelativePath ?? "");
                        if (path == prefix || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                            cascadeDeleted.Add(row.RemoteId);
                    }
                }

                await CloudFolderDelete.DeleteSingleRootAsync(
                    rm.Meta.RemoteId,
                    id => _api.DeleteEntityAsync(id),
                    cascadeDeleted).ConfigureAwait(false);
                foreach (var id in cascadeDeleted)
                    alreadyDeleted.Add(id);
            }
            else
            {
                await _api.DeleteEntityAsync(rm.Meta.RemoteId).ConfigureAwait(false);
            }

            var removedPath = rm.Meta.RelativePath ?? "";
            _store.Delete(mapping.Id, removedPath);
            dirty.Add(SyncPathUtil.Normalize(removedPath));
            applied++;
        }

        // SFC1: unset local paths after this pass (LocalOnly candidates for UAM1 honesty).
        var metaAfter = _store.GetAll(mapping.Id);
        var remainingUnset = SyncFolderCompleteSettle.CountUnsetLocalPaths(
            snap.Select(e => e.RelativePath),
            SyncFolderCompleteSettle.BoundMetaRelativePaths(metaAfter));
        return new SyncFolderCompleteSettle.PassResult(applied, remainingUnset, retriableSkips);
    }

    private async Task<int> ApplyRemotePhaseAsync(
        SyncMappingInfo mapping,
        Dictionary<string, SyncMappingInfo> mappingsById,
        List<RemoteLocated> allRemote,
        HashSet<string> dirty,
        CancellationToken ct,
        bool autoPushMaterializeOnly = false)
    {
        var applied = 0;
        var meta = _store.GetAll(mapping.Id);
        var allIds = _store.GetAllRemoteIds();
        // Do not probe size via GetFileStream: HTTP streams often report Length 0/-1, which made
        // every file look "updated" and re-triggered sync forever. Leave SizeBytes null unless
        // the listing provided it; classifier then relies on UpdateTime / presence only.
        var cross = allRemote;
        var changes = _remoteClassifier.Classify(meta, cross, allIds, dirty);
        var confirmIds = changes.OfType<RemoteChange.Removed>()
            .Where(r => r.Meta.MappingId == mapping.Id)
            .Select(r => r.Meta.RemoteId)
            .Concat(changes.OfType<RemoteChange.Added>()
                .Where(a => DeletedLocalMirrorTombstones.IsUnderTombstone(ToFull(mapping.LocalRootPath, a.RelativePath)))
                .Select(a => a.Remote.Id))
            .Concat(meta.Where(m =>
            {
                if (m.RemoteId == Guid.Empty) return false;
                var full = ToFull(mapping.LocalRootPath, m.RelativePath);
                return m.IsFolder ? !Directory.Exists(full) : !File.Exists(full);
            }).Select(m => m.RemoteId));
        HashSet<Guid> stillVisible;
        try
        {
            stillVisible = await SyncMappedVisibleConfirm.LoadVisibleIdsAsync(_api, confirmIds, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail closed: listing-miss confirm unavailable → do not prune this pass.
            stillVisible = confirmIds.Where(id => id != Guid.Empty).ToHashSet();
            SyncRemoteDownload.LogMaterializeFailed(
                "ApplyRemotePhase.VisibleConfirm",
                mapping.LocalRootPath,
                mapping.CloudFolderId.ToString("D"),
                ex.Message);
        }

        var removedHere = changes.OfType<RemoteChange.Removed>()
            .Where(r => r.Meta.MappingId == mapping.Id)
            .ToList();
        var boundHere = meta.Count(m => m.RemoteId != Guid.Empty);
        var stubMassOmit = stillVisible.Count == 0
            && removedHere.Count > 0
            && removedHere.Count >= boundHere;

        foreach (var c in changes)
        {
            ct.ThrowIfCancellationRequested();
            if (autoPushMaterializeOnly && c is not RemoteChange.Added)
                continue;
            switch (c)
            {
                case RemoteChange.Renamed ren:
                {
                    if (ren.Meta.MappingId != mapping.Id) break;
                    var located = cross.FirstOrDefault(x => x.Entry.Id == ren.Meta.RemoteId);
                    if (located != null && located.MappingId != mapping.Id)
                    {
                        var dest = mappingsById[located.MappingId];
                        var fromFull = ToFull(mapping.LocalRootPath, ren.Meta.RelativePath);
                        var toFull = ToFull(dest.LocalRootPath, located.RelativePath);
                        if (ren.Meta.IsFolder)
                        {
                            if (Directory.Exists(fromFull))
                                await MappedFolderIoGate.MoveDirectoryAsync(fromFull, toFull);
                            else
                                Directory.CreateDirectory(toFull);
                        }
                        else if (File.Exists(fromFull))
                        {
                            await MappedFolderIoGate.MoveFileAsync(fromFull, toFull);
                        }
                        else
                        {
                            // LFB1: missing local bytes rematerialize in step 5, not cloud-meta.
                            Directory.CreateDirectory(Path.GetDirectoryName(toFull)!);
                        }
                        _store.Delete(mapping.Id, ren.Meta.RelativePath);
                        _store.Upsert(new SyncItemMeta
                        {
                            MappingId = located.MappingId,
                            RemoteId = ren.Meta.RemoteId,
                            ParentRemoteId = located.Entry.ParentId,
                            RelativePath = SyncPathUtil.Normalize(located.RelativePath),
                            IsFolder = ren.Meta.IsFolder,
                            SizeBytes = located.Entry.SizeBytes ?? ren.Meta.SizeBytes,
                            RemoteUpdateTime = located.Entry.UpdateTime,
                            SyncPhase = !ren.Meta.IsFolder && !File.Exists(toFull)
                                ? CloudItemSyncStatus.PhaseTransferring
                                : CloudItemSyncStatus.PhaseSynced
                        });
                    }
                    else
                    {
                        // Queue-move already placed the leaf on disk. A stale Cloud listing
                        // of the old queue path must not move the dest folder back.
                        if (LocalPathExists(mapping, ren.Meta.RelativePath, ren.Meta.IsFolder)
                            && AgentsRoleQueuePaths.LocalSiblingQueueLeafExists(
                                mapping.LocalRootPath, ren.NewRelativePath)
                            && !LocalPathExists(mapping, ren.NewRelativePath, ren.Meta.IsFolder))
                            break;
                        var fromFull = ToFull(mapping.LocalRootPath, ren.Meta.RelativePath);
                        var toFull = ToFull(mapping.LocalRootPath, ren.NewRelativePath);
                        Directory.CreateDirectory(Path.GetDirectoryName(toFull)!);
                        if (ren.Meta.IsFolder && Directory.Exists(fromFull))
                            await MappedFolderIoGate.MoveDirectoryAsync(fromFull, toFull);
                        else if (!ren.Meta.IsFolder && File.Exists(fromFull))
                            await MappedFolderIoGate.MoveFileAsync(fromFull, toFull);
                        _store.Delete(mapping.Id, ren.Meta.RelativePath);
                        _store.Upsert(new SyncItemMeta
                        {
                            MappingId = mapping.Id,
                            RemoteId = ren.Meta.RemoteId,
                            ParentRemoteId = ren.Remote.ParentId,
                            RelativePath = ren.NewRelativePath,
                            IsFolder = ren.Meta.IsFolder,
                            SizeBytes = ren.Remote.SizeBytes ?? ren.Meta.SizeBytes,
                            RemoteUpdateTime = ren.Remote.UpdateTime
                        });
                    }
                    break;
                }
                case RemoteChange.Added add:
                {
                    if (!cross.Any(e => e.MappingId == mapping.Id && e.Entry.Id == add.Remote.Id)) break;
                    var full = ToFull(mapping.LocalRootPath, add.RelativePath);
                    if (BlocksMappedMaterialize(mapping, add.RelativePath, add.Remote.Id, full)
                        && !(AllowsStillVisibleRematerialize(mapping, add.RelativePath, add.Remote.Id)
                             && stillVisible.Contains(add.Remote.Id)))
                        break;
                    if (AllowsStillVisibleRematerialize(mapping, add.RelativePath, add.Remote.Id)
                        && stillVisible.Contains(add.Remote.Id))
                        _store.Tombstones.LiftRemoteId(add.Remote.Id);
                    try
                    {
                        if (add.Remote.IsFolder)
                        {
                            Directory.CreateDirectory(full);
                            _store.Upsert(new SyncItemMeta
                            {
                                MappingId = mapping.Id,
                                RemoteId = add.Remote.Id,
                                ParentRemoteId = add.Remote.ParentId,
                                RelativePath = add.RelativePath,
                                IsFolder = true,
                                SizeBytes = 0,
                                RemoteUpdateTime = add.Remote.UpdateTime,
                                SyncPhase = CloudItemSyncStatus.PhaseSynced
                            });
                            applied++;
                        }
                        else if (File.Exists(full))
                        {
                            // MSC3 leftover: Cloud-listed local file binds without getFile.
                            string? hashed;
                            try
                            {
                                hashed = ContentHashUtil.TrySha256HexFile(full);
                            }
                            catch (Exception ex) when (TrySoftFailMappedByteIo(
                                "ApplyRemotePhase.Added", add.RelativePath, full, ex))
                            {
                                break;
                            }
                            if (hashed == null)
                            {
                                SyncMissingLocalPath.Log("ApplyRemotePhase.Added", add.RelativePath, full);
                            }
                            else
                            {
                                var len = new FileInfo(full).Length;
                                _store.Upsert(new SyncItemMeta
                                {
                                    MappingId = mapping.Id,
                                    RemoteId = add.Remote.Id,
                                    ParentRemoteId = add.Remote.ParentId,
                                    RelativePath = add.RelativePath,
                                    IsFolder = false,
                                    SizeBytes = len,
                                    ContentHash = hashed,
                                    RemoteUpdateTime = add.Remote.UpdateTime,
                                    SyncPhase = CloudItemSyncStatus.PhaseSynced
                                });
                                // Listed leftover CloudFile with no blob (size missing/0): bind already
                                // wrote RemoteId. AddFile without getFile so LastSync cannot stamp Cloud empty.
                                // Sized listings keep ApplyCompare / ApplyLocal as the blob path.
                                if (FileBytesEnabled && len > 0 && add.Remote.SizeBytes is null or 0)
                                    await TryUploadLocalBytesAsync(
                                            add.Remote.Id, full, add.RelativePath, ct)
                                        .ConfigureAwait(false);
                                applied++;
                            }
                        }
                        else
                        {
                            // CMS1 + SMP1 Phase 3: Transferring meta before getFile so Soft Ready /
                            // folder chrome is navigable; bytes via MaterializeTransferringFilesAsync.
                            _store.Upsert(new SyncItemMeta
                            {
                                MappingId = mapping.Id,
                                RemoteId = add.Remote.Id,
                                ParentRemoteId = add.Remote.ParentId,
                                RelativePath = add.RelativePath,
                                IsFolder = false,
                                SizeBytes = add.Remote.SizeBytes ?? 0,
                                ContentHash = "",
                                RemoteUpdateTime = add.Remote.UpdateTime,
                                SyncPhase = CloudItemSyncStatus.PhaseTransferring
                            });
                        }
                    }
                    catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex))
                    {
                        // NFR-SYNC-1: soft-fail per item; continue siblings.
                        SyncRemoteDownload.LogMaterializeFailed(
                            "ApplyRemotePhase.Added",
                            add.RelativePath,
                            add.Remote.Id.ToString("D"),
                            ex.Message);
                    }
                    catch (Exception ex) when (SyncLockedFile.IsLocked(ex))
                    {
                        DeferLockedMappedFile("ApplyRemotePhase.Added", add.RelativePath, ToFull(mapping.LocalRootPath, add.RelativePath), ex);
                    }
                    break;
                }
                case RemoteChange.Removed rem:
                {
                    if (rem.Meta.MappingId != mapping.Id) break;
                    if (cross.Any(x => x.Entry.Id == rem.Meta.RemoteId)) break;
                    if (stillVisible.Contains(rem.Meta.RemoteId))
                    {
                        // Parent walk omitted a Cloud-visible kid — rematerialize, do not prune.
                        await RematerializeMappedLocalAsync(mapping, rem.Meta, dirty, ct, downloadBytes: false);
                        break;
                    }
                    if (stubMassOmit)
                        break;
                    await SyncMappedHidePrune.TryDeleteLocalAndDropMetaAsync(
                        _store, mapping, rem.Meta, ToFull, ct);
                    break;
                }
                case RemoteChange.Updated upd:
                {
                    // Size/time content sync handled in ApplyComparePhase when enabled.
                    if (upd.Meta.MappingId != mapping.Id || upd.Meta.IsFolder) break;
                    if (dirty.Contains(SyncPathUtil.Normalize(upd.Meta.RelativePath))) break;
                    var full = ToFull(mapping.LocalRootPath, upd.Meta.RelativePath);
                    if (File.Exists(full) && new FileInfo(full).Length != upd.Meta.SizeBytes) break;
                    // LFB1 step 3: do not stamp listing time/size here — that made Compare skip getFile.
                    // File bytes wait for step 5 ApplyComparePhase / MaterializeTransferringFiles.
                    break;
                }
            }
        }

        await RematerializeWalkListedMissingLocalsAsync(mapping, cross, stillVisible, dirty, ct);
        return applied;
    }

    /// <summary>
    /// Cloud-visible mapped kids whose local mirror is gone must rematerialize on ordinary Sync and AutoPush
    /// (no Force Download). Listing-miss wipe left UT1 folders absent while GetEntities still listed them.
    /// </summary>
    private async Task RematerializeWalkListedMissingLocalsAsync(
        SyncMappingInfo mapping,
        List<RemoteLocated> cross,
        HashSet<Guid> stillVisible,
        HashSet<string> dirty,
        CancellationToken ct)
    {
        foreach (var row in _store.GetAll(mapping.Id))
        {
            ct.ThrowIfCancellationRequested();
            var full = ToFull(mapping.LocalRootPath, row.RelativePath);
            var missing = row.IsFolder ? !Directory.Exists(full) : !File.Exists(full);
            if (!missing) continue;
            var listedByWalk = cross.Any(x => x.MappingId == mapping.Id && x.Entry.Id == row.RemoteId);
            var listed = listedByWalk || stillVisible.Contains(row.RemoteId);
            if (!listed) continue;
            if (IsDurableTombstoned(mapping, row.RelativePath, row.RemoteId))
            {
                if (!(AllowsStillVisibleRematerialize(mapping, row.RelativePath, row.RemoteId)
                      && stillVisible.Contains(row.RemoteId)
                      && !listedByWalk))
                    continue;
                _store.Tombstones.LiftRemoteId(row.RemoteId);
            }
            else if (ShouldSkipLandedMissingRematerialize(mapping, row, listedByWalk))
                continue;
            // LFB1: cloud-meta rematerialize restores folders/meta; file bytes wait for step 5
            // so live status can name the download. AutoPush / mid-walk rematerialize still
            // download immediately when a sibling walk holds the lane.
            await RematerializeMappedLocalAsync(mapping, row, dirty, ct, downloadBytes: false);
        }
    }

    private async Task RematerializeMappedLocalAsync(
        SyncMappingInfo mapping,
        SyncItemMeta meta,
        HashSet<string> dirty,
        CancellationToken ct,
        bool downloadBytes = true)
    {
        var full = ToFull(mapping.LocalRootPath, meta.RelativePath);
        if (BlocksMappedMaterialize(mapping, meta.RelativePath, meta.RemoteId, full)
            && !AllowsStillVisibleRematerialize(mapping, meta.RelativePath, meta.RemoteId))
            return;
        // MSC3: AgentTeam queue move already placed the leaf under a sibling queue.
        // Rematerializing the old Cloud path recreates a local ghost and leaves the
        // new queue path unset, so leftover Cloud folders never bind.
        if (AgentsRoleQueuePaths.LocalSiblingQueueLeafExists(mapping.LocalRootPath, meta.RelativePath))
            return;
        try
        {
            if (meta.IsFolder)
            {
                if (!Directory.Exists(full))
                    Directory.CreateDirectory(full);
            }
            else if (!File.Exists(full))
            {
                var bytes = downloadBytes && FileBytesEnabled
                    ? await DownloadBytesOrNullAsync(meta.RemoteId, ct, meta.RelativePath)
                    : null;
                if (bytes == null)
                {
                    _store.Upsert(new SyncItemMeta
                    {
                        MappingId = mapping.Id,
                        RemoteId = meta.RemoteId,
                        ParentRemoteId = meta.ParentRemoteId,
                        RelativePath = meta.RelativePath,
                        IsFolder = false,
                        SizeBytes = meta.SizeBytes,
                        ContentHash = "",
                        RemoteUpdateTime = meta.RemoteUpdateTime,
                        SyncPhase = CloudItemSyncStatus.PhaseTransferring
                    });
                }
                else
                {
                    var parent = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);
                    await MappedFolderIoGate.WriteAllBytesAsync(full, bytes, ct);
                    _store.Upsert(new SyncItemMeta
                    {
                        MappingId = mapping.Id,
                        RemoteId = meta.RemoteId,
                        ParentRemoteId = meta.ParentRemoteId,
                        RelativePath = meta.RelativePath,
                        IsFolder = false,
                        SizeBytes = bytes.Length,
                        ContentHash = ContentHashUtil.Sha256Hex(bytes),
                        RemoteUpdateTime = meta.RemoteUpdateTime,
                        SyncPhase = CloudItemSyncStatus.PhaseSynced
                    });
                }
            }

            dirty.Add(SyncPathUtil.Normalize(meta.RelativePath));
        }
        catch (Exception ex) when (SyncLockedFile.IsLocked(ex))
        {
            DeferLockedMappedFile("ApplyRemotePhase.Rematerialize", meta.RelativePath, full, ex);
        }
        catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex)
                                  || ex is IOException or UnauthorizedAccessException)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "ApplyRemotePhase.Rematerialize",
                meta.RelativePath,
                meta.RemoteId.ToString("D"),
                ex.Message);
            if (!meta.IsFolder && !File.Exists(full))
            {
                _store.Upsert(new SyncItemMeta
                {
                    MappingId = mapping.Id,
                    RemoteId = meta.RemoteId,
                    ParentRemoteId = meta.ParentRemoteId,
                    RelativePath = meta.RelativePath,
                    IsFolder = false,
                    SizeBytes = meta.SizeBytes,
                    ContentHash = "",
                    RemoteUpdateTime = meta.RemoteUpdateTime,
                    SyncPhase = CloudItemSyncStatus.PhaseTransferring
                });
            }
        }
    }

    /// <summary>
    /// CMS1 + MSR1: download bytes for Transferring / Pending meta / sticky Failed file rows.
    /// Soft-fails per item (NFR-SYNC-1); re-awaits Failed so corrupt/incomplete does not stick.
    /// </summary>
    private async Task MaterializeTransferringFilesAsync(SyncMappingInfo mapping, CancellationToken ct)
    {
        foreach (var meta in _store.GetAll(mapping.Id))
        {
            ct.ThrowIfCancellationRequested();
            if (meta.IsFolder) continue;
            if (!CloudItemSyncStatus.IsAwaitingLocalBytes(meta.SyncPhase)) continue;

            var full = ToFull(mapping.LocalRootPath, meta.RelativePath);
            if (BlocksMappedMaterialize(mapping, meta.RelativePath, meta.RemoteId, full)
                && !AllowsStillVisibleRematerialize(mapping, meta.RelativePath, meta.RemoteId))
                continue;
            // Queue-move already placed the leaf under a sibling queue. Writing bytes
            // back to the old Cloud path rematerializes a local ghost and blocks bind.
            if (AgentsRoleQueuePaths.LocalSiblingQueueLeafExists(
                    mapping.LocalRootPath, meta.RelativePath))
                continue;

            // CDC1: Delete confirm aborted this Transferring id — skip getFile; discard incomplete partial only.
            if (CloudTransferAbortGate.IsAborted(meta.RemoteId))
            {
                if (CloudDeleteCancelTransfers.ShouldDiscardIncompletePartial(
                        meta.IsFolder, meta.SyncPhase, File.Exists(full)))
                {
                    try { if (File.Exists(full)) File.Delete(full); }
                    catch (IOException) { /* soft */ }
                    catch (UnauthorizedAccessException) { /* soft */ }
                }
                continue;
            }

            if (File.Exists(full))
            {
                string? hashed;
                try
                {
                    hashed = ContentHashUtil.TrySha256HexFile(full);
                }
                catch (Exception ex) when (TrySoftFailMappedByteIo(
                    "MaterializeTransferring", meta.RelativePath, full, ex))
                {
                    continue;
                }
                if (hashed != null)
                {
                    // Walk bind writes Transferring before getFile. Local leftover files whose
                    // CloudFile has no blob must AddFile here or Compare skip-hash leaves Cloud empty.
                    var remoteBytes = await DownloadBytesOrNullAsync(meta.RemoteId, ct, meta.RelativePath);
                    if (remoteBytes == null)
                    {
                        var uploaded = await TryUploadLocalBytesAsync(
                            meta.RemoteId, full, meta.RelativePath, ct);
                        if (!uploaded)
                        {
                            meta.SyncPhase = CloudItemSyncStatus.PhaseFailed;
                            _store.Upsert(meta);
                            continue;
                        }
                    }
                    meta.SizeBytes = new FileInfo(full).Length;
                    meta.ContentHash = hashed;
                    meta.SyncPhase = CloudItemSyncStatus.PhaseSynced;
                    _store.Upsert(meta);
                }
                continue;
            }

            try
            {
                var bytes = await DownloadBytesOrNullAsync(meta.RemoteId, ct, meta.RelativePath);
                if (CloudTransferAbortGate.IsAborted(meta.RemoteId))
                    continue;
                if (bytes == null)
                {
                    SyncRemoteDownload.LogFailed(
                        "MaterializeTransferring",
                        SyncPathUtil.Normalize(meta.RelativePath),
                        meta.RemoteId);
                    meta.SyncPhase = CloudItemSyncStatus.PhaseFailed;
                    _store.Upsert(meta);
                    continue;
                }

                await MappedFolderIoGate.WriteAllBytesAsync(full, bytes, ct);
                meta.SizeBytes = bytes.Length;
                meta.ContentHash = bytes.Length > 0 ? ContentHashUtil.Sha256Hex(bytes) : "";
                meta.SyncPhase = CloudItemSyncStatus.PhaseSynced;
                _store.Upsert(meta);
            }
            catch (Exception ex) when (SyncLockedFile.IsLocked(ex))
            {
                DeferLockedMappedFile("MaterializeTransferring", meta.RelativePath, full, ex);
            }
            catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex) || ex is IOException or UnauthorizedAccessException)
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "MaterializeTransferring",
                    meta.RelativePath,
                    meta.RemoteId.ToString("D"),
                    ex.Message);
                meta.SyncPhase = CloudItemSyncStatus.PhaseFailed;
                _store.Upsert(meta);
            }
        }
    }

    private async Task WalkRemoteAsync(
        Guid folderId,
        string mappingId,
        string relativeParent,
        List<RemoteLocated> outList,
        CancellationToken ct,
        HashSet<Guid>? visitedIds = null,
        HashSet<string>? seenPaths = null,
        Action<IReadOnlyList<RemoteLocated>>? onFolderListed = null)
    {
        if (_activityMapping != null && _activityMapping.Id == mappingId)
            _activityStep = MappedSyncPipelineStep.CloudMeta;

        visitedIds ??= new HashSet<Guid>();
        seenPaths ??= new HashSet<string>(StringComparer.Ordinal);
        // Parallel folder listings: MyNotesFolder has ~3.5k folders; concurrency 2 + DevTools
        // body buffering left WalkRemote outside the 15m LastSync budget (idle Syncing).
        // Keep aligned with GetEntitiesThrottlingHandler.SyncLaneConcurrency.
        // Warm meta: list without Values and reuse RelativePath names — IncludeValues×3.5k
        // still burned the 15m budget on 1.0.75 after DevTools omit + concurrency-8.
        var metaByRemoteId = _store.GetAll(mappingId)
            .GroupBy(m => m.RemoteId)
            .ToDictionary(g => g.Key, g => g.First());
        var gate = new object();
        using var throttle = new SemaphoreSlim(GetEntitiesThrottlingHandler.SyncLaneConcurrency);
        await WalkRemoteParallelAsync(
            folderId, mappingId, relativeParent, outList, ct, visitedIds, seenPaths, gate, throttle,
            metaByRemoteId, onFolderListed);
    }

    private async Task WalkRemoteParallelAsync(
        Guid folderId,
        string mappingId,
        string relativeParent,
        List<RemoteLocated> outList,
        CancellationToken ct,
        HashSet<Guid> visitedIds,
        HashSet<string> seenPaths,
        object gate,
        SemaphoreSlim throttle,
        IReadOnlyDictionary<Guid, SyncItemMeta> metaByRemoteId,
        Action<IReadOnlyList<RemoteLocated>>? onFolderListed = null)
    {
        var skipSettled = ShouldSkipSettledWalkFolder(mappingId, relativeParent);
        if (_activityMapping != null && _activityMapping.Id == mappingId)
        {
            PersistCloudMetaWalkCursor(mappingId, relativeParent, keepInterrupted: skipSettled);
            EmitWalkFolder(relativeParent);
        }
        if (skipSettled)
        {
            var settledKids = new List<(Guid Id, string Rel, bool Settled)>();
            lock (gate)
            {
                HydrateSettledWalkFolder(
                    folderId, mappingId, relativeParent, outList, visitedIds, seenPaths, settledKids);
            }

            if (settledKids.Count == 0) return;
            await Task.WhenAll(settledKids.Select(sf => WalkRemoteParallelAsync(
                sf.Id, mappingId, sf.Rel, outList, ct, visitedIds, seenPaths, gate, throttle, metaByRemoteId,
                onFolderListed)));
            return;
        }

        // Cold bootstrap (empty meta): IncludeValues listing per folder.
        // Warm reconcile: structure-only first; if every CloudFile/Folder child is already in meta,
        // reuse RelativePath names (MyNotesFolder ~3.5k folders stay cheap). Any unknown child →
        // one IncludeValues re-list for that folder only (remote adds / heal paths).
        var warm = metaByRemoteId.Count > 0;
        await throttle.WaitAsync(ct);
        List<GetEntitiesResult> children;
        try
        {
            children = await _api.GetEntitiesAsync(new[] { folderId }, includeValues: !warm);
        }
        finally
        {
            throttle.Release();
        }

        var useMetaNames = false;
        if (warm)
        {
            var cloudKids = children
                .Where(c => CloudEntityClassify.IsCloudFolderOrFile(c.TypeEntityId, c.Code))
                .ToList();
            var listedIds = cloudKids.Select(c => c.Id).ToHashSet();
            var metaChildOmitted = metaByRemoteId.Values.Any(m =>
                m.ParentRemoteId == folderId && !listedIds.Contains(m.RemoteId));
            var allKnown = cloudKids.Count > 0 && cloudKids.All(c => metaByRemoteId.ContainsKey(c.Id));
            // Empty listing is trusted only when meta has no kids under this folder.
            // Omitted known kids (hide / listing miss) need IncludeValues before prune.
            if (!metaChildOmitted && (cloudKids.Count == 0 || allKnown))
            {
                useMetaNames = true;
            }
            else
            {
                await throttle.WaitAsync(ct);
                try
                {
                    children = await _api.GetEntitiesAsync(new[] { folderId }, includeValues: true);
                }
                finally
                {
                    throttle.Release();
                }
            }
        }

        var subfolders = new List<(Guid Id, string Rel)>();
        List<RemoteLocated>? listedHere = onFolderListed == null ? null : new List<RemoteLocated>();
        lock (gate)
        {
            foreach (var child in children)
            {
                ct.ThrowIfCancellationRequested();
                var isFolder = CloudEntityClassify.IsFolder(child.TypeEntityId, child.Code);
                var isFile = CloudEntityClassify.IsFile(child.TypeEntityId, child.Code);
                if (!isFolder && !isFile) continue;
                if (!visitedIds.Add(child.Id)) continue;

                string? name;
                var cloudName = CloudApiService.GetDisplayName(child);
                var cloudNameReal = !string.IsNullOrEmpty(cloudName)
                    && !CloudApiService.IsSyntheticCloudDisplayName(child, cloudName);
                if (useMetaNames && metaByRemoteId.TryGetValue(child.Id, out var known))
                {
                    name = SyncPathUtil.NameOf(known.RelativePath);
                    // AT-NDR1-10: values-light Code/Name can still show a Cloud-first rename.
                    if (cloudNameReal
                        && !string.Equals(cloudName, name, StringComparison.OrdinalIgnoreCase))
                        name = cloudName;
                }
                else
                {
                    name = cloudName;
                    if (string.IsNullOrEmpty(name) || CloudApiService.IsSyntheticCloudFileDisplayName(child, name))
                        continue;
                }

                if (string.IsNullOrEmpty(name)) continue;
                var rel = SyncPathUtil.Join(relativeParent, name);
                if (!seenPaths.Add(SyncPathUtil.Normalize(rel))) continue;
                // Warm values-light (useMetaNames): structure-only GetEntities UpdateTime must not
                // drive ApplyCompare getFile. Live 1.0.77: listing times newer than meta for the
                // warm MyNotesFolder tree → getFile×~10k inside an open batch → LastSync never
                // stamped (quiet-meta sticky Syncing; dump hung in DownloadBytesOrNullAsync).
                // Trust meta baseline; IncludeValues re-list (unknown children) keeps UpdateTime.
                DateTime? listingUpdate = null;
                if (!useMetaNames && child.UpdateTime != default)
                    listingUpdate = child.UpdateTime;
                var entry = new RemoteEntryInfo
                {
                    Id = child.Id,
                    ParentId = folderId,
                    Name = name,
                    IsFolder = isFolder,
                    UpdateTime = listingUpdate
                };
                var located = new RemoteLocated { Entry = entry, MappingId = mappingId, RelativePath = rel };
                outList.Add(located);
                listedHere?.Add(located);
                PersistWalkListing(mappingId, located);
                if (isFolder)
                    subfolders.Add((child.Id, rel));
            }
        }

        if (listedHere is { Count: > 0 })
            onFolderListed!(listedHere);

        // Large-map walk (Protolink.ru) can outlive the tester rematerialize wait.
        // Heal queue-moves once at the map-root listing. Per-folder HealAll enumerated
        // every live Agents queue leaf (~2944) after each Cloud listing and left
        // installed 1.2.107 stuck at "agents · cloud meta" with leftover empty RemoteIds.
        // ApplyLocal still heals after the walk. Small-map rematerialize stays per listing.
        if (_reconcileMappings != null
            && _store.GetAll(mappingId).Count > SyncMappedHidePrune.AutoPushMaxBoundItems)
        {
            if (string.IsNullOrEmpty(relativeParent))
            {
                await HealAllMappedQueueMovesAsync(_reconcileMappings, ct).ConfigureAwait(false);
                await MaterializeSmallMapsCloudKidsAsync(ct).ConfigureAwait(false);
            }

            await RematerializeSmallMapsMissingLocalsAsync(_reconcileMappings, ct)
                .ConfigureAwait(false);
        }

        MarkWalkFolderSettled(mappingId, relativeParent);
        if (subfolders.Count == 0) return;
        await Task.WhenAll(subfolders.Select(sf => WalkRemoteParallelAsync(
            sf.Id, mappingId, sf.Rel, outList, ct, visitedIds, seenPaths, gate, throttle, metaByRemoteId,
            onFolderListed)));
    }

    private Guid? ResolveParentId(SyncMappingInfo mapping, string parentPath)
    {
        if (string.IsNullOrEmpty(parentPath)) return mapping.CloudFolderId;
        return _store.GetAll(mapping.Id)
            .FirstOrDefault(i =>
                i.RemoteId != Guid.Empty
                && SyncPathUtil.Normalize(i.RelativePath) == SyncPathUtil.Normalize(parentPath))
            ?.RemoteId;
    }

    /// <summary>
    /// Nested leftovers under already-bound task folders upload before new queue-task
    /// shells so AutoPush 60s cannot starve evidence after the folder and index.html bind.
    /// Children of a task folder created in the same pass stay after that folder.
    /// Depth stays parents-before-children inside each band.
    /// </summary>
    internal static IEnumerable<LocalChange.Added> OrderLocalAddsForSettle(
        IEnumerable<LocalChange.Added> added)
    {
        var list = added as IList<LocalChange.Added> ?? added.ToList();
        var newTaskPrefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in list)
        {
            var path = SyncPathUtil.Normalize(a.Entry.RelativePath);
            if (AgentsRoleQueuePaths.TryParseQueueTaskFolder(path, out _, out _, out _))
                newTaskPrefixes.Add(path);
        }

        return list
            .OrderBy(a => IsLeftoverNestedQueueAdd(a.Entry.RelativePath, newTaskPrefixes) ? 0 : 1)
            .ThenBy(a => AgentsRoleQueuePaths.TryParseQueueTaskFolder(
                a.Entry.RelativePath, out _, out _, out _)
                || AgentsRoleQueuePaths.IsNestedUnderQueueTask(a.Entry.RelativePath)
                ? 0
                : 1)
            .ThenBy(a => a.Entry.RelativePath.Count(c => c == '/'))
            .ThenBy(a => SyncPathUtil.Normalize(a.Entry.RelativePath), StringComparer.Ordinal);
    }

    private static bool IsLeftoverNestedQueueAdd(string relativePath, HashSet<string> newTaskPrefixes)
    {
        if (!AgentsRoleQueuePaths.IsNestedUnderQueueTask(relativePath))
            return false;
        var path = SyncPathUtil.Normalize(relativePath);
        foreach (var prefix in newTaskPrefixes)
        {
            if (path.StartsWith(prefix + "/", StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Folder queue-move keeps child RemoteIds; rewrite descendant meta paths so leftover
    /// files are not treated as Added under the new queue and Removed under the old one.
    /// </summary>
    private void RewriteDescendantMetaPaths(
        SyncMappingInfo mapping,
        string oldRelativePath,
        string newRelativePath,
        HashSet<string> dirty)
    {
        var oldPrefix = SyncPathUtil.Normalize(oldRelativePath);
        var newPrefix = SyncPathUtil.Normalize(newRelativePath);
        if (oldPrefix.Length == 0 || newPrefix.Length == 0 || oldPrefix == newPrefix)
            return;

        foreach (var row in _store.GetAll(mapping.Id))
        {
            var path = SyncPathUtil.Normalize(row.RelativePath ?? "");
            if (!path.StartsWith(oldPrefix + "/", StringComparison.Ordinal))
                continue;
            var rewritten = newPrefix + path[oldPrefix.Length..];
            _store.Delete(mapping.Id, path);
            row.RelativePath = rewritten;
            _store.Upsert(row);
            dirty.Add(path);
            dirty.Add(rewritten);
        }
    }

    /// <summary>
    /// MSR1: PreferExisting WouldCollapse when another meta path claims the RemoteId but that
    /// local path is gone (ghost after rename/delete) — drop ghost rows so Adopt can proceed.
    /// Real dual-path locals stay protected (Skip / no same-name mint).
    /// </summary>
    private bool TryReleaseGhostRemoteIdConflict(
        SyncMappingInfo mapping,
        string relativePath,
        Guid remoteId)
    {
        var conflicts = SyncMetaRemoteIdUniqueness.ConflictingRows(
            _store.GetAll(mapping.Id), mapping.Id, relativePath, remoteId);
        if (conflicts.Count == 0) return false;

        var released = 0;
        foreach (var ghost in conflicts)
        {
            var full = ToFull(mapping.LocalRootPath, ghost.RelativePath);
            var exists = ghost.IsFolder ? Directory.Exists(full) : File.Exists(full);
            if (exists) continue;
            _store.Delete(mapping.Id, ghost.RelativePath);
            released++;
            System.Diagnostics.Debug.WriteLine(
                $"[Sync] MSR1 release ghost meta '{ghost.RelativePath}' for RemoteId {remoteId:D} → adopt '{relativePath}'");
        }

        return released > 0
               && !SyncMetaRemoteIdUniqueness.WouldCollapse(
                   _store.GetAll(mapping.Id), mapping.Id, relativePath, remoteId);
    }

    /// <summary>
    /// Match-before-create: walk list first, then live parent GetEntities (cached).
    /// Match null + ListingOk false → soft-fail (do not create a possible duplicate).
    /// Match null + ListingOk true → truly absent under parent.
    /// </summary>
    private async Task<(RemoteEntryInfo? Match, bool ListingOk)> ResolveExistingSiblingAsync(
        Guid parentId,
        string displayName,
        bool isFolder,
        List<RemoteLocated> remoteInMapping,
        Dictionary<Guid, List<RemoteEntryInfo>> siblingCache,
        CancellationToken ct)
    {
        var fromWalk = SameNamedCloudSibling.PreferExisting(
            parentId, displayName, isFolder, remoteInMapping.Select(r => r.Entry));
        if (fromWalk != null) return (fromWalk, true);

        if (!siblingCache.TryGetValue(parentId, out var kids))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var entities = await ListParentChildrenForSiblingMatchAsync(parentId, ct)
                    .ConfigureAwait(false);
                kids = new List<RemoteEntryInfo>();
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
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[Sync] sibling list failed parent={parentId:D}: {ex.Message}");
                return (null, false);
            }
        }

        return (SameNamedCloudSibling.PreferExisting(parentId, displayName, isFolder, kids), true);
    }

    /// <summary>
    /// MSC3 live PLRU leftover: match-before-create must not IncludeValues-list huge Agents
    /// queue parents (devops/done ~657 kids). Code already carries the display name; re-list
    /// with Values only when a child would otherwise be a synthetic folder-/file- label.
    /// </summary>
    private async Task<List<GetEntitiesResult>> ListParentChildrenForSiblingMatchAsync(
        Guid parentId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var children = await _api.GetEntitiesAsync(new[] { parentId }, includeValues: false)
            .ConfigureAwait(false);
        if (!NeedsValuesRelistForSiblingMatch(children))
            return children;
        ct.ThrowIfCancellationRequested();
        return await _api.GetEntitiesAsync(new[] { parentId }, includeValues: true)
            .ConfigureAwait(false);
    }

    private static bool NeedsValuesRelistForSiblingMatch(List<GetEntitiesResult> children)
    {
        foreach (var e in children)
        {
            var isFolder = CloudEntityClassify.IsFolder(e.TypeEntityId, e.Code);
            var isFile = CloudEntityClassify.IsFile(e.TypeEntityId, e.Code);
            if (!isFolder && !isFile) continue;
            var name = CloudApiService.GetDisplayName(e);
            if (string.IsNullOrEmpty(name))
                return true;
            if (isFile && CloudApiService.IsSyntheticCloudFileDisplayName(e, name))
                return true;
            if (isFolder && CloudApiService.IsSyntheticCloudFolderDisplayName(e, name))
                return true;
        }

        return false;
    }

    private static void RememberSibling(
        Dictionary<Guid, List<RemoteEntryInfo>> siblingCache,
        Guid parentId,
        Guid id,
        string name,
        bool isFolder)
    {
        if (!siblingCache.TryGetValue(parentId, out var kids))
        {
            kids = new List<RemoteEntryInfo>();
            siblingCache[parentId] = kids;
        }
        kids.Add(new RemoteEntryInfo
        {
            Id = id,
            ParentId = parentId,
            Name = name,
            IsFolder = isFolder,
            UpdateTime = DateTime.UtcNow
        });
    }

    private sealed record PendingLocalCreate(
        Guid TempId,
        string Code,
        Guid ParentId,
        string Name,
        string RelativePath,
        string FullPath,
        bool IsFolder,
        long SizeBytes,
        string ContentHash);

    /// <summary>
    /// Plant buffered Creates: AddEntities (≥2 parent+children) or AddEntity (single), then file blobs.
    /// </summary>
    private async Task<int> FlushPendingLocalCreatesAsync(
        SyncMappingInfo mapping,
        List<PendingLocalCreate> pending,
        CancellationToken ct)
    {
        if (pending.Count == 0) return 0;

        var planned = pending
            .Select(p => new CloudBatchCreate.PlannedItem(p.TempId, p.Code, [p.ParentId], p.Name))
            .ToList();

        IReadOnlyList<Guid> ids;
        if (CloudBatchCreate.ShouldUseBatch(planned.Count))
        {
            if (!CloudBatchCreate.ParentsBeforeChildren(planned))
            {
                throw new InvalidOperationException(
                    "AddEntities batch requires parents-before-children TempId order.");
            }

            ids = await _api.AddEntitiesAsync(CloudBatchCreate.ToContracts(planned));
        }
        else
        {
            var only = pending[0];
            var id = await _api.AddEntityAsync(only.Code, [only.ParentId], only.Name);
            ids = [id];
        }

        if (CloudInteractiveListing.HasDuplicateIds(ids))
        {
            throw new InvalidOperationException(
                "AddEntities returned duplicate ids — refusing collapsed sync-meta write.");
        }

        var applied = 0;
        for (var i = 0; i < pending.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var p = pending[i];
            var id = ids[i];
            try
            {
                if (SyncMetaRemoteIdUniqueness.WouldCollapse(
                        _store.GetAll(mapping.Id), mapping.Id, p.RelativePath, id))
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[Sync] skip flush {p.RelativePath}: RemoteId {id:D} already backs another path");
                    continue;
                }

                if (!p.IsFolder && !File.Exists(p.FullPath))
                {
                    SyncMissingLocalPath.Log("ApplyLocalPhase.Added", p.RelativePath, p.FullPath);
                    continue;
                }

                // Bind RemoteId before AddFile so AutoPush budget cancel cannot leave
                // Cloud leftover evidence listed while local meta stays unset.
                if (p.IsFolder)
                {
                    _store.Upsert(new SyncItemMeta
                    {
                        MappingId = mapping.Id,
                        RemoteId = id,
                        ParentRemoteId = p.ParentId,
                        RelativePath = p.RelativePath,
                        IsFolder = true,
                        SizeBytes = p.SizeBytes,
                        RemoteUpdateTime = DateTime.UtcNow
                    });
                }
                else
                {
                    BindLocalFileMeta(
                        mapping, p.RelativePath, id, p.ParentId, p.FullPath, p.SizeBytes,
                        DateTime.UtcNow, p.ContentHash);
                    if (new FileInfo(p.FullPath).Length > 0)
                        await TryUploadLocalBytesAsync(id, p.FullPath, p.RelativePath, ct);
                }

                applied++;
            }
            catch (Exception ex) when (TrySoftFailMappedByteIo("ApplyLocalPhase.Added", p.RelativePath, p.FullPath, ex))
            {
            }
        }

        return applied;
    }

    /// <summary>Overwrite server with all local files for a mapping; meta follows local.</summary>
    public Task ForcePushMappingAsync(SyncMappingInfo mapping, CancellationToken ct = default) =>
        RunWithLockedIoHooksAsync(() =>
            _store.RunInBatchAsync(() => ForcePushMappingCoreAsync(mapping, ct)));

    private async Task ForcePushMappingCoreAsync(SyncMappingInfo mapping, CancellationToken ct)
    {
        if (!Directory.Exists(mapping.LocalRootPath))
            throw new SyncException($"Local path does not exist: {mapping.LocalRootPath}");

        var forceDirty = new HashSet<string>(StringComparer.Ordinal);
        _activityMapping = mapping;
        _activityStep = MappedSyncPipelineStep.FileBytes;
        _deferredLocked.Clear();
        InventoryLocalIntoStore(mapping);
        await HealMappedQueueMovesAsync(mapping, forceDirty, ct).ConfigureAwait(false);
        var fs = SnapshotMappedFs(mapping.LocalRootPath)
            .OrderBy(e => e.RelativePath.Count(c => c == '/'))
            .ThenBy(e => e.IsFolder ? 0 : 1)
            .ToList();
        var siblingCache = new Dictionary<Guid, List<RemoteEntryInfo>>();
        var emptyWalk = new List<RemoteLocated>();

        // SFC1: pass 0 always Force-overwrites; later passes only unlock missing-parent residue.
        for (var pass = 0; pass < SyncFolderCompleteSettle.MaxLocalSettlePasses; pass++)
        {
            ct.ThrowIfCancellationRequested();
            if (pass > 0)
            {
                var remainingBefore = SyncFolderCompleteSettle.CountUnsetLocalPaths(
                    fs.Select(e => e.RelativePath),
                    SyncFolderCompleteSettle.BoundMetaRelativePaths(_store.GetAll(mapping.Id)));
                if (remainingBefore == 0)
                    break;
            }

            var appliedThisPass = 0;
            var retriableSkips = 0;
            await ForcePushFsPassAsync(
                mapping, fs, siblingCache, emptyWalk, ct,
                unsetOnly: pass > 0,
                onApplied: () => appliedThisPass++,
                onRetriableSkip: () => retriableSkips++);

            var remainingAfter = SyncFolderCompleteSettle.CountUnsetLocalPaths(
                fs.Select(e => e.RelativePath),
                SyncFolderCompleteSettle.BoundMetaRelativePaths(_store.GetAll(mapping.Id)));
            var passResult = new SyncFolderCompleteSettle.PassResult(
                appliedThisPass, remainingAfter, retriableSkips);
            if (!SyncFolderCompleteSettle.ShouldRunAnotherPass(pass + 1, passResult))
                break;
        }

        await StampLastSyncIfSettledAsync(mapping, ct).ConfigureAwait(false);
    }

    private async Task ForcePushFsPassAsync(
        SyncMappingInfo mapping,
        List<FsEntry> fs,
        Dictionary<Guid, List<RemoteEntryInfo>> siblingCache,
        List<RemoteLocated> emptyWalk,
        CancellationToken ct,
        bool unsetOnly,
        Action onApplied,
        Action onRetriableSkip)
    {
        foreach (var entry in fs)
        {
            ct.ThrowIfCancellationRequested();
            var path = SyncPathUtil.Normalize(entry.RelativePath);
            var name = SyncPathUtil.NameOf(path);
            var existing = _store.GetAll(mapping.Id)
                .FirstOrDefault(i => SyncPathUtil.Normalize(i.RelativePath) == path);
            // SFC1 multi-pass unlock: later passes only try paths still missing meta.
            if (unsetOnly && existing != null && existing.RemoteId != Guid.Empty)
                continue;

            var parentPath = SyncPathUtil.ParentOf(path);
            var parentId = SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
                mapping.CloudFolderId, parentPath, ResolveParentId(mapping, parentPath));
            if (parentId == null)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[Sync] ForcePush skip {path}: missing parent '{parentPath}'");
                onRetriableSkip();
                continue;
            }

            if (entry.IsFolder)
            {
                if (existing != null && existing.RemoteId != Guid.Empty) continue;
                var (reuseFolder, folderListingOk) = await ResolveExistingSiblingAsync(
                    parentId.Value, name, isFolder: true, emptyWalk, siblingCache, ct);
                var collapseFolder = reuseFolder != null
                    && SyncMetaRemoteIdUniqueness.WouldCollapse(
                        _store.GetAll(mapping.Id), mapping.Id, path, reuseFolder.Id);
                var folderDecision = SameNamedCloudSibling.DecideMatchBeforeCreate(
                    reuseFolder, folderListingOk, collapseFolder);
                if (folderDecision == SameNamedCloudSibling.MatchBeforeCreateDecision.Skip
                    && collapseFolder
                    && reuseFolder != null
                    && TryReleaseGhostRemoteIdConflict(mapping, path, reuseFolder.Id))
                {
                    folderDecision = SameNamedCloudSibling.MatchBeforeCreateDecision.Adopt;
                }
                if (folderDecision == SameNamedCloudSibling.MatchBeforeCreateDecision.Skip)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[Sync] ForcePush skip folder {path}: refuse create-without-safe-match");
                    if (!collapseFolder)
                        onRetriableSkip();
                    continue;
                }
                Guid id;
                if (folderDecision == SameNamedCloudSibling.MatchBeforeCreateDecision.Adopt
                    && reuseFolder != null)
                {
                    id = reuseFolder.Id;
                }
                else
                {
                    id = await _api.AddEntityAsync(
                        CloudEntityCodes.CloudFolder, new[] { parentId.Value }, name);
                    RememberSibling(siblingCache, parentId.Value, id, name, isFolder: true);
                }
                if (SyncMetaRemoteIdUniqueness.WouldCollapse(
                        _store.GetAll(mapping.Id), mapping.Id, path, id))
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[Sync] ForcePush skip folder {path}: RemoteId {id:D} already backs another path");
                    continue;
                }
                _store.Upsert(new SyncItemMeta
                {
                    MappingId = mapping.Id,
                    RemoteId = id,
                    ParentRemoteId = parentId.Value,
                    RelativePath = path,
                    IsFolder = true,
                    SizeBytes = 0,
                    ContentHash = "",
                    RemoteUpdateTime = DateTime.UtcNow
                });
                onApplied();
                continue;
            }

            var full = ToFull(mapping.LocalRootPath, path);
            try
            {
                var hash = ContentHashUtil.TrySha256HexFile(full);
                if (hash == null)
                {
                    SyncMissingLocalPath.Log("ForcePush", path, full);
                    continue;
                }
                var len = new FileInfo(full).Length;
                var wasUnset = existing == null || existing.RemoteId == Guid.Empty;
                Guid remoteId;
                if (existing != null && existing.RemoteId != Guid.Empty)
                {
                    remoteId = existing.RemoteId;
                    await using var content = await MappedFolderIoGate.OpenUploadStreamAsync(full, ct);
                    await _api.AddFileAsync(remoteId, name, content, MimeTypes.GetMimeType(name));
                }
                else
                {
                    var (reuseFile, fileListingOk) = await ResolveExistingSiblingAsync(
                        parentId.Value, name, isFolder: false, emptyWalk, siblingCache, ct);
                    var collapseFile = reuseFile != null
                        && SyncMetaRemoteIdUniqueness.WouldCollapse(
                            _store.GetAll(mapping.Id), mapping.Id, path, reuseFile.Id);
                    var fileDecision = SameNamedCloudSibling.DecideMatchBeforeCreate(
                        reuseFile, fileListingOk, collapseFile);
                    if (fileDecision == SameNamedCloudSibling.MatchBeforeCreateDecision.Skip
                        && collapseFile
                        && reuseFile != null
                        && TryReleaseGhostRemoteIdConflict(mapping, path, reuseFile.Id))
                    {
                        fileDecision = SameNamedCloudSibling.MatchBeforeCreateDecision.Adopt;
                    }
                    if (fileDecision == SameNamedCloudSibling.MatchBeforeCreateDecision.Skip)
                    {
                        if (!collapseFile)
                            onRetriableSkip();
                        continue;
                    }
                    if (fileDecision == SameNamedCloudSibling.MatchBeforeCreateDecision.Adopt
                        && reuseFile != null)
                    {
                        remoteId = reuseFile.Id;
                        await using var content = await MappedFolderIoGate.OpenUploadStreamAsync(full, ct);
                        await _api.AddFileAsync(remoteId, name, content, MimeTypes.GetMimeType(name));
                    }
                    else
                    {
                        remoteId = await _api.AddEntityAsync(
                            CloudEntityCodes.CloudFile, new[] { parentId.Value }, name);
                        await using var content = await MappedFolderIoGate.OpenUploadStreamAsync(full, ct);
                        await _api.AddFileAsync(remoteId, name, content, MimeTypes.GetMimeType(name));
                        RememberSibling(siblingCache, parentId.Value, remoteId, name, isFolder: false);
                    }
                }

                if (SyncMetaRemoteIdUniqueness.WouldCollapse(
                        _store.GetAll(mapping.Id), mapping.Id, path, remoteId))
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[Sync] ForcePush skip file {path}: RemoteId {remoteId:D} already backs another path");
                    continue;
                }

                _store.Upsert(new SyncItemMeta
                {
                    MappingId = mapping.Id,
                    RemoteId = remoteId,
                    ParentRemoteId = parentId.Value,
                    RelativePath = path,
                    IsFolder = false,
                    SizeBytes = len,
                    ContentHash = hash,
                    RemoteUpdateTime = DateTime.UtcNow
                });
                // SFC1 settle progress = newly linked paths only (Force overwrite of existing ≠ unlock).
                if (wasUnset)
                    onApplied();
            }
            catch (Exception ex) when (TrySoftFailMappedByteIo("ForcePush", path, full, ex))
            {
            }
        }
    }

    /// <summary>Overwrite local FS with all remote files for a mapping; meta follows remote.</summary>
    public Task ForcePullMappingAsync(SyncMappingInfo mapping, CancellationToken ct = default) =>
        RunWithLockedIoHooksAsync(() =>
            _store.RunInBatchAsync(() => ForcePullMappingCoreAsync(mapping, ct)));

    /// <summary>
    /// Single-pass FS snapshot: one file enumeration + ancestor folder size rollup.
    /// Legacy per-directory recursive GetFiles was O(dirs×files) and starved Sync on large trees.
    /// When <paramref name="computeContentHashes"/> is false (reconcile local phase), skip SHA-256 —
    /// content convergence already ran in ApplyCompare; hashing ~675MB MyNotesFolder again starved LastSync.
    /// <paramref name="skipRelativePath"/> omits matching paths when a caller still needs it.
    /// </summary>
    public static List<FsEntry> SnapshotFs(
        string rootPath,
        bool computeContentHashes = true,
        Func<string, bool>? skipRelativePath = null,
        Action<string>? onWalkFolder = null)
    {
        var result = new List<FsEntry>();
        if (!Directory.Exists(rootPath)) return result;
        var rootFull = Path.GetFullPath(rootPath);
        onWalkFolder?.Invoke("");

        var folderSizes = new Dictionary<string, long>(StringComparer.Ordinal);
        try
        {
            foreach (var dir in Directory.GetDirectories(rootFull, "*", SearchOption.AllDirectories))
            {
                var rel = SyncPathUtil.Normalize(Path.GetRelativePath(rootFull, dir));
                if (skipRelativePath?.Invoke(rel) == true) continue;
                folderSizes[rel] = 0;
                onWalkFolder?.Invoke(rel);
            }
        }
        catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex))
        {
            SyncMissingLocalPath.Log("SnapshotFs", "", rootFull, ex);
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(rootFull, "*", SearchOption.AllDirectories);
        }
        catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex))
        {
            SyncMissingLocalPath.Log("SnapshotFs", "", rootFull, ex);
            files = Array.Empty<string>();
        }

        foreach (var file in files)
        {
            var rel = SyncPathUtil.Normalize(Path.GetRelativePath(rootFull, file));
            if (skipRelativePath?.Invoke(rel) == true) continue;
            try
            {
                var info = new FileInfo(file);
                string hash = "";
                if (computeContentHashes)
                {
                    string? hashed;
                    try
                    {
                        hashed = ContentHashUtil.TrySha256HexFile(file);
                    }
                    catch (Exception ex) when (SyncLockedFile.IsLocked(ex))
                    {
                        SyncLockedFile.LogDeferred("SnapshotFs", rel, file, ex);
                        continue;
                    }
                    if (hashed == null)
                    {
                        SyncMissingLocalPath.Log("SnapshotFs", rel, file);
                        continue;
                    }
                    hash = hashed;
                }
                else if (!File.Exists(file))
                {
                    SyncMissingLocalPath.Log("SnapshotFs", rel, file);
                    continue;
                }

                result.Add(new FsEntry
                {
                    RelativePath = rel,
                    IsFolder = false,
                    SizeBytes = info.Length,
                    ContentHash = hash,
                    LastWriteUtc = info.LastWriteTimeUtc
                });

                // Roll size into every ancestor folder (single pass).
                var parent = SyncPathUtil.ParentOf(rel);
                while (!string.IsNullOrEmpty(parent))
                {
                    if (skipRelativePath?.Invoke(parent) == true)
                        break;
                    folderSizes[parent] = folderSizes.GetValueOrDefault(parent) + info.Length;
                    parent = SyncPathUtil.ParentOf(parent);
                }
            }
            catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex))
            {
                SyncMissingLocalPath.Log("SnapshotFs", rel, file, ex);
            }
        }

        foreach (var (rel, size) in folderSizes)
        {
            DateTime? lastWrite = null;
            try
            {
                lastWrite = Directory.GetLastWriteTimeUtc(Path.Combine(rootFull, rel.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex)
                                       || ex is IOException or UnauthorizedAccessException)
            {
                SyncMissingLocalPath.Log("SnapshotFs", rel, rootFull, ex);
            }

            result.Add(new FsEntry
            {
                RelativePath = rel,
                IsFolder = true,
                SizeBytes = size,
                LastWriteUtc = lastWrite
            });
        }

        return result;
    }

    /// <summary>
    /// MSC3 leftover: write local meta RemoteId as soon as listing matches a mapped file.
    /// AutoPush must not wait on getFile/AddFile before leftover can settle.
    /// </summary>
    private void BindLocalFileMeta(
        SyncMappingInfo mapping,
        string relativePath,
        Guid remoteId,
        Guid parentRemoteId,
        string full,
        long sizeBytes,
        DateTime? remoteUpdateTime,
        string? contentHash = null)
    {
        var hash = contentHash ?? "";
        if (hash.Length == 0)
        {
            try
            {
                hash = ContentHashUtil.TrySha256HexFile(full) ?? "";
            }
            catch (Exception ex) when (TrySoftFailMappedByteIo("BindLocalFileMeta", relativePath, full, ex))
            {
                hash = "";
            }
            if (hash.Length == 0)
                SyncMissingLocalPath.Log("BindLocalFileMeta", relativePath, full);
        }

        _store.Upsert(new SyncItemMeta
        {
            MappingId = mapping.Id,
            RemoteId = remoteId,
            ParentRemoteId = parentRemoteId,
            RelativePath = SyncPathUtil.Normalize(relativePath),
            IsFolder = false,
            SizeBytes = sizeBytes,
            ContentHash = hash,
            RemoteUpdateTime = remoteUpdateTime ?? DateTime.UtcNow,
            SyncPhase = CloudItemSyncStatus.PhaseSynced
        });
    }

    /// <summary>
    /// Upload local file bytes onto an existing CloudFile id. Used when listing proves the
    /// entity exists but getFile is 404 (no blob) and the mapped local file is present.
    /// </summary>
    private async Task<bool> TryUploadLocalBytesAsync(
        Guid remoteId,
        string full,
        string relativePath,
        CancellationToken ct)
    {
        if (CloudTransferAbortGate.IsAborted(remoteId))
            return false;
        var name = SyncPathUtil.NameOf(relativePath);
        if (string.IsNullOrWhiteSpace(name))
            name = relativePath.Trim();
        ReportByteActivity(relativePath, MappedSyncByteDirection.Upload);
        if (!File.Exists(full))
        {
            SyncMissingLocalPath.Log("TryUploadLocalBytes", relativePath, full);
            return false;
        }
        try
        {
            using var lease = CloudTransferAbortGate.BeginItem(remoteId, ct);
            await using var content = await MappedFolderIoGate.OpenUploadStreamAsync(full, lease.Token);
            await _api.AddFileAsync(
                remoteId, name, content, MimeTypes.GetMimeType(name),
                progress: null, cancellationToken: lease.Token);
            return !CloudTransferAbortGate.IsAborted(remoteId);
        }
        catch (Exception ex) when (TrySoftFailMappedByteIo("TryUploadLocalBytes", relativePath, full, ex))
        {
            return false;
        }
    }

    private static string ToFull(string root, string relative) =>
        Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static bool LocalPathExists(SyncMappingInfo mapping, string? relativePath, bool isFolder)
    {
        var full = ToFull(mapping.LocalRootPath, relativePath ?? "");
        return isFolder ? Directory.Exists(full) : File.Exists(full);
    }

    /// <summary>
    /// MSC3: LastSync means mapped local paths are in meta. AutoPush 60s budget / incomplete
    /// settle must not stamp while roles files stay unset.
    /// </summary>
    private async Task StampLastSyncIfSettledAsync(SyncMappingInfo mapping, CancellationToken ct)
    {
        if (!MappedLocalPathsAreBound(mapping))
            return;
        if (HasDeferredLockedBytes())
            return;
        if (HasAwaitingMappedLocalBytes(mapping))
            return;
        if (HasSyncedMissingMappedLocalBytes(mapping))
            return;
        if (await HasUnmaterializedMappedCloudRootKidsAsync(mapping, ct).ConfigureAwait(false))
            return;
        _store.SetLastSyncUtc(mapping.Id, DateTime.UtcNow);
    }

    /// <summary>
    /// LastSync on a small mapped root must not stamp while Cloud still lists a visible
    /// child that never landed in meta. Live Cloud-only first materialize FAIL left those
    /// kids with no local path after a finished-looking pass.
    /// </summary>
    private async Task<bool> HasUnmaterializedMappedCloudRootKidsAsync(
        SyncMappingInfo mapping,
        CancellationToken ct)
    {
        var bound = _store.GetAll(mapping.Id).Where(m => m.RemoteId != Guid.Empty).ToList();
        if (bound.Count > SyncMappedHidePrune.AutoPushMaxBoundItems)
            return false;

        List<GetEntitiesResult> children;
        try
        {
            children = await _api.GetEntitiesAsync(new[] { mapping.CloudFolderId }, includeValues: false)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "LastSync.RootListing",
                mapping.LocalRootPath,
                mapping.CloudFolderId.ToString("D"),
                ex.Message);
            return true;
        }

        ct.ThrowIfCancellationRequested();
        var known = bound.Select(m => m.RemoteId).ToHashSet();
        foreach (var child in children)
        {
            if (!CloudEntityClassify.IsCloudFolderOrFile(child.TypeEntityId, child.Code))
                continue;
            if (!known.Contains(child.Id))
                return true;
        }

        return false;
    }

    /// <summary>
    /// LFB1: stamp after a finished root pipeline. Sticky Failed Cloud files that are still
    /// missing locally must not freeze LastSync (installed UT1 1.2.99). Unset leftover binds
    /// stay MSC3-honest and still refuse the stamp. Cloud-only root kids still refuse.
    /// </summary>
    private async Task StampLastSyncAfterPipelineAsync(SyncMappingInfo mapping, CancellationToken ct)
    {
        if (_resumeStore.IsUnsettled(mapping.Id))
            return;
        if (!MappedLocalPathsAreBound(mapping))
            return;
        if (HasDeferredLockedBytes())
            return;
        if (await HasUnmaterializedMappedCloudRootKidsAsync(mapping, ct).ConfigureAwait(false))
            return;
        _store.SetLastSyncUtc(mapping.Id, DateTime.UtcNow);
    }

    private bool MappedLocalPathsAreBound(SyncMappingInfo mapping)
    {
        if (!Directory.Exists(mapping.LocalRootPath))
            return false;
        var snap = SnapshotMappedFs(mapping.LocalRootPath, computeContentHashes: false);
        var unset = SyncFolderCompleteSettle.CountUnsetLocalPaths(
            snap.Select(e => e.RelativePath),
            SyncFolderCompleteSettle.BoundMetaRelativePaths(_store.GetAll(mapping.Id)));
        return unset == 0;
    }

    private bool HasAwaitingMappedLocalBytes(SyncMappingInfo mapping)
    {
        foreach (var row in _store.GetAll(mapping.Id))
        {
            if (row.IsFolder || row.RemoteId == Guid.Empty) continue;
            if (!CloudItemSyncStatus.IsAwaitingLocalBytes(row.SyncPhase)) continue;
            var full = ToFull(mapping.LocalRootPath, row.RelativePath);
            if (!File.Exists(full))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Bound synced CloudFile with missing local bytes is unfinished — LastSync must not
    /// look settled (live rematerialize FAIL left meta synced with the file gone).
    /// Sticky Failed unrestorable rows stay LFB1-honest and do not freeze LastSync.
    /// </summary>
    private bool HasSyncedMissingMappedLocalBytes(SyncMappingInfo mapping)
    {
        foreach (var row in _store.GetAll(mapping.Id))
        {
            if (row.IsFolder || row.RemoteId == Guid.Empty) continue;
            if (!string.Equals(row.SyncPhase, CloudItemSyncStatus.PhaseSynced, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(row.SyncPhase))
                continue;
            var full = ToFull(mapping.LocalRootPath, row.RelativePath);
            if (!File.Exists(full))
                return true;
        }

        return false;
    }
}

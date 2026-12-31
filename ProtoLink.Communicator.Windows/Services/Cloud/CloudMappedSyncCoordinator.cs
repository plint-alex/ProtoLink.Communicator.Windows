using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services.Sync;

namespace ProtoLink.Communicator.Windows.Services;

/// <summary>
/// Full reconcile on startup / SignalR <c>data_changed</c>; local-only push on interval and note save.
/// One sync at a time; deferred full sync when an event arrives while busy.
/// Interval push is time-budgeted and cancelled when a full sync is requested so LastSync is not starved.
/// Manual per-folder Sync while busy defers that folder (not SynchronizeAll) and may cancel the lane holder.
/// SignalR full while an unlimited reconcile runs coalesces without cancel+restart.
/// Force Download/Upload preempts the exclusive holder (Android SyncFlight.forcePreferred parity) so
/// progressive prune+fill is not starved behind a long Syncing… pass.
/// Same-named CloudFolder heal (prefer-populated + cross-CloudRoot) runs before Sync/Force
/// exclusive/coalesce (Android requestFullSync parity) and persists map file before UI apply.
/// </summary>
public sealed class CloudMappedSyncCoordinator
{
    private readonly CloudFolderSynchronizer _folderSynchronizer;
    private readonly CloudApiService _api;
    private readonly ObservableCollection<CloudSyncMapping> _syncMappings;
    private readonly ISyncMappingStore? _syncStore;
    private readonly SameNamedCloudFolderHealRunner _healRunner;
    private readonly Func<Task> _reloadCurrentFolderAsync;
    private readonly Action<string> _setStatus;
    private readonly Action<Exception>? _syncFullErrorReporter;
    private readonly Func<bool> _isAuthenticated;
    private readonly Func<string?> _getUserId;
    private readonly Action? _onAuthRequired;
    private readonly Action? _onSyncCompleted;
    private readonly Dispatcher? _dispatcher;
    private CancellationTokenSource? _intervalCts;
    private CancellationTokenSource? _exclusiveWorkCts;
    private readonly SemaphoreSlim _syncMutex = new(1, 1);
    private int _syncActive;
    private int _deferredFullSync;
    private int _deferredFolderSync;
    private int _budgetedExclusive;
    private int _forcePreferred;
    /// <summary>Cloud UI mutation (delete) — skip interval AutoPush so local mirror cannot recreate soft-hidden Cloud rows.</summary>
    private int _cloudMutationSuspend;
    private DateTime _lastPassStartedUtc = DateTime.MinValue;
    private DateTime _lastPassFinishedUtc = DateTime.MinValue;
    private int _lastPassMapCount;
    private readonly object _deferredFolderGate = new();
    private Guid _deferredFolderId;
    private string _deferredFolderPath = "";
    private static readonly TimeSpan AutoSyncInterval = TimeSpan.FromSeconds(15);
    /// <summary>Max exclusive-lane hold for interval/local push so deferred full sync can run.</summary>
    internal static readonly TimeSpan AutoPushBudget = TimeSpan.FromSeconds(60);
    /// <summary>Bound wait for Force to win the exclusive lane after preempt (Android acquireForForce).</summary>
    internal static readonly TimeSpan ForceAcquireTimeout = TimeSpan.FromSeconds(120);

    /// <summary>LFB1: same-named heal must not hold cold-start mapped Sync past this bound.</summary>
    internal static readonly TimeSpan SameNamedHealTimeout = TimeSpan.FromSeconds(12);

    /// <summary>Test hook: shorten heal bound without changing the live 12s default.</summary>
    internal TimeSpan SameNamedHealTimeoutForTests { get; set; } = SameNamedHealTimeout;

    public CloudMappedSyncCoordinator(
        CloudFolderSynchronizer folderSynchronizer,
        CloudApiService api,
        ObservableCollection<CloudSyncMapping> syncMappings,
        Func<Task> reloadCurrentFolderAsync,
        Action<string> setStatus,
        Action<Exception>? syncFullErrorReporter,
        Dispatcher dispatcher,
        Func<bool>? isAuthenticated = null,
        Func<string?>? getUserId = null,
        Action? onAuthRequired = null,
        Action? onSyncCompleted = null,
        ISyncMappingStore? syncStore = null,
        SameNamedCloudFolderHealRunner? healRunner = null)
        : this(
            folderSynchronizer,
            api,
            syncMappings,
            reloadCurrentFolderAsync,
            setStatus,
            syncFullErrorReporter,
            dispatcher,
            isAuthenticated,
            getUserId,
            onAuthRequired,
            onSyncCompleted,
            startInterval: true,
            syncStore,
            healRunner)
    {
    }

    /// <summary>Test hook: null dispatcher runs reload/status callbacks inline (no WPF pump).</summary>
    internal CloudMappedSyncCoordinator(
        CloudFolderSynchronizer folderSynchronizer,
        CloudApiService api,
        ObservableCollection<CloudSyncMapping> syncMappings,
        Func<Task> reloadCurrentFolderAsync,
        Action<string> setStatus,
        Action<Exception>? syncFullErrorReporter,
        Dispatcher? dispatcher,
        Func<bool>? isAuthenticated,
        Func<string?>? getUserId,
        Action? onAuthRequired,
        Action? onSyncCompleted,
        bool startInterval = true,
        ISyncMappingStore? syncStore = null,
        SameNamedCloudFolderHealRunner? healRunner = null)
    {
        _folderSynchronizer = folderSynchronizer;
        _api = api;
        _syncMappings = syncMappings;
        _syncStore = syncStore;
        _healRunner = healRunner ?? new SameNamedCloudFolderHealRunner(api);
        _reloadCurrentFolderAsync = reloadCurrentFolderAsync;
        _setStatus = setStatus;
        _syncFullErrorReporter = syncFullErrorReporter;
        _dispatcher = dispatcher;
        _isAuthenticated = isAuthenticated ?? (() => true);
        _getUserId = getUserId ?? (() => null);
        _onAuthRequired = onAuthRequired;
        _onSyncCompleted = onSyncCompleted;
        // LDS1: Sync writes store + bytes only. UI observes the store; pipeline must not marshal LoadCurrent.
        _folderSynchronizer.OnPipelineUiRefreshAsync = null;
        if (startInterval)
            StartAutoSyncInterval();
    }

    /// <summary>LFB1: Cloud UI binds the disable-bytes toggle here (default bytes-on).</summary>
    public void SetFileBytesEnabled(Func<bool> fileBytesEnabled) =>
        _folderSynchronizer.FileBytesEnabled = fileBytesEnabled;

    /// <summary>Periodic local-only push (no remote scan). Skips while any sync is active or full sync is deferred.</summary>
    public void StartAutoSyncInterval(TimeSpan? interval = null)
    {
        StopAutoSyncInterval();
        var period = interval ?? AutoSyncInterval;
        if (period <= TimeSpan.Zero) return;
        var cts = new CancellationTokenSource();
        _intervalCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(period, token);
                    if (!_isAuthenticated()) continue;
                    if (_syncMappings.Count == 0) continue;
                    // Force owns the lane — do not start Uploading… and steal the mutex
                    // while RunForceExclusiveAsync is bound-waiting (live FAIL 1.0.85).
                    if (Volatile.Read(ref _forcePreferred) != 0)
                        continue;
                    if (Volatile.Read(ref _syncActive) != 0)
                        continue;
                    if (Volatile.Read(ref _deferredFullSync) != 0)
                        continue;
                    if (Volatile.Read(ref _deferredFolderSync) != 0)
                        continue;
                    if (Volatile.Read(ref _cloudMutationSuspend) > 0)
                        continue;
                    // LFB1: interval mapped Sync is the per-root pipeline, not AutoPush-only.
                    await RequestFullSyncAsync();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Next tick retries.
                }
            }
        }, token);
    }

    public void StopAutoSyncInterval()
    {
        try { _intervalCts?.Cancel(); } catch { /* ignore */ }
        _intervalCts?.Dispose();
        _intervalCts = null;
        try { _folderSynchronizer.FlushResumeCursor(); } catch { /* shutdown best-effort */ }
    }

    /// <summary>
    /// Pause interval AutoPush while Cloud delete (and mirror cleanup) runs so PushLocalChanges
    /// cannot recreate the soft-hidden Cloud tree from a still-present local mirror.
    /// </summary>
    public void SuspendMappedRootWatchers() => Interlocked.Increment(ref _cloudMutationSuspend);

    public void ResumeMappedRootWatchers()
    {
        if (Interlocked.Decrement(ref _cloudMutationSuspend) < 0)
            Interlocked.Exchange(ref _cloudMutationSuspend, 0);
    }

    /// <summary>
    /// Cancel in-flight exclusive Sync/AutoPush and wait until the lane is free so
    /// <c>DeleteLocalMirror</c> is not blocked by open file handles (AT-CFD-6 localGone).
    /// </summary>
    public async Task CancelAndWaitIdleAsync(TimeSpan timeout)
    {
        CancelExclusiveWork();
        var deadline = DateTime.UtcNow + (timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(5) : timeout);
        while (DateTime.UtcNow < deadline)
        {
            CancelExclusiveWork();
            if (Volatile.Read(ref _syncActive) == 0
                && await _syncMutex.WaitAsync(0).ConfigureAwait(false))
            {
                _syncMutex.Release();
                return;
            }

            await Task.Delay(40).ConfigureAwait(false);
        }

        // Best-effort: proceed even if Sync is sticky — DeleteLocalMirror retries soft-fail.
        CancelExclusiveWork();
    }

    /// <summary>
    /// BF1 user Cancel: stop exclusive Sync/Force, drop coalesced deferred work so Cancel does not
    /// immediately restart, wait idle. Does <strong>not</strong> prune or wipe local disk
    /// (AT-BF1-2 · Soft Ready EIN · NFR-SYNC-1).
    /// </summary>
    public async Task CancelUserCloudOpAsync(TimeSpan timeout)
    {
        Interlocked.Exchange(ref _deferredFullSync, 0);
        Interlocked.Exchange(ref _deferredFolderSync, 0);
        Interlocked.Exchange(ref _forcePreferred, 0);
        try { _folderSynchronizer.FlushResumeCursor(); } catch { /* persist then cancel */ }
        await CancelAndWaitIdleAsync(timeout).ConfigureAwait(false);
    }

    /// <summary>
    /// BF1 exclusive lane busy — Sync/Force/push holding the map, or Cloud mutation suspend.
    /// Soft-block concurrent Delete/Add (AT-BF1-6).
    /// </summary>
    public bool IsExclusiveLaneBusy =>
        Volatile.Read(ref _syncActive) != 0
        || Volatile.Read(ref _forcePreferred) != 0
        || Volatile.Read(ref _cloudMutationSuspend) > 0;

    public void RestartFileWatchers() { }

    public Task RunFolderSynchronizeAsync(Guid folderId, string localPath) =>
        RunFolderSynchronizeCoreAsync(folderId, localPath);

    /// <summary>
    /// Android parity: heal before exclusive/coalesce so remap persists even when Sync is deferred
    /// behind interval push (installed FAIL 1.0.84 — Uploading… held lane, heal never ran).
    /// </summary>
    private async Task RunFolderSynchronizeCoreAsync(Guid folderId, string localPath)
    {
        if (EnsureAuthenticatedForSync())
            await HealSameNamedMappingsAsync(CancellationToken.None).ConfigureAwait(false);

        var current = _syncMappings.FirstOrDefault(m =>
            !string.IsNullOrWhiteSpace(m.LocalPath)
            && string.Equals(
                Path.GetFullPath(m.LocalPath),
                Path.GetFullPath(localPath),
                StringComparison.OrdinalIgnoreCase));
        var syncId = current?.CloudFolderId ?? folderId;
        var syncPath = current?.LocalPath ?? localPath;

        if (Volatile.Read(ref _forcePreferred) != 0)
        {
            // Force owns the lane — queue folder Sync without cancelling Force.
            QueueDeferredFolder(syncId, syncPath);
            return;
        }

        if (Volatile.Read(ref _syncActive) != 0)
        {
            // SRC1: same mapped root already running — coalesce, do not cancel+restart.
            if (SameMappedRootIsRunning(syncId, syncPath))
            {
                QueueDeferredFolder(syncId, syncPath);
                return;
            }

            // User asked for a different mapping. Persist happens on exclusive cancel;
            // do not escalate to SynchronizeAll — on 1.0.76 cancel+all-maps WalkRemote
            // across ~15 roots never stamped LastSync within 15m.
            RequestDeferredFolderAndCancelExclusiveWork(syncId, syncPath);
            return;
        }
        await RunExclusiveAsync(
            ct => SynchronizeFolderBodyAsync(syncId, syncPath, ct, healAlreadyDone: true),
            budget: null).ConfigureAwait(false);
    }

    public void StartManualSync(CloudSyncMapping mapping)
    {
        _ = Task.Run(() => RunFolderSynchronizeAsync(mapping.CloudFolderId, mapping.LocalPath));
    }

    public void StartForcePush(CloudSyncMapping mapping)
    {
        _ = Task.Run(() => RunForceExclusiveAsync(async ct =>
        {
            if (!EnsureAuthenticatedForSync()) return;
            // Heal before Force work (and before any deferred Sync drain) so remap is on disk.
            await HealSameNamedMappingsAsync(ct).ConfigureAwait(false);
            var current = ResolveMappingAfterHeal(mapping);
            if (current == null) return;
            var ok = await _folderSynchronizer.ForcePushAsync(
                current,
                s => _ = MarshalFireAndForget(() => _setStatus(s)),
                _syncFullErrorReporter,
                _onAuthRequired,
                ct);
            // Reload after exclusive release (RunForceExclusiveAsync).
            if (ok)
                await NotifyDataChangedAsync();
            _onSyncCompleted?.Invoke();
        }));
    }

    public void StartForcePull(CloudSyncMapping mapping)
    {
        _ = Task.Run(() => RunForceExclusiveAsync(async ct =>
        {
            if (!EnsureAuthenticatedForSync()) return;
            await HealSameNamedMappingsAsync(ct).ConfigureAwait(false);
            var current = ResolveMappingAfterHeal(mapping);
            if (current == null) return;
            await _folderSynchronizer.ForcePullAsync(
                current,
                s => _ = MarshalFireAndForget(() => _setStatus(s)),
                _syncFullErrorReporter,
                _onAuthRequired,
                ct);
            // Reload after exclusive release (RunForceExclusiveAsync).
            _onSyncCompleted?.Invoke();
        }));
    }

    /// <summary>Full reconcile (startup / SignalR). If busy, coalesce one deferred full after current finishes (and cancel interval push).</summary>
    public Task SynchronizeAllMappedAsync() => RequestFullSyncAsync();

    /// <summary>
    /// Android <c>requestFullSync</c> parity: heal <em>before</em> exclusive/coalesce so prefer-populated
    /// remap is persisted even when reconcile is deferred behind interval Uploading…
    /// </summary>
    public Task RequestFullSyncAsync() => RequestFullSyncCoreAsync();

    private async Task RequestFullSyncCoreAsync()
    {
        if (EnsureAuthenticatedForSync())
        {
            // LFB1: first-root local status before same-named heal HTTP. Installed 1.2.107
            // cold start stayed generic Syncing… with an empty Sync log while heal GetEntities
            // ignored the 12s CancelAfter and ran for minutes.
            if (Volatile.Read(ref _forcePreferred) == 0 && Volatile.Read(ref _syncActive) == 0)
            {
                _folderSynchronizer.PrimeColdStartLocalStatus(
                    _syncMappings.ToList(),
                    msg => { _ = MarshalFireAndForget(() => _setStatus(msg)); });
            }

            await HealSameNamedMappingsAsync(CancellationToken.None).ConfigureAwait(false);
        }

        if (Volatile.Read(ref _forcePreferred) != 0)
        {
            // Force wins — coalesce one full after Force releases (Android SyncFlight.deferredFull).
            Interlocked.Exchange(ref _deferredFullSync, 1);
            return;
        }

        if (Volatile.Read(ref _syncActive) != 0)
        {
            // Coalesce: cancel budgeted push only. Never abort an in-flight unlimited
            // reconcile just to restart SynchronizeAll from zero (1.0.76 LastSync hang class).
            // Heal already ran above — map file is correct even while Uploading… continues.
            Interlocked.Exchange(ref _deferredFullSync, 1);
            CancelBudgetedExclusiveOnly();
            return;
        }
        await RunExclusiveAsync(
            ct => SynchronizeAllBodyAsync(ct, healAlreadyDone: true),
            budget: null).ConfigureAwait(false);
    }

    /// <summary>Local-only push (interval / note save). Skips entirely if sync is already running or full sync is deferred.</summary>
    public Task RequestLocalPushAsync()
    {
        if (Volatile.Read(ref _forcePreferred) != 0)
            return Task.CompletedTask;
        if (Volatile.Read(ref _syncActive) != 0)
            return Task.CompletedTask;
        if (Volatile.Read(ref _deferredFullSync) != 0)
            return Task.CompletedTask;
        if (Volatile.Read(ref _deferredFolderSync) != 0)
            return Task.CompletedTask;
        return PushLocalChangesAllAsync(notifyIfUploaded: true, budget: AutoPushBudget);
    }

    private void QueueDeferredFolder(Guid folderId, string localPath)
    {
        lock (_deferredFolderGate)
        {
            _deferredFolderId = folderId;
            _deferredFolderPath = localPath;
        }
        Interlocked.Exchange(ref _deferredFolderSync, 1);
    }

    private bool SameMappedRootIsRunning(Guid folderId, string localPath)
    {
        var current = _folderSynchronizer.CurrentMappingId;
        if (string.IsNullOrWhiteSpace(current))
            return false;
        if (string.Equals(current, folderId.ToString("N"), StringComparison.OrdinalIgnoreCase))
            return true;
        var match = _syncMappings.FirstOrDefault(m =>
            !string.IsNullOrWhiteSpace(m.LocalPath)
            && string.Equals(
                Path.GetFullPath(m.LocalPath),
                Path.GetFullPath(localPath),
                StringComparison.OrdinalIgnoreCase));
        return match != null
               && string.Equals(current, match.CloudFolderId.ToString("N"), StringComparison.OrdinalIgnoreCase);
    }

    private void RequestDeferredFolderAndCancelExclusiveWork(Guid folderId, string localPath)
    {
        QueueDeferredFolder(folderId, localPath);
        // SRC1: persist interrupted cursor via exclusive cancel; requested root runs next.
        _folderSynchronizer.FlushResumeCursor();
        CancelExclusiveWork();
    }

    private void CancelBudgetedExclusiveOnly()
    {
        if (Volatile.Read(ref _budgetedExclusive) == 0) return;
        CancelExclusiveWork();
    }

    private void CancelExclusiveWork()
    {
        try { _exclusiveWorkCts?.Cancel(); }
        catch { /* ignore */ }
    }

    /// <summary>Android SyncFlight.preemptExclusiveForForce — mark preferred and cancel lane holder.</summary>
    private void PreemptExclusiveForForce()
    {
        Interlocked.Exchange(ref _forcePreferred, 1);
        try { _folderSynchronizer.FlushResumeCursor(); } catch { /* persist then preempt */ }
        CancelExclusiveWork();
    }

    private Task PushLocalChangesAllAsync(bool notifyIfUploaded, TimeSpan? budget)
    {
        if (Volatile.Read(ref _cloudMutationSuspend) > 0)
            return Task.CompletedTask;

        // Near-empty / empty meta heal cannot finish under AutoPushBudget=60s (WalkRemote alone
        // exceeds it on MyNotesFolder). Divert to unlimited full Sync before taking the lane so
        // Uploading… → Upload paused. cannot starve Bootstrap/inventory seed (1.0.120 FAIL).
        if (budget is { } b && b > TimeSpan.Zero
            && _folderSynchronizer.AnyMappingNeedsRemoteBootstrap(_syncMappings))
        {
            return RequestFullSyncAsync();
        }

        // Bytes off: metadata Sync still runs (AT-LFB1-6). AutoPush would skip the pipeline.
        if (!_folderSynchronizer.FileBytesEnabled())
            return RequestFullSyncAsync();

        return RunExclusiveAsync(async ct =>
        {
            if (Volatile.Read(ref _cloudMutationSuspend) > 0) return;
            if (!EnsureAuthenticatedForSync()) return;
            var applied = await _folderSynchronizer.PushLocalChangesAllAsync(
                _syncMappings.ToList(),
                msg => { _ = MarshalFireAndForget(() => _setStatus(msg)); },
                _syncFullErrorReporter,
                () => _ = MarshalFireAndForget(() => _onAuthRequired?.Invoke()),
                ct);

            // Reload after exclusive release (RunExclusiveAsync) — live FAIL 1.0.87
            // FORCE_NO_PROGRESS: MyNotesFolder GetEntities paint held the mutex after Uploading
            // finished, so Force stayed on Waiting for sync lock… then listing Ready wiped it.

            if (notifyIfUploaded && applied > 0)
                await NotifyDataChangedAsync();

            try { _onSyncCompleted?.Invoke(); }
            catch { /* ignore */ }
        }, budget);
    }

    /// <summary>
    /// Force Download/Upload: preempt Sync holder, bound-wait for the mutex, run work, then clear preferred
    /// so deferred full/folder drains can proceed on this same exclusive hold.
    /// </summary>
    private async Task RunForceExclusiveAsync(Func<CancellationToken, Task> work)
    {
        PreemptExclusiveForForce();
        _ = MarshalFireAndForget(() => _setStatus("Waiting for sync lock…"));
        if (!await TryAcquireMutexForForceAsync().ConfigureAwait(false))
        {
            Interlocked.Exchange(ref _forcePreferred, 0);
            _ = MarshalFireAndForget(() => _setStatus("Timed out waiting for sync lock."));
            return;
        }

        Interlocked.Exchange(ref _syncActive, 1);
        var workCts = new CancellationTokenSource();
        Volatile.Write(ref _exclusiveWorkCts, workCts);
        try
        {
            try
            {
                await work(workCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Force cancelled (folder Sync after preferred cleared, or shut down).
            }

            // Force finished — allow deferred Sync drains on this hold (Android clearForcePreferred then deferredFull).
            Interlocked.Exchange(ref _forcePreferred, 0);
            await DrainDeferredWhileHoldingExclusiveAsync().ConfigureAwait(false);
            // LDS1: Force writes store + bytes; UI later paints the store. Do not LoadCurrent here.
        }
        finally
        {
            Interlocked.Exchange(ref _forcePreferred, 0);
            Interlocked.CompareExchange(ref _exclusiveWorkCts, null, workCts);
            workCts.Dispose();
            Interlocked.Exchange(ref _syncActive, 0);
            _syncMutex.Release();
        }
    }

    private async Task<bool> TryAcquireMutexForForceAsync()
    {
        var deadline = DateTime.UtcNow + ForceAcquireTimeout;
        while (DateTime.UtcNow < deadline)
        {
            CancelExclusiveWork();
            if (await _syncMutex.WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false))
                return true;
        }

        CancelExclusiveWork();
        return await _syncMutex.WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
    }

    private async Task RunExclusiveAsync(Func<CancellationToken, Task> work, TimeSpan? budget)
    {
        // Only one sync at a time. Disk access is serialized per file by MappedFolderIoGate inside
        // SyncEngine — holding that gate here blocked note loads for the whole sync (network included).
        await _syncMutex.WaitAsync().ConfigureAwait(false);
        // Race with Force: interval/push may Win the mutex right after a preempted holder
        // releases — yield immediately so TryAcquireMutexForForceAsync can proceed.
        if (Volatile.Read(ref _forcePreferred) != 0)
        {
            _syncMutex.Release();
            return;
        }

        Interlocked.Exchange(ref _syncActive, 1);
        var workCts = new CancellationTokenSource();
        Volatile.Write(ref _exclusiveWorkCts, workCts);
        CancellationTokenSource? linked = null;
        var budgeted = budget is { } b0 && b0 > TimeSpan.Zero;
        if (budgeted)
            Interlocked.Exchange(ref _budgetedExclusive, 1);
        try
        {
            var ct = workCts.Token;
            if (budgeted)
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(workCts.Token);
                linked.CancelAfter(budget!.Value);
                ct = linked.Token;
            }

            try
            {
                await work(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Preempted by folder/Force/auto-push budget — drain deferred below unless Force preferred.
            }

            // Force wants the lane: leave deferred flags set and release so Force can acquire promptly.
            if (Volatile.Read(ref _forcePreferred) != 0)
                return;

            await DrainDeferredWhileHoldingExclusiveAsync().ConfigureAwait(false);
            // LDS1 AT-LDS1-3: exclusive Sync must not marshal LoadCurrent / tree rebuild.
        }
        finally
        {
            linked?.Dispose();
            if (budgeted)
                Interlocked.Exchange(ref _budgetedExclusive, 0);
            Interlocked.CompareExchange(ref _exclusiveWorkCts, null, workCts);
            workCts.Dispose();
            Interlocked.Exchange(ref _syncActive, 0);
            _syncMutex.Release();
        }
    }

    /// <summary>
    /// UI folder paint after exclusive work. Skipped while Force owns the lane so listing
    /// Ready/Loading cannot mask Waiting for sync lock… / Force download… (1.0.87).
    /// </summary>
    private Task ReloadCurrentFolderIfForceIdleAsync()
    {
        if (Volatile.Read(ref _forcePreferred) != 0)
            return Task.CompletedTask;
        return MarshalAsync(_reloadCurrentFolderAsync);
    }

    private async Task WaitGuardBeforePassAsync(CancellationToken ct)
    {
        var delay = MappedSyncGuard.DelayBeforeNextPass(
            _lastPassStartedUtc, _lastPassFinishedUtc, _lastPassMapCount, DateTime.UtcNow);
        if (delay <= TimeSpan.Zero)
            return;
        await Task.Delay(delay, ct).ConfigureAwait(false);
    }

    private void StampPassFinished(DateTime startedUtc, int mappingCount)
    {
        _lastPassStartedUtc = startedUtc;
        _lastPassFinishedUtc = DateTime.UtcNow;
        _lastPassMapCount = mappingCount;
    }

    private async Task DrainDeferredWhileHoldingExclusiveAsync()
    {
        // Prefer user-requested folder Sync (LastSync for that map) before coalesced all-maps.
        while (Interlocked.Exchange(ref _deferredFolderSync, 0) == 1)
        {
            if (Volatile.Read(ref _forcePreferred) != 0)
            {
                Interlocked.Exchange(ref _deferredFolderSync, 1);
                return;
            }

            Guid folderId;
            string localPath;
            lock (_deferredFolderGate)
            {
                folderId = _deferredFolderId;
                localPath = _deferredFolderPath;
            }

            var folderCts = new CancellationTokenSource();
            Volatile.Write(ref _exclusiveWorkCts, folderCts);
            try
            {
                await SynchronizeFolderBodyAsync(folderId, localPath, folderCts.Token, healAlreadyDone: false)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Newer folder/full/Force request may re-queue below.
            }
            finally
            {
                Interlocked.CompareExchange(ref _exclusiveWorkCts, null, folderCts);
                folderCts.Dispose();
            }

            if (Volatile.Read(ref _forcePreferred) != 0)
                return;
        }

        while (Interlocked.Exchange(ref _deferredFullSync, 0) == 1)
        {
            if (Volatile.Read(ref _forcePreferred) != 0)
            {
                Interlocked.Exchange(ref _deferredFullSync, 1);
                return;
            }

            // Fresh CTS — push workCts is already cancelled; do not run reconcile on a
            // cancelled token (would sticky-fail before LastSync) or leave exclusive CTS stale.
            var fullCts = new CancellationTokenSource();
            Volatile.Write(ref _exclusiveWorkCts, fullCts);
            try
            {
                // Heal again on drain — covers deferred set without prior eager heal (Force path).
                await SynchronizeAllBodyAsync(fullCts.Token, healAlreadyDone: false).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Coalesced cancel from a newer folder Sync / Force — loop may run folder drain again.
            }
            finally
            {
                Interlocked.CompareExchange(ref _exclusiveWorkCts, null, fullCts);
                fullCts.Dispose();
            }

            if (Volatile.Read(ref _forcePreferred) != 0)
                return;

            // Folder Sync requested while draining full — run it before exiting the lane.
            while (Interlocked.Exchange(ref _deferredFolderSync, 0) == 1)
            {
                if (Volatile.Read(ref _forcePreferred) != 0)
                {
                    Interlocked.Exchange(ref _deferredFolderSync, 1);
                    return;
                }

                Guid folderId;
                string localPath;
                lock (_deferredFolderGate)
                {
                    folderId = _deferredFolderId;
                    localPath = _deferredFolderPath;
                }

                var folderCts = new CancellationTokenSource();
                Volatile.Write(ref _exclusiveWorkCts, folderCts);
                try
                {
                    await SynchronizeFolderBodyAsync(folderId, localPath, folderCts.Token, healAlreadyDone: false)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // ignore
                }
                finally
                {
                    Interlocked.CompareExchange(ref _exclusiveWorkCts, null, folderCts);
                    folderCts.Dispose();
                }

                if (Volatile.Read(ref _forcePreferred) != 0)
                    return;
            }
        }
    }

    private async Task SynchronizeAllBodyAsync(CancellationToken ct, bool healAlreadyDone = false)
    {
        if (!EnsureAuthenticatedForSync()) return;
        if (!healAlreadyDone)
            await HealSameNamedMappingsAsync(ct).ConfigureAwait(false);

        await WaitGuardBeforePassAsync(ct).ConfigureAwait(false);
        var startedUtc = DateTime.UtcNow;
        var mapCount = _syncMappings.Count(m =>
            !string.IsNullOrWhiteSpace(m.LocalPath) && Directory.Exists(m.LocalPath));
        await _folderSynchronizer.SynchronizeAllAsync(
            _syncMappings.ToList(),
            msg => { _ = MarshalFireAndForget(() => _setStatus(msg)); },
            _syncFullErrorReporter,
            () => _ = MarshalFireAndForget(() => _onAuthRequired?.Invoke()),
            ct);
        StampPassFinished(startedUtc, mapCount);

        // Reload after exclusive release — see RunExclusiveAsync / FORCE_NO_PROGRESS 1.0.87.

        try { _onSyncCompleted?.Invoke(); }
        catch { /* ignore notifier errors */ }
    }

    private async Task SynchronizeFolderBodyAsync(
        Guid folderId,
        string localPath,
        CancellationToken ct,
        bool healAlreadyDone = false)
    {
        if (!EnsureAuthenticatedForSync()) return;
        if (!healAlreadyDone)
            await HealSameNamedMappingsAsync(ct).ConfigureAwait(false);
        var healedId = folderId;
        var healedPath = localPath;
        var byLocal = _syncMappings.FirstOrDefault(m =>
            !string.IsNullOrWhiteSpace(m.LocalPath)
            && string.Equals(
                Path.GetFullPath(m.LocalPath),
                Path.GetFullPath(localPath),
                StringComparison.OrdinalIgnoreCase));
        if (byLocal != null)
        {
            healedId = byLocal.CloudFolderId;
            healedPath = byLocal.LocalPath;
        }

        await WaitGuardBeforePassAsync(ct).ConfigureAwait(false);
        var startedUtc = DateTime.UtcNow;
        await _folderSynchronizer.SynchronizeAsync(
            healedId,
            healedPath,
            msg => { _ = MarshalFireAndForget(() => _setStatus(msg)); },
            _syncFullErrorReporter,
            () => _ = MarshalFireAndForget(() => _onAuthRequired?.Invoke()),
            mappedLocalRootPath: healedPath,
            cancellationToken: ct);
        StampPassFinished(startedUtc, mappingCount: 1);

        // Reload after exclusive release — see RunExclusiveAsync / FORCE_NO_PROGRESS 1.0.87.

        try { _onSyncCompleted?.Invoke(); }
        catch { /* ignore */ }
    }

    /// <summary>
    /// Android parity: heal before Sync/Force so twin maps converge on prefer-populated id.
    /// Persist to store <em>before</em> dispatcher UI collection update — installed FAIL 1.0.84
    /// class where runner remapped but cloud-sync-mappings.json stayed on the empty twin.
    /// </summary>
    private async Task HealSameNamedMappingsAsync(CancellationToken ct)
    {
        if (_syncStore == null || _syncMappings.Count == 0) return;
        var userRaw = _getUserId();
        if (string.IsNullOrWhiteSpace(userRaw) || !Guid.TryParse(userRaw, out var userId) || userId == Guid.Empty)
            return;
        try
        {
            var snapshot = _syncMappings.ToList();
            using var healCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Installed 1.2.99 cold start stayed generic Syncing… ~90s before the first root.
            healCts.CancelAfter(SameNamedHealTimeoutForTests);
            var result = await _healRunner.TryHealAsync(snapshot, userId, healCts.Token).ConfigureAwait(false);
            if (result is null) return;
            var healed = result.Value.Healed.ToList();
            // Disk first — do not wait on dispatcher for the durable remap.
            _syncStore.Save(healed);
            void ApplyUi()
            {
                _syncMappings.Clear();
                foreach (var m in healed)
                    _syncMappings.Add(m);
            }

            if (_dispatcher != null)
                await _dispatcher.InvokeAsync(ApplyUi);
            else
                ApplyUi();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine("same-named heal timed out; mapped Sync continues.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"same-named heal soft-fail: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private CloudSyncMapping? ResolveMappingAfterHeal(CloudSyncMapping requested)
    {
        var byLocal = _syncMappings.FirstOrDefault(m =>
            !string.IsNullOrWhiteSpace(m.LocalPath)
            && !string.IsNullOrWhiteSpace(requested.LocalPath)
            && string.Equals(
                Path.GetFullPath(m.LocalPath),
                Path.GetFullPath(requested.LocalPath),
                StringComparison.OrdinalIgnoreCase));
        if (byLocal != null) return byLocal;
        return _syncMappings.FirstOrDefault(m => m.CloudFolderId == requested.CloudFolderId)
               ?? requested;
    }

    private async Task NotifyDataChangedAsync()
    {
        var userId = _getUserId();
        if (string.IsNullOrEmpty(userId)) return;
        try
        {
            await _api.SendRealtimeCommandAsync("data_changed", userId, new { source = "cloud_sync" });
        }
        catch
        {
            // Non-fatal — other devices will catch up on next full sync / interval.
        }
    }

    private bool EnsureAuthenticatedForSync()
    {
        if (_isAuthenticated()) return true;
        _ = MarshalFireAndForget(() =>
        {
            _setStatus("Please log in.");
            _onAuthRequired?.Invoke();
        });
        return false;
    }

    private Task MarshalAsync(Func<Task> action)
    {
        if (_dispatcher == null || _dispatcher.CheckAccess())
            return action();
        // LFB1: Background so expand/nav Input runs while post-Sync listing reloads.
        return _dispatcher.InvokeAsync(action, FolderTreeLocalStore.ReloadPriority).Task.Unwrap();
    }

    private Task MarshalFireAndForget(Action action)
    {
        if (_dispatcher == null || _dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        return _dispatcher.InvokeAsync(action, FolderTreeLocalStore.ReloadPriority).Task;
    }

    /// <summary>Test observation: exclusive lane currently held.</summary>
    internal bool IsSyncActiveForTests => Volatile.Read(ref _syncActive) != 0;

    /// <summary>Test observation: Cloud mutation suspend (delete) count.</summary>
    internal bool IsCloudMutationSuspendedForTests => Volatile.Read(ref _cloudMutationSuspend) > 0;

    /// <summary>Test observation: deferred full sync coalesced.</summary>
    internal bool HasDeferredFullSyncForTests => Volatile.Read(ref _deferredFullSync) != 0;

    /// <summary>Test observation: deferred per-folder Sync coalesced.</summary>
    internal bool HasDeferredFolderSyncForTests => Volatile.Read(ref _deferredFolderSync) != 0;

    /// <summary>Test observation: Force Download/Upload preferred over Sync.</summary>
    internal bool IsForcePreferredForTests => Volatile.Read(ref _forcePreferred) != 0;
}

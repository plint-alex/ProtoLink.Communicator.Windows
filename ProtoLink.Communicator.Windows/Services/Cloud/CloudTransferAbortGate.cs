using System.Collections.Concurrent;

namespace ProtoLink.Communicator.Windows.Services;

/// <summary>
/// CDC1 — process-wide abort set for in-flight Cloud byte upload/download by remote id.
/// Delete confirm registers known deleted ids; SyncEngine links per-item CTS and skips aborted work
/// (NFR-SYNC-1 soft-continue for siblings). Distinct from BF1 whole-lane CancelUserCloudOp.
/// </summary>
public static class CloudTransferAbortGate
{
    private static readonly ConcurrentDictionary<Guid, byte> Aborted = new();
    private static readonly ConcurrentDictionary<Guid, CancellationTokenSource> ItemCts = new();

    /// <summary>Mark ids aborted and cancel any linked in-flight item CTS (CDC1 at Delete confirm).</summary>
    public static void AbortTransfers(IEnumerable<Guid> remoteIds)
    {
        foreach (var id in remoteIds)
        {
            if (id == Guid.Empty) continue;
            Aborted[id] = 1;
            if (ItemCts.TryGetValue(id, out var cts))
            {
                try { cts.Cancel(); }
                catch (ObjectDisposedException) { /* raced dispose */ }
            }
        }
    }

    public static bool IsAborted(Guid remoteId) =>
        remoteId != Guid.Empty && Aborted.ContainsKey(remoteId);

    /// <summary>
    /// Link a transfer to the abort gate + parent token. Dispose to unregister.
    /// If already aborted, the returned token is cancelled immediately.
    /// </summary>
    public static ItemTransferLease BeginItem(Guid remoteId, CancellationToken parentCt)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(parentCt);
        if (remoteId != Guid.Empty)
        {
            ItemCts[remoteId] = linked;
            if (Aborted.ContainsKey(remoteId))
            {
                try { linked.Cancel(); }
                catch (ObjectDisposedException) { /* ignore */ }
            }
        }

        return new ItemTransferLease(remoteId, linked);
    }

    /// <summary>Drop aborted marks after DeleteEntity + purge (optional; deleted set also covers).</summary>
    public static void ClearAborted(IEnumerable<Guid> remoteIds)
    {
        foreach (var id in remoteIds)
            Aborted.TryRemove(id, out _);
    }

    /// <summary>Test-only: clear singleton leftovers between unit tests.</summary>
    internal static void ResetForTests()
    {
        Aborted.Clear();
        foreach (var kv in ItemCts)
        {
            try { kv.Value.Dispose(); } catch { /* ignore */ }
        }
        ItemCts.Clear();
    }

    public sealed class ItemTransferLease : IDisposable
    {
        private readonly Guid _remoteId;
        private readonly CancellationTokenSource _cts;
        private int _disposed;

        internal ItemTransferLease(Guid remoteId, CancellationTokenSource cts)
        {
            _remoteId = remoteId;
            _cts = cts;
        }

        public CancellationToken Token => _cts.Token;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (_remoteId != Guid.Empty
                && ItemCts.TryGetValue(_remoteId, out var current)
                && ReferenceEquals(current, _cts))
            {
                ItemCts.TryRemove(_remoteId, out _);
            }
            _cts.Dispose();
        }
    }
}

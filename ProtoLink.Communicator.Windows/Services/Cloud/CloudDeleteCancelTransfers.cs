using System.IO;
using ProtoLink.Communicator.Windows.Services.Sync;

namespace ProtoLink.Communicator.Windows.Services;

/// <summary>
/// CDC1 pure helpers — which incomplete locals to discard when Delete aborts transfers.
/// Never whole-tree wipe; Soft Ready / NFR-SYNC-1 sibling safety.
/// </summary>
public static class CloudDeleteCancelTransfers
{
    /// <summary>
    /// Incomplete download partial for an aborted id: local file exists while meta still awaits
    /// bytes (Transferring / Pending meta). Complete Synced files are left for mirror purge after
    /// DeleteEntity — do not treat them as discardable partials.
    /// </summary>
    public static bool ShouldDiscardIncompletePartial(
        bool isFolder,
        string? syncPhase,
        bool localFileExists)
    {
        if (isFolder) return false;
        if (!localFileExists) return false;
        return CloudItemSyncStatus.IsAwaitingLocalBytes(syncPhase);
    }

    /// <summary>
    /// Skip SyncEngine upload/download for this remote id after Delete confirm abort.
    /// </summary>
    public static bool ShouldSkipTransfer(Guid remoteId, Func<Guid, bool> isAborted) =>
        remoteId != Guid.Empty && isAborted(remoteId);

    /// <summary>
    /// Discard incomplete partials for aborted download ids under one mapping root.
    /// Returns discarded relative paths (for tests / diagnostics). Sibling files untouched.
    /// </summary>
    public static IReadOnlyList<string> DiscardIncompletePartialsForIds(
        string localRootPath,
        IEnumerable<(Guid RemoteId, string RelativePath, bool IsFolder, string? SyncPhase)> rows,
        IReadOnlyCollection<Guid> abortedIds,
        Action<string>? deleteFile = null)
    {
        var aborted = abortedIds as HashSet<Guid> ?? abortedIds.ToHashSet();
        var discarded = new List<string>();
        Action<string> delete = deleteFile ?? DefaultDeleteFile;

        foreach (var row in rows)
        {
            if (!aborted.Contains(row.RemoteId)) continue;
            var full = Path.Combine(
                localRootPath,
                (row.RelativePath ?? "").Replace('/', Path.DirectorySeparatorChar));
            var exists = File.Exists(full);
            if (!ShouldDiscardIncompletePartial(row.IsFolder, row.SyncPhase, exists))
                continue;
            delete(full);
            discarded.Add(SyncPathUtil.Normalize(row.RelativePath ?? ""));
        }

        return discarded;
    }

    private static void DefaultDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { /* soft — mirror purge later */ }
        catch (UnauthorizedAccessException) { /* soft */ }
    }
}

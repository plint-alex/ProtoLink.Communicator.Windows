namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// SFC1 — ordinary Sync under a map settles local descendants to Both (or honest unfinished).
/// Bounded multi-pass so missing-parent / listing-fail Skips can unlock after parents land;
/// stagnant RemainingUnset stays LocalOnly for UAM1/CMS1 honesty (not fake Synced).
/// </summary>
public static class SyncFolderCompleteSettle
{
    /// <summary>Max ApplyLocal passes per mapping per Sync/Push (depth unlock + one listing retry).</summary>
    public const int MaxLocalSettlePasses = 8;

    public readonly record struct PassResult(int Applied, int RemainingUnsetLocal, int RetriableSkips);

    /// <summary>
    /// Paths that already carry a Cloud RemoteId. LFB1 unbound LocalOnly inventory rows
    /// must not count as settled leftover binds.
    /// </summary>
    public static IEnumerable<string> BoundMetaRelativePaths(IEnumerable<SyncItemMeta> meta) =>
        meta.Where(m => m.RemoteId != Guid.Empty).Select(m => m.RelativePath);

    /// <summary>
    /// Count snap paths that still lack sync-meta after a pass (lasting LocalOnly candidates).
    /// </summary>
    public static int CountUnsetLocalPaths(
        IEnumerable<string> localRelativePaths,
        IEnumerable<string> metaRelativePaths)
    {
        var meta = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in metaRelativePaths)
        {
            var n = SyncPathUtil.Normalize(m ?? "");
            if (n.Length > 0)
                meta.Add(n);
        }

        var unset = 0;
        foreach (var p in localRelativePaths)
        {
            var n = SyncPathUtil.Normalize(p ?? "");
            if (n.Length == 0) continue;
            if (!meta.Contains(n))
                unset++;
        }

        return unset;
    }

    /// <summary>
    /// After a settle pass, run another when work applied (children may unlock) or once when
    /// retriable Skips remain (missing parent / sibling listing fail). WouldCollapse-only
    /// residue does not loop — honest LocalOnly / UAM1.
    /// </summary>
    public static bool ShouldRunAnotherPass(int nextPassIndex, PassResult last)
    {
        if (last.RemainingUnsetLocal <= 0)
            return false;
        if (nextPassIndex >= MaxLocalSettlePasses)
            return false;
        if (last.Applied > 0)
            return true;
        // One listing / missing-parent retry after the first pass only.
        if (last.RetriableSkips > 0 && nextPassIndex == 1)
            return true;
        return false;
    }
}

namespace LocalFolderTreeSpike;

/// <summary>
/// LFS1 local-first order: paint saved local metadata → local scan/update → cloud reconcile → LBS1 byte apply.
/// Serial: caller must hold <see cref="SerialUpdateGuard"/>.
/// </summary>
public sealed class LocalFirstUpdatePipeline
{
    public const string PhaseLocalPaint = "local-paint";
    public const string PhaseLocalScan = "local-scan";
    public const string PhaseCloudReconcile = "cloud-reconcile";
    public const string PhaseByteApply = "byte-apply";

    public IReadOnlyList<string> PhaseLog => _phaseLog;

    private readonly List<string> _phaseLog = new();

    /// <summary>Cold-start / first paint from persisted store — no cloud.</summary>
    public LocalSpikeStateDocument PaintLocalFirst(LocalSpikeStateDocument loaded)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        SpikeStatusChrome.ApplyAll(loaded);
        Mark(loaded, PhaseLocalPaint);
        return loaded;
    }

    public LocalSpikeStateDocument RunLocalScan(
        IEnumerable<string> rootPaths,
        LocalSpikeStateDocument previous,
        DateTimeOffset? now = null,
        ICollection<string>? softFailures = null)
    {
        ArgumentNullException.ThrowIfNull(rootPaths);
        ArgumentNullException.ThrowIfNull(previous);

        var scanned = LocalSpikeScanner.Scan(rootPaths, previous, now, softFailures);
        // Preserve phase log across scan clone.
        scanned.PhaseLog = previous.PhaseLog.ToList();
        scanned.LastPaintPhase = previous.LastPaintPhase;
        SpikeStatusChrome.ApplyAll(scanned);
        Mark(scanned, PhaseLocalScan);
        return scanned;
    }

    public LocalSpikeStateDocument RunCloudReconcile(
        LocalSpikeStateDocument local,
        string rootPath,
        IReadOnlyList<CloudFileSnapshot> cloudFiles,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(local);
        var next = CloudBytePlanReconciler.Reconcile(local, cloudFiles, rootPath, now);
        next.PhaseLog = local.PhaseLog.ToList();
        next.LastPaintPhase = local.LastPaintPhase;
        Mark(next, PhaseCloudReconcile);
        return next;
    }

    /// <summary>LBS1: execute BytePlan Add/Update/Remove after Soft Ready reconcile (same serial update).</summary>
    public LocalSpikeStateDocument RunBytePlanApply(
        LocalSpikeStateDocument local,
        string rootPath,
        IReadOnlyList<CloudFileSnapshot> cloudFiles,
        DateTimeOffset? now = null,
        ICollection<string>? softFailures = null)
    {
        ArgumentNullException.ThrowIfNull(local);
        var next = BytePlanApplier.Apply(local, cloudFiles, rootPath, now, softFailures);
        next.PhaseLog = local.PhaseLog.ToList();
        next.LastPaintPhase = local.LastPaintPhase;
        Mark(next, PhaseByteApply);
        return next;
    }

    private void Mark(LocalSpikeStateDocument doc, string phase)
    {
        _phaseLog.Add(phase);
        doc.PhaseLog.Add(phase);
        doc.LastPaintPhase = phase;
    }
}

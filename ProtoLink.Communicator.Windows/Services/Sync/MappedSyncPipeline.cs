namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>LFB1 per-root Sync steps. File bytes stay last and can be disabled.</summary>
public enum MappedSyncPipelineStep
{
    LocalStore = 1,
    CloudMeta = 2,
    FileBytes = 3
}

/// <summary>
/// LFB1 guard: delay the next pass when there are no mapped folders or a pass finishes too quickly.
/// </summary>
public static class MappedSyncGuard
{
    public static readonly TimeSpan MinPassDuration = TimeSpan.FromSeconds(2);

    public static TimeSpan RemainingDelay(DateTime startedUtc, DateTime finishedUtc, int mappingCount)
    {
        if (mappingCount <= 0)
            return MinPassDuration;
        var elapsed = finishedUtc - startedUtc;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        return elapsed < MinPassDuration ? MinPassDuration - elapsed : TimeSpan.Zero;
    }

    /// <summary>Wait before the next pass so a fast/empty pass cannot spin. Does not hold the Sync lane after a pass.</summary>
    public static TimeSpan DelayBeforeNextPass(
        DateTime lastStartedUtc,
        DateTime lastFinishedUtc,
        int lastMappingCount,
        DateTime nowUtc)
    {
        if (lastFinishedUtc == DateTime.MinValue)
            return TimeSpan.Zero;
        var need = RemainingDelay(lastStartedUtc, lastFinishedUtc, lastMappingCount);
        var since = nowUtc - lastFinishedUtc;
        if (since < TimeSpan.Zero)
            since = TimeSpan.Zero;
        return since < need ? need - since : TimeSpan.Zero;
    }
}

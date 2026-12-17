namespace LocalFolderTreeSpike;

/// <summary>
/// Ensures only one state/tree update runs at a time. Next cadence tick is skipped while busy.
/// </summary>
public sealed class SerialUpdateGuard
{
    private int _running;

    public bool IsRunning => Volatile.Read(ref _running) == 1;

    /// <summary>Returns true if this caller acquired the guard and may run an update.</summary>
    public bool TryBegin() => Interlocked.CompareExchange(ref _running, 1, 0) == 0;

    public void End() => Interlocked.Exchange(ref _running, 0);
}

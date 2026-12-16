namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// SMP1 Phase 2: Folders-tree / sync status chrome refreshes in sequence — start the next
/// update only after the previous completes (coalesce overlapping requests into one follow-up).
/// Parallel byte IO stays OK; this serializes stamp+rebuild only.
/// </summary>
public static class FolderTreeStatusCadence
{
    public static void Run(ref bool busy, ref bool queued, Action update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (busy)
        {
            queued = true;
            return;
        }

        busy = true;
        try
        {
            do
            {
                queued = false;
                update();
            } while (queued);
        }
        finally
        {
            busy = false;
        }
    }
}

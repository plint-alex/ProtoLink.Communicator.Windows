namespace ProtoLink.Communicator.Windows.Services;

/// <summary>
/// Decision BF1 / BF1-R — big-folder Cloud Sync/Delete/Add/Map exclusive control chrome helpers.
/// Cancel leaves local disk intact; Retry must not wipe already-local success (NFR-SYNC-1 · Soft Ready EIN).
/// </summary>
public static class CloudBigFolderOpControl
{
    public const string CancellingStatus = "Cancelling…";
    public const string CancelledStatus = "Cancelled";
    public const string MappingStatus = "Mapping…";
    public const string SoftBlockBusyMessage =
        "Cloud op in progress — Cancel or wait before Sync/Delete/Add/Map.";

    /// <summary>
    /// Known-subtree size above this uses progressive DeleteEntity (avoid single Api cascade
    /// past interactive HttpClient timeout on MyNotesFolder-class trees).
    /// </summary>
    public const int ProgressiveDeleteKnownThreshold = 12;

    /// <summary>In-flight Sync/Force/push/delete/map statuses that offer user Cancel.</summary>
    public static bool IsCancellableBusyStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return false;
        if (status.StartsWith("Cancelling", StringComparison.OrdinalIgnoreCase)) return false;
        return status.StartsWith("Syncing", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Uploading", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Full sync queued", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Waiting for sync lock", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Force download", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Force upload", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Deleting", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Mapping", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Mapped", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Failed / cancelled / timed-out statuses that offer Retry (re-Sync, no local wipe).</summary>
    public static bool IsRetryableStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return false;
        return status.Equals(CancelledStatus, StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Timed out waiting for sync lock", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Something went wrong", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Sync failed", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Force failed", StringComparison.OrdinalIgnoreCase);
    }

    public static bool ShouldUseProgressiveDelete(int knownSubtreeCount) =>
        knownSubtreeCount > ProgressiveDeleteKnownThreshold;

    /// <summary>Honest delete progress chrome (Deleting… / Deleting… 12/450).</summary>
    public static string FormatDeletingProgress(int done, int total)
    {
        if (total <= 0) return "Deleting…";
        var safeDone = Math.Clamp(done, 0, total);
        return $"Deleting… {safeDone}/{total}";
    }
}

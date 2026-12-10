namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// CMS1 EN labels + phase tokens for sync-meta / Cloud chrome.
/// Facts only — Cancel/Retry stay on BF1/CSB2 strip, not Entity/info.
/// </summary>
public static class CloudItemSyncStatus
{
    public const string PendingMeta = "Pending meta";
    public const string Transferring = "Transferring";
    public const string Synced = "Synced";
    public const string PendingDelete = "Pending delete";
    public const string Failed = "Failed";

    /// <summary>Durable SyncItemMeta.SyncPhase tokens (empty = legacy Synced).</summary>
    public const string PhasePendingMeta = "pending-meta";
    public const string PhaseTransferring = "transferring";
    public const string PhaseSynced = "synced";
    public const string PhasePendingDelete = "pending-delete";
    public const string PhaseFailed = "failed";

    public static string LabelForPhase(string? phase)
    {
        if (string.IsNullOrWhiteSpace(phase) ||
            string.Equals(phase, PhaseSynced, StringComparison.OrdinalIgnoreCase))
            return Synced;
        if (string.Equals(phase, PhasePendingMeta, StringComparison.OrdinalIgnoreCase))
            return PendingMeta;
        if (string.Equals(phase, PhaseTransferring, StringComparison.OrdinalIgnoreCase))
            return Transferring;
        if (string.Equals(phase, PhasePendingDelete, StringComparison.OrdinalIgnoreCase))
            return PendingDelete;
        if (string.Equals(phase, PhaseFailed, StringComparison.OrdinalIgnoreCase))
            return Failed;
        return Synced;
    }

    public static bool IsFullySynced(string? phase) =>
        string.IsNullOrWhiteSpace(phase) ||
        string.Equals(phase, PhaseSynced, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Meta row exists so Soft Ready can paint, but local bytes are not settled —
    /// must not classify as Local Removed → DeleteEntity.
    /// MSR1: sticky <see cref="PhaseFailed"/> must re-await materialize / repair
    /// (same class as Transferring) rather than lasting broken forever.
    /// </summary>
    public static bool IsAwaitingLocalBytes(string? phase) =>
        string.Equals(phase, PhasePendingMeta, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(phase, PhaseTransferring, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(phase, PhaseFailed, StringComparison.OrdinalIgnoreCase);

    public static bool ShowsUnsyncedAffordance(string? phase) =>
        !IsFullySynced(phase);

    /// <summary>Quiet check for Synced; otherwise a compact cue for not-yet-synced rows.</summary>
    public static string BadgeGlyph(string? phase)
    {
        if (IsFullySynced(phase)) return "✓";
        if (string.Equals(phase, PhasePendingDelete, StringComparison.OrdinalIgnoreCase))
            return "⌫";
        if (string.Equals(phase, PhaseFailed, StringComparison.OrdinalIgnoreCase))
            return "!";
        return "⟳";
    }
}

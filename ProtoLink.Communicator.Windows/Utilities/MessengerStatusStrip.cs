namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// MLS1/MLS3/MLS4/MLS5 — Messenger load/sync chrome docks under the composer (or contacts list bottom)
/// when busy. Center “Loading…” overlays are forbidden. MLS4 collapses the strip when idle
/// (supersedes MLS2 reserved blank height); MLS3 under-composer placement stays when shown.
/// MLS5: when ≥2 honest candidates apply concurrently, paint exactly one text and rotate.
/// </summary>
public static class MessengerStatusStrip
{
    public const string LoadingStatus = "Loading…";
    public const string UpdatingStatus = "Updating…";
    /// <summary>Legacy idle label (MLS1). MLS2/MLS4 never paint Ready.</summary>
    public const string ReadyStatus = "Ready";

    /// <summary>MLS5 — sequential rotate interval while multiple candidates are concurrent.</summary>
    public const int RotateIntervalMs = 2500;

    /// <summary>Center chat overlay must never paint (MLS1).</summary>
    public static bool ShowCenterChatLoading(bool isChatLoading) => false;

    /// <summary>Center contacts/chats-list overlay must never paint (MLS1).</summary>
    public static bool ShowCenterContactsLoading(bool isContactsLoading) => false;

    /// <summary>
    /// MLS5 — stable list of concurrent honest status texts (never concatenated).
    /// Order: Loading…, Updating…, then optional ephemeral soft status.
    /// </summary>
    public static IReadOnlyList<string> ListConcurrentCandidates(
        bool isChatLoading,
        bool isContactsLoading,
        string? ephemeralStatus = null)
    {
        var list = new List<string>(3);
        if (isChatLoading)
            list.Add(LoadingStatus);
        if (isContactsLoading)
            list.Add(UpdatingStatus);
        var soft = ephemeralStatus?.Trim();
        if (!string.IsNullOrEmpty(soft) && !list.Contains(soft, StringComparer.Ordinal))
            list.Add(soft);
        return list;
    }

    /// <summary>
    /// MLS5 — exactly one visible text. Single candidate shows immediately; multi rotates by clock.
    /// </summary>
    public static string ResolveVisibleStatus(IReadOnlyList<string> candidates, long clockMs = 0)
    {
        if (candidates == null || candidates.Count == 0)
            return string.Empty;
        if (candidates.Count == 1)
            return candidates[0];

        var interval = RotateIntervalMs;
        if (interval <= 0)
            return candidates[0];

        var tick = clockMs < 0 ? 0 : clockMs;
        var index = (int)((tick / interval) % candidates.Count);
        if (index < 0)
            index += candidates.Count;
        return candidates[index];
    }

    /// <summary>
    /// MLS4: strip visible only when there is honest status text (busy/ephemeral).
    /// Idle/Ready collapses entirely — no reserved blank chrome.
    /// </summary>
    public static bool ShowBottomStatusStrip(
        bool isChatLoading,
        bool isContactsLoading,
        string? ephemeralStatus = null) =>
        ListConcurrentCandidates(isChatLoading, isContactsLoading, ephemeralStatus).Count > 0;

    /// <summary>
    /// Honest bottom status (MLS5): concurrent candidates rotate; single shows immediately;
    /// idle blank (MLS2/MLS4 — no Ready). Optional clock drives multi rotate.
    /// </summary>
    public static string ResolveBottomStatus(
        bool isChatLoading,
        bool isContactsLoading,
        string? ephemeralStatus = null,
        long clockMs = 0) =>
        ResolveVisibleStatus(
            ListConcurrentCandidates(isChatLoading, isContactsLoading, ephemeralStatus),
            clockMs);
}

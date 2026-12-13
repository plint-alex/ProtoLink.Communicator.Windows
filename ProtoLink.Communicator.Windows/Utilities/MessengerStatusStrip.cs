namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// MLS1/MLS3/MLS4 — Messenger load/sync chrome docks under the composer (or contacts list bottom)
/// when busy. Center “Loading…” overlays are forbidden. MLS4 collapses the strip when idle
/// (supersedes MLS2 reserved blank height); MLS3 under-composer placement stays when shown.
/// </summary>
public static class MessengerStatusStrip
{
    public const string LoadingStatus = "Loading…";
    public const string UpdatingStatus = "Updating…";
    /// <summary>Legacy idle label (MLS1). MLS2/MLS4 never paint Ready.</summary>
    public const string ReadyStatus = "Ready";

    /// <summary>Center chat overlay must never paint (MLS1).</summary>
    public static bool ShowCenterChatLoading(bool isChatLoading) => false;

    /// <summary>Center contacts/chats-list overlay must never paint (MLS1).</summary>
    public static bool ShowCenterContactsLoading(bool isContactsLoading) => false;

    /// <summary>
    /// MLS4: strip visible only when there is honest status text (busy/ephemeral).
    /// Idle/Ready collapses entirely — no reserved blank chrome.
    /// </summary>
    public static bool ShowBottomStatusStrip(
        bool isChatLoading,
        bool isContactsLoading,
        string? ephemeralStatus = null) =>
        !string.IsNullOrEmpty(ResolveBottomStatus(isChatLoading, isContactsLoading, ephemeralStatus));

    /// <summary>
    /// Honest bottom status: chat load wins, then contacts refresh, else blank (MLS2 — no idle Ready).
    /// Ephemeral soft status (Copied / soft-fail) may override when provided.
    /// </summary>
    public static string ResolveBottomStatus(
        bool isChatLoading,
        bool isContactsLoading,
        string? ephemeralStatus = null)
    {
        if (!string.IsNullOrWhiteSpace(ephemeralStatus))
            return ephemeralStatus.Trim();
        if (isChatLoading)
            return LoadingStatus;
        if (isContactsLoading)
            return UpdatingStatus;
        return string.Empty;
    }
}

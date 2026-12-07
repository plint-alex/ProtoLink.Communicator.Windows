namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// MLS1/MLS3 — Messenger load/sync chrome docks in a reserved bottom strip under the composer
/// (Cloud status no-jump family). Center “Loading…” overlays over chat / chats list are forbidden;
/// leave-Loading budget stays elsewhere.
/// </summary>
public static class MessengerStatusStrip
{
    public const string LoadingStatus = "Loading…";
    public const string UpdatingStatus = "Updating…";
    /// <summary>Legacy idle label (MLS1). MLS2 keeps strip height but paints blank instead.</summary>
    public const string ReadyStatus = "Ready";

    /// <summary>Center chat overlay must never paint (MLS1).</summary>
    public static bool ShowCenterChatLoading(bool isChatLoading) => false;

    /// <summary>Center contacts/chats-list overlay must never paint (MLS1).</summary>
    public static bool ShowCenterContactsLoading(bool isContactsLoading) => false;

    /// <summary>
    /// Reserved bottom strip stays visible across idle↔busy so the message/list pane does not reflow.
    /// </summary>
    public static bool ShowBottomStatusStrip => true;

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

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// MBP1 — Messenger ← Back visibility: show only when the chat list is off-screen
/// (narrow + open conversation). Wide two-pane always paints the list ⇒ never show ←.
/// Placement lives in shell Settings/actions panel (CLOSED WSA1), not chat-header chrome.
/// </summary>
public static class MessengerShellBackChrome
{
    /// <summary>Same compact breakpoint as MessengerView (~600px).</summary>
    public const int CompactBreakpoint = 600;

    public static bool ShouldShowShellBack(bool isCompactLayout, bool hasSelectedContact) =>
        isCompactLayout && hasSelectedContact;
}

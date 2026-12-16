namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NLI1 — Messenger narrow list↔conversation column XOR (contacts vs chat).
/// Cloud/Notes collapse with MinWidth/MaxWidth=0 + Visibility; Messenger must match
/// so the conversation column fills the shell before the next SizeChanged.
/// </summary>
public static class MessengerNarrowColumnLayout
{
    public readonly struct PaneWidths
    {
        public PaneWidths(bool showContacts, bool showChat, bool contactsFill, bool chatFill)
        {
            ShowContacts = showContacts;
            ShowChat = showChat;
            ContactsFill = contactsFill;
            ChatFill = chatFill;
        }

        public bool ShowContacts { get; }
        public bool ShowChat { get; }
        public bool ContactsFill { get; }
        public bool ChatFill { get; }
    }

    /// <summary>
    /// Decide which panes fill vs collapse for the current compact/selection state.
    /// Wide: both panes; compact: XOR contacts list vs conversation.
    /// </summary>
    public static PaneWidths Resolve(bool isCompactLayout, bool hasSelectedContact)
    {
        if (!isCompactLayout)
            return new PaneWidths(showContacts: true, showChat: true, contactsFill: false, chatFill: true);

        if (hasSelectedContact)
            return new PaneWidths(showContacts: false, showChat: true, contactsFill: false, chatFill: true);

        return new PaneWidths(showContacts: true, showChat: false, contactsFill: true, chatFill: false);
    }
}

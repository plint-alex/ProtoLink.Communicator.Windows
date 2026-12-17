namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NLI1 — Messenger narrow list↔conversation paint.
/// Remint1 (Visibility + MaxWidth=0 on the expanding ChatColumn) still left conversation
/// off-window until resize. Remint2: keep the star column that already fills the host
/// (ContactsColumn) and overlay ChatPane into Grid.Column=0 via Visibility XOR — no flip
/// of which column owns *.
/// </summary>
public static class MessengerNarrowColumnLayout
{
    public readonly struct PanePlacement
    {
        public PanePlacement(
            bool showContacts,
            bool showChat,
            bool contactsFill,
            bool chatColumnOpen,
            int chatGridColumn)
        {
            ShowContacts = showContacts;
            ShowChat = showChat;
            ContactsFill = contactsFill;
            ChatColumnOpen = chatColumnOpen;
            ChatGridColumn = chatGridColumn;
        }

        public bool ShowContacts { get; }
        public bool ShowChat { get; }
        /// <summary>ContactsColumn is the host-filling star column.</summary>
        public bool ContactsFill { get; }
        /// <summary>Wide only: ChatColumn is a second star/fill column (Grid.Column=1).</summary>
        public bool ChatColumnOpen { get; }
        /// <summary>0 = overlay on star host column (compact chat); 1 = wide side-by-side.</summary>
        public int ChatGridColumn { get; }
    }

    /// <summary>
    /// Decide pane Visibility and which grid column hosts the conversation.
    /// Compact chat: ChatPane → column 0 (same star as list); Contacts Collapsed.
    /// Compact list: Contacts column 0 star; Chat Collapsed (column unused).
    /// Wide: contacts fixed + chat column 1 star.
    /// </summary>
    public static PanePlacement Resolve(bool isCompactLayout, bool hasSelectedContact)
    {
        if (!isCompactLayout)
        {
            return new PanePlacement(
                showContacts: true,
                showChat: true,
                contactsFill: false,
                chatColumnOpen: true,
                chatGridColumn: 1);
        }

        if (hasSelectedContact)
        {
            return new PanePlacement(
                showContacts: false,
                showChat: true,
                contactsFill: true,
                chatColumnOpen: false,
                chatGridColumn: 0);
        }

        return new PanePlacement(
            showContacts: true,
            showChat: false,
            contactsFill: true,
            chatColumnOpen: false,
            chatGridColumn: 0);
    }
}

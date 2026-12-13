namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// MCA1 — Messenger contacts chrome: no Chats title / Refresh / New-group text panel.
/// New group lives as an icon in shell Settings/actions (ShellTabToolbarChrome).
/// Contacts/chats list refreshes via LoadContacts + realtime/poll paths (no manual Refresh).
/// </summary>
public static class MessengerContactsChrome
{
    /// <summary>Former contacts header must not paint these chrome labels.</summary>
    public static readonly string[] ForbiddenContactsHeaderLabels =
    {
        "Chats",
        "Refresh",
        "New group"
    };

    public static bool ShellHostsNewGroupIcon(IReadOnlyList<string> messengerActionIds) =>
        messengerActionIds.Contains(ShellTabToolbarChrome.MessengerNewGroupActionId);

    /// <summary>
    /// Auto-refresh honesty: list updates without a contacts-chrome Refresh control
    /// (Initialize / SignalR / poll → LoadContactsAsync + RefreshUnreadFromServerAsync).
    /// </summary>
    public static bool ReliesOnAutomaticContactsRefresh => true;
}

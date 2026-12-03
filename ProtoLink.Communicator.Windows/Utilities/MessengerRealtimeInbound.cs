namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// AT-UN-4 inbound <c>message_sent</c> while minimized/backgrounded.
/// Wide layout auto-selects <c>Contacts[0]</c>; LoadMessages→MarkOpenChatRead must not run
/// unless the app is truly foreground (UN1 clear-on-focused). Toast gate must use the
/// foreground snapshot taken on the SignalR receive thread — a late Dispatcher hop after
/// restore would otherwise see foreground=true and suppress Show (TOAST_SHOW_NO_MARKER).
/// </summary>
public static class MessengerRealtimeInbound
{
    public const string MarkerFileName = "realtime-last-message-sent.txt";
    public const string ReceiveMarkerFileName = "realtime-last-receive.txt";

    /// <summary>Only load/mark-read the open chat when the app is foreground (AT-UN-3/5).</summary>
    public static bool ShouldLoadOpenChat(bool isAppForeground) => isAppForeground;

    /// <summary>
    /// Refresh Chats unread when inbound from another user and the chat is not focused,
    /// or when backgrounded even if wide layout has that chat selected (AT-UN-4).
    /// </summary>
    public static bool ShouldRefreshUnread(bool fromOther, bool chatOpen, bool isAppForeground)
        => fromOther && (!chatOpen || !isAppForeground);

    public static string MarkerDirectory =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProtoLinkCommunicator");

    /// <summary>SignalR hub entry — proves ReceiveCommand fired (independent of Dispatcher/handler).</summary>
    public static void WriteReceiveMarker(string? commandType)
    {
        try
        {
            System.IO.Directory.CreateDirectory(MarkerDirectory);
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(MarkerDirectory, ReceiveMarkerFileName),
                $"utc={DateTime.UtcNow:O}\r\n"
                + $"commandType={commandType ?? ""}\r\n");
        }
        catch
        {
            /* ignore marker I/O */
        }
    }

    /// <summary>Handler entry — sender/gate fields for AT-UN-4 evidence.</summary>
    public static void WriteMessageSentMarker(
        Guid? senderId,
        Guid? conversationGroupId,
        bool fromOther,
        bool chatOpen,
        bool foreground,
        bool willShowToast)
    {
        try
        {
            System.IO.Directory.CreateDirectory(MarkerDirectory);
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(MarkerDirectory, MarkerFileName),
                $"utc={DateTime.UtcNow:O}\r\n"
                + $"senderId={(senderId is Guid s ? s.ToString("D") : "")}\r\n"
                + $"conversationGroupId={(conversationGroupId is Guid g ? g.ToString("D") : "")}\r\n"
                + $"fromOther={(fromOther ? 1 : 0)}\r\n"
                + $"chatOpen={(chatOpen ? 1 : 0)}\r\n"
                + $"foreground={(foreground ? 1 : 0)}\r\n"
                + $"willShowToast={(willShowToast ? 1 : 0)}\r\n");
        }
        catch
        {
            /* ignore marker I/O */
        }
    }
}

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// UN1 OS-notify suppress: toast only when inbound is from another user and the matching
/// chat is not focused, or the app is not foreground (AT-UN-4 / AT-UN-5).
/// </summary>
public static class MessengerUnreadNotifyGate
{
    public static bool ShouldShowOsNotification(bool fromOther, bool chatOpen, bool isAppForeground)
        => fromOther && (!chatOpen || !isAppForeground);
}

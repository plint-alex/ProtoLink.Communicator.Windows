using System.Windows.Input;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Desktop messenger composer Enter routing: bare Enter sends; Shift+Enter keeps newline.
/// Matches web <c>messenger-app-view</c> onKeyDown (Enter without shift → send).
/// </summary>
public static class MessengerComposerKeys
{
    /// <summary>
    /// True for Return/Enter (WPF <c>Key.Return</c> and <c>Key.Enter</c> share the same value).
    /// </summary>
    public static bool IsEnterKey(Key key)
        => key == Key.Return;

    /// <summary>
    /// Bare Enter should send (and suppress the default newline). Shift+Enter must not.
    /// </summary>
    public static bool ShouldSendOnEnter(bool isEnterKey, bool shiftDown)
        => isEnterKey && !shiftDown;
}

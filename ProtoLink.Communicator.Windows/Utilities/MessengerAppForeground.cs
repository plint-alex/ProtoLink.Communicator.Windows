using System.Runtime.InteropServices;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// AT-UN-4 foreground probe — WPF <c>WindowState</c>/<c>IsActive</c> can stay Normal+Active after
/// external <c>ShowWindow(SW_MINIMIZE)</c> while Win32 <c>IsIconic</c> is already true. Wide layout
/// also auto-selects <c>Contacts[0]</c>, so toast requires <c>!foreground</c> when that chat matches.
/// </summary>
public static class MessengerAppForeground
{
    /// <summary>
    /// Pure AT-UN-4/5 input: foreground only when the HWND is the OS foreground and not iconic.
    /// </summary>
    public static bool IsForeground(bool isIconic, bool isOsForegroundWindow)
        => !isIconic && isOsForegroundWindow;

    public static bool IsForegroundHwnd(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var iconic = IsIconic(hwnd);
        var fg = GetForegroundWindow();
        var osForeground = fg != IntPtr.Zero && (fg == hwnd || IsChild(hwnd, fg));
        return IsForeground(iconic, osForeground);
    }

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);
}

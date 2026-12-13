using System.Windows;

namespace ProtoLink.Communicator.Windows.Dialogs;

/// <summary>
/// Safe DialogResult setter for WPF dialogs. Setting DialogResult after the window
/// is closed (or when it was never shown via ShowDialog) throws InvalidOperationException —
/// common under UIA double-invoke (Enter + button peer) after OK already closed the dialog.
/// </summary>
internal static class DialogResultGuard
{
    /// <summary>
    /// Sets <see cref="Window.DialogResult"/> when safe. On InvalidOperationException,
    /// attempts Close() if still loaded. Never rethrows that exception.
    /// </summary>
    /// <returns>true if DialogResult was set; false if guarded/fallback path ran.</returns>
    public static bool TrySet(Window window, bool? value)
    {
        ArgumentNullException.ThrowIfNull(window);
        try
        {
            window.DialogResult = value;
            return true;
        }
        catch (InvalidOperationException)
        {
            try
            {
                if (window.IsLoaded)
                    window.Close();
            }
            catch (InvalidOperationException)
            {
                // Already tearing down.
            }

            return false;
        }
    }
}

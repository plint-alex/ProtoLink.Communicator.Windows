using System.Windows;
using WpfApplication = System.Windows.Application;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Orderly process-exit contracts for Windows Communicator (Gap #windows-communicator-zombie-exit).
/// Closing must not sync-block on WebView2 <c>ExecuteScriptAsync</c> (UI-thread deadlock leaves
/// HWND=0 zombies), and leftover modeless windows must not skip <see cref="WpfApplication.Shutdown"/>.
/// </summary>
public static class CommunicatorCleanExit
{
    public static readonly TimeSpan RealtimeDisconnectTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Exit flush must use the in-memory editor buffer — never await WebView script on the Closing UI thread.
    /// </summary>
    public static bool MustFlushFromMemoryBufferOnly => true;

    /// <summary>
    /// After MainWindow closes, force <see cref="WpfApplication.Shutdown"/> so leftover modeless dialogs
    /// cannot keep <c>OnLastWindowClose</c> from ending the process.
    /// </summary>
    public static bool MustForceApplicationShutdownAfterMainClosed => true;

    /// <summary>True once Window_Closing / exit cleanup has started.</summary>
    public static bool IsShuttingDown { get; private set; }

    /// <summary>When shutting down, do not open ErrorDetailDialog / MessageBox (keeps zombies alive).</summary>
    public static bool ShouldSuppressErrorUi => IsShuttingDown;

    public static void BeginShutdown() => IsShuttingDown = true;

    /// <summary>Test hook only — production never resets shutdown.</summary>
    internal static void ResetShuttingDownForTests() => IsShuttingDown = false;

    /// <summary>
    /// Close any remaining WPF windows and call <see cref="WpfApplication.Shutdown"/>.
    /// Safe to call from MainWindow.Closed.
    /// </summary>
    public static void CloseLeftoverWindowsAndShutdown()
    {
        BeginShutdown();
        var app = WpfApplication.Current;
        if (app == null)
            return;

        try
        {
            foreach (Window window in app.Windows.Cast<Window>().ToList())
            {
                try
                {
                    if (window.IsLoaded)
                        window.Close();
                }
                catch
                {
                    // Best-effort: a broken dialog must not block process exit.
                }
            }
        }
        catch
        {
            // Ignore enumeration failures during teardown.
        }

        try
        {
            app.Shutdown(0);
        }
        catch
        {
            // Application may already be shutting down.
        }
    }
}

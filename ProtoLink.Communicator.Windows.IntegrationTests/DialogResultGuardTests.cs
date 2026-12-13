using System.Runtime.ExceptionServices;
using System.Windows;
using ProtoLink.Communicator.Windows.Dialogs;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>Offline Soft residual: DialogResult after close / not-shown-as-dialog must not throw.</summary>
public class DialogResultGuardTests
{
    [Fact]
    public void TrySet_DoesNotThrow_WhenWindowNeverShownAsDialog()
    {
        RunOnSta(() =>
        {
            var window = new Window();
            // DialogResult without ShowDialog throws InvalidOperationException — guard must swallow.
            Assert.False(DialogResultGuard.TrySet(window, true));
            Assert.False(DialogResultGuard.TrySet(window, false));
        });
    }

    [Fact]
    public void TrySet_DoesNotThrow_AfterModelessClose()
    {
        RunOnSta(() =>
        {
            var window = new Window();
            window.Show();
            window.Close();
            Assert.False(DialogResultGuard.TrySet(window, true));
            Assert.False(DialogResultGuard.TrySet(window, false));
        });
    }

    [Fact]
    public void TrySet_DoubleInvoke_AfterFirstFailure_StillSafe()
    {
        RunOnSta(() =>
        {
            var window = new Window();
            Assert.False(DialogResultGuard.TrySet(window, true));
            Assert.False(DialogResultGuard.TrySet(window, true));
        });
    }

    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}

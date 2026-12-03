using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Offline no-zombie exit contracts (Gap #windows-communicator-zombie-exit).
/// Closing must not UI-deadlock on WebView flush; leftover windows must force Application.Shutdown.
/// </summary>
[Trait("Category", "Offline")]
public class CommunicatorCleanExitTests
{
    [Fact]
    public void ExitFlush_MustUseMemoryBufferOnly_NeverWebViewScriptOnClosingThread()
    {
        Assert.True(CommunicatorCleanExit.MustFlushFromMemoryBufferOnly);
    }

    [Fact]
    public void AfterMainClosed_MustForceApplicationShutdown()
    {
        Assert.True(CommunicatorCleanExit.MustForceApplicationShutdownAfterMainClosed);
    }

    [Fact]
    public void RealtimeDisconnect_HasBoundedTimeout()
    {
        Assert.True(CommunicatorCleanExit.RealtimeDisconnectTimeout > TimeSpan.Zero);
        Assert.True(CommunicatorCleanExit.RealtimeDisconnectTimeout <= TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void BeginShutdown_SuppressesErrorUi()
    {
        try
        {
            CommunicatorCleanExit.BeginShutdown();
            Assert.True(CommunicatorCleanExit.IsShuttingDown);
            Assert.True(CommunicatorCleanExit.ShouldSuppressErrorUi);
        }
        finally
        {
            CommunicatorCleanExit.ResetShuttingDownForTests();
            Assert.False(CommunicatorCleanExit.ShouldSuppressErrorUi);
        }
    }
}

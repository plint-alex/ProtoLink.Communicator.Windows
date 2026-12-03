using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Offline durable-login contracts (Gap #windows-communicator-messenger-cloud-opens-settings).
/// Transient refresh / shutdown must not ClearToken — silent wipe looks like Messenger→Settings nav bug.
/// </summary>
[Trait("Category", "Offline")]
public class AuthSessionDurabilityTests
{
    [Fact]
    public void MustPreserveTokenDuringShutdown()
    {
        Assert.True(AuthSessionDurability.MustPreserveTokenDuringShutdown);
        Assert.Equal("token.dat", AuthSessionDurability.TokenFileName);
    }

    [Theory]
    [InlineData(false, TokenRefreshOutcome.Rejected, true)]
    [InlineData(false, TokenRefreshOutcome.TransientFailure, false)]
    [InlineData(false, TokenRefreshOutcome.Success, false)]
    [InlineData(true, TokenRefreshOutcome.Rejected, false)]
    [InlineData(true, TokenRefreshOutcome.TransientFailure, false)]
    public void ShouldClearSessionOnUnauthorized_OnlyRejectedWhileRunning(
        bool shuttingDown, TokenRefreshOutcome outcome, bool expected)
    {
        Assert.Equal(
            expected,
            AuthSessionDurability.ShouldClearSessionOnUnauthorized(shuttingDown, outcome));
    }

    [Theory]
    [InlineData(200, TokenRefreshOutcome.Success)]
    [InlineData(401, TokenRefreshOutcome.Rejected)]
    [InlineData(403, TokenRefreshOutcome.Rejected)]
    [InlineData(400, TokenRefreshOutcome.Rejected)]
    [InlineData(500, TokenRefreshOutcome.TransientFailure)]
    [InlineData(503, TokenRefreshOutcome.TransientFailure)]
    [InlineData(429, TokenRefreshOutcome.TransientFailure)]
    public void ClassifyRefreshHttpStatus(int status, TokenRefreshOutcome expected)
    {
        Assert.Equal(expected, AuthSessionDurability.ClassifyRefreshHttpStatus(status));
    }

    [Fact]
    public void Shutdown_SuppressesClearEvenWhenRejected()
    {
        try
        {
            CommunicatorCleanExit.BeginShutdown();
            Assert.False(
                AuthSessionDurability.ShouldClearSessionOnUnauthorized(
                    CommunicatorCleanExit.IsShuttingDown, TokenRefreshOutcome.Rejected));
        }
        finally
        {
            CommunicatorCleanExit.ResetShuttingDownForTests();
        }
    }
}

using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerUnreadNotifyGateTests
{
    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    public void ShouldShowOsNotification_MatchesUn1Suppress(
        bool fromOther, bool chatOpen, bool isAppForeground, bool expected)
    {
        Assert.Equal(
            expected,
            MessengerUnreadNotifyGate.ShouldShowOsNotification(fromOther, chatOpen, isAppForeground));
    }
}

using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerRealtimeInboundTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ShouldLoadOpenChat_OnlyWhenForeground(bool foreground, bool expected)
        => Assert.Equal(expected, MessengerRealtimeInbound.ShouldLoadOpenChat(foreground));

    [Theory]
    // fromOther, chatOpen, foreground, expected refresh
    [InlineData(true, false, true, true)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, true)]  // AT-UN-4: backgrounded + wide auto-select still refresh
    [InlineData(true, true, true, false)] // AT-UN-5 focused: load/mark-read path, no unread refresh
    [InlineData(false, false, false, false)]
    public void ShouldRefreshUnread_BackgroundedOpenChat(
        bool fromOther, bool chatOpen, bool foreground, bool expected)
        => Assert.Equal(
            expected,
            MessengerRealtimeInbound.ShouldRefreshUnread(fromOther, chatOpen, foreground));

    [Fact]
    public void MarkerNames_AreStableForTesterHarness()
    {
        Assert.Equal("realtime-last-message-sent.txt", MessengerRealtimeInbound.MarkerFileName);
        Assert.Equal("realtime-last-receive.txt", MessengerRealtimeInbound.ReceiveMarkerFileName);
    }
}

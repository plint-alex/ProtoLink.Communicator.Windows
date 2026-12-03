using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerAppForegroundTests
{
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    public void IsForeground_TreatsIconicAsBackground(
        bool isIconic, bool isOsForegroundWindow, bool expected)
    {
        Assert.Equal(
            expected,
            MessengerAppForeground.IsForeground(isIconic, isOsForegroundWindow));
    }

    [Fact]
    public void IsForegroundHwnd_ZeroHandle_IsNotForeground()
    {
        Assert.False(MessengerAppForeground.IsForegroundHwnd(IntPtr.Zero));
    }
}

using System.Windows.Input;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerComposerKeysTests
{
    [Fact]
    public void IsEnterKey_TrueForReturnEnter()
    {
        Assert.True(MessengerComposerKeys.IsEnterKey(Key.Return));
        Assert.True(MessengerComposerKeys.IsEnterKey(Key.Enter));
        Assert.False(MessengerComposerKeys.IsEnterKey(Key.V));
        Assert.False(MessengerComposerKeys.IsEnterKey(Key.None));
    }

    [Fact]
    public void ShouldSendOnEnter_BareEnter_True()
    {
        Assert.True(MessengerComposerKeys.ShouldSendOnEnter(isEnterKey: true, shiftDown: false));
    }

    [Fact]
    public void ShouldSendOnEnter_ShiftEnter_False()
    {
        Assert.False(MessengerComposerKeys.ShouldSendOnEnter(isEnterKey: true, shiftDown: true));
    }

    [Fact]
    public void ShouldSendOnEnter_NonEnter_False()
    {
        Assert.False(MessengerComposerKeys.ShouldSendOnEnter(isEnterKey: false, shiftDown: false));
        Assert.False(MessengerComposerKeys.ShouldSendOnEnter(isEnterKey: false, shiftDown: true));
    }
}

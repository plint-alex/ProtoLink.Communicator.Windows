using ProtoLink.Communicator.Windows.Services;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerToastNotifierTests
{
    [Fact]
    public void TryParseActivation_OpenChat_ReadsConversationXor()
    {
        var peer = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var group = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

        var peerArg =
            $"{MessengerToastNotifier.ArgAction}={MessengerToastNotifier.ActionOpenChat};"
            + $"{MessengerToastNotifier.ArgConversationId}={peer:D};"
            + $"{MessengerToastNotifier.ArgIsGroup}=0";
        Assert.True(MessengerToastNotifier.TryParseActivation(peerArg, out var peerId, out var peerGroup));
        Assert.Equal(peer, peerId);
        Assert.False(peerGroup);

        var groupArg =
            $"{MessengerToastNotifier.ArgAction}={MessengerToastNotifier.ActionOpenChat};"
            + $"{MessengerToastNotifier.ArgConversationId}={group:D};"
            + $"{MessengerToastNotifier.ArgIsGroup}=1";
        Assert.True(MessengerToastNotifier.TryParseActivation(groupArg, out var groupId, out var isGroup));
        Assert.Equal(group, groupId);
        Assert.True(isGroup);
    }

    [Fact]
    public void TryParseActivation_RejectsNonOpenActions()
    {
        Assert.False(MessengerToastNotifier.TryParseActivation("action=other;conversationId=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", out _, out _));
        Assert.False(MessengerToastNotifier.TryParseActivation(null, out _, out _));
        Assert.Equal("messenger", MessengerToastNotifier.ToastGroup);
        Assert.Equal("ProtoLink.Communicator.Windows", MessengerToastNotifier.AppUserModelId);
    }
}

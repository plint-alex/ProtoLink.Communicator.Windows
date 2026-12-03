using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerChatsUnionTests
{
    [Fact]
    public void ParseRows_PeerAndGroup_XorKeys()
    {
        var peer = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
        var group = Guid.Parse("0506d4b3-3a74-4a84-9c8b-4687b6ca7ba9");
        var json =
            "["
            + $"{{\"kind\":\"peer\",\"partnerUserId\":\"{peer:D}\",\"conversationGroupId\":null,\"title\":\"alex\"}},"
            + $"{{\"kind\":\"group\",\"partnerUserId\":null,\"conversationGroupId\":\"{group:D}\",\"title\":\"alex+owner+Tina\"}}"
            + "]";

        var rows = MessengerChatsUnion.ParseRows(json);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r =>
            r.Kind == MessengerConversationScope.KindPeer
            && r.PartnerUserId == peer
            && r.ConversationGroupId is null);
        Assert.Contains(rows, r =>
            r.Kind == MessengerConversationScope.KindGroup
            && r.ConversationGroupId == group
            && r.PartnerUserId is null
            && r.Title == "alex+owner+Tina");

        var groups = MessengerChatsUnion.GroupRowsOnly(rows);
        Assert.Single(groups);
        Assert.Equal(group, groups[0].ConversationGroupId);
    }

    [Fact]
    public void ParseRows_RejectsBothKeysOnOneRow()
    {
        var peer = Guid.NewGuid();
        var group = Guid.NewGuid();
        var json =
            $"[{{ \"kind\":\"group\",\"partnerUserId\":\"{peer:D}\",\"conversationGroupId\":\"{group:D}\",\"title\":\"bad\" }}]";
        // Parser normalizes group kind to XOR (drops partner) when kind=group and group id present.
        var rows = MessengerChatsUnion.ParseRows(json);
        Assert.Single(rows);
        Assert.Equal(MessengerConversationScope.KindGroup, rows[0].Kind);
        Assert.Null(rows[0].PartnerUserId);
        Assert.Equal(group, rows[0].ConversationGroupId);
    }
}

using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerPeerUnreadTests
{
    private static readonly Guid Me = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Peer = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Other = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    [Fact]
    public void ResolveSender_PrefersSenderString_ThenCreator()
    {
        var withSender = new[]
        {
            Ev("StringValue", "hi", SystemEntities.Message),
            Ev("StringValue", $"sender:{Peer:D}", SystemEntities.Sent)
        };
        Assert.Equal(Peer.ToString("D"), MessengerPeerUnread.ResolveSender(withSender, Me));

        var conv1 = new[] { Ev("StringValue", "hi", SystemEntities.Message) };
        Assert.Equal(Peer.ToString("D"), MessengerPeerUnread.ResolveSender(conv1, Peer));
        Assert.Null(MessengerPeerUnread.ResolveSender(conv1, null));
    }

    [Fact]
    public void CountsAsUnread1to1_Conv1WithoutReceiver_UsesPeerScope()
    {
        var opened = DateTime.Parse("2026-12-01T10:00:00Z").ToUniversalTime();
        var newer = opened.AddMinutes(5);

        Assert.True(MessengerPeerUnread.CountsAsUnread1to1(
            Me, Peer, Peer.ToString("D"), null, hasStatusRead: false, newer, opened));
        Assert.False(MessengerPeerUnread.CountsAsUnread1to1(
            Me, Peer, Me.ToString("D"), null, hasStatusRead: false, newer, opened));
        Assert.False(MessengerPeerUnread.CountsAsUnread1to1(
            Me, Peer, Other.ToString("D"), null, hasStatusRead: false, newer, opened));
        Assert.False(MessengerPeerUnread.CountsAsUnread1to1(
            Me, Peer, Peer.ToString("D"), null, hasStatusRead: true, newer, opened));
        Assert.False(MessengerPeerUnread.CountsAsUnread1to1(
            Me, Peer, Peer.ToString("D"), Me.ToString("D"), hasStatusRead: false, opened.AddMinutes(-1), opened));
    }

    [Fact]
    public void CountUnreadInPeerConversation_Conv1BodyOnly_CountsInbound()
    {
        var inbound = new GetEntitiesResult
        {
            Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            CreationTime = DateTime.Parse("2026-12-02T05:00:00Z").ToUniversalTime(),
            UserWhoCreatedId = Peer,
            Values = new List<EntityValue>
            {
                Ev("StringValue", "AT-UN-1 inbound", SystemEntities.Message),
                Ev("DateTimeValue", "2026-12-02T05:00:00Z", SystemEntities.Message)
            }
        };
        var mine = new GetEntitiesResult
        {
            Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            CreationTime = inbound.CreationTime,
            UserWhoCreatedId = Me,
            Values = inbound.Values
        };
        var read = new GetEntitiesResult
        {
            Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            CreationTime = inbound.CreationTime,
            UserWhoCreatedId = Peer,
            Values = inbound.Values!.Concat(new[]
            {
                Ev("StringValue", MessengerReadReceiptPersist.StatusRead, SystemEntities.Message)
            }).ToList()
        };

        static DateTime Norm(DateTime dt) =>
            dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

        Assert.Equal(
            1,
            MessengerPeerUnread.CountUnreadInPeerConversation(
                new[] { inbound, mine, read }, Me, Peer, DateTime.MinValue.ToUniversalTime(), Norm));
        Assert.Equal(
            0,
            MessengerPeerUnread.CountUnreadInPeerConversation(
                new[] { inbound }, Me, Peer, DateTime.MaxValue.ToUniversalTime(), Norm));
    }

    [Fact]
    public void PreferApi_UnreadPath_UsesLockedWire()
    {
        var group = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
        Assert.Equal(
            $"api/Messenger/groups/{group:D}/unread",
            MessengerGroupMarkReadPreferApi.BuildUnreadPath(group));

        using var doc = System.Text.Json.JsonDocument.Parse("{\"unreadCount\":1}");
        Assert.Equal(1, MessengerGroupMarkReadPreferApi.ParseUnreadCount(doc.RootElement));
        using var bad = System.Text.Json.JsonDocument.Parse("{\"x\":1}");
        Assert.Equal(0, MessengerGroupMarkReadPreferApi.ParseUnreadCount(bad.RootElement));
    }

    private static EntityValue Ev(string type, object value, Guid parent) => new()
    {
        Type = type,
        Value = value,
        Parents = new[] { parent }
    };
}

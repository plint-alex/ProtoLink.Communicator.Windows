using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerGroupUnreadTests
{
    private static readonly Guid Reader = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Sender = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Group = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid OtherGroup = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    [Fact]
    public void TryResolveGroupReceiver_OnlyKnownGroups()
    {
        Assert.True(MessengerGroupUnread.TryResolveGroupReceiver(
            Group.ToString("D"), new[] { Group, OtherGroup }, out var id));
        Assert.Equal(Group, id);

        Assert.False(MessengerGroupUnread.TryResolveGroupReceiver(
            Reader.ToString("D"), new[] { Group }, out _));
        Assert.False(MessengerGroupUnread.TryResolveGroupReceiver(
            null, new[] { Group }, out _));
    }

    [Fact]
    public void CountsAsUnreadForReader_RequiresInboundAfterOpen_AndNoReaderScopedMark()
    {
        var opened = DateTime.Parse("2026-12-01T10:00:00Z").ToUniversalTime();
        var newer = opened.AddMinutes(5);
        var older = opened.AddMinutes(-5);
        var values = new[]
        {
            Ev("StringValue", "hi", SystemEntities.Message),
            Ev("StringValue", $"sender:{Sender:D}", SystemEntities.Sent),
            Ev("StringValue", $"receiver:{Group:D}", SystemEntities.Received)
        };

        Assert.True(MessengerGroupUnread.CountsAsUnreadForReader(
            Reader, Sender.ToString("D"), values, newer, opened));
        Assert.False(MessengerGroupUnread.CountsAsUnreadForReader(
            Reader, Sender.ToString("D"), values, older, opened));
        Assert.False(MessengerGroupUnread.CountsAsUnreadForReader(
            Reader, Reader.ToString("D"), values, newer, opened));

        var withScoped = values.Concat(new[]
        {
            Ev("StringValue", MessengerReadReceiptPersist.StatusRead, Reader)
        }).ToArray();
        Assert.False(MessengerGroupUnread.CountsAsUnreadForReader(
            Reader, Sender.ToString("D"), withScoped, newer, opened));

        // Bare unscoped status:read must not clear group unread (RR1).
        var bare = values.Concat(new[]
        {
            Ev("StringValue", MessengerReadReceiptPersist.StatusRead, SystemEntities.Message)
        }).ToArray();
        Assert.True(MessengerGroupUnread.CountsAsUnreadForReader(
            Reader, Sender.ToString("D"), bare, newer, opened));
    }

    [Fact]
    public void PreferApi_UnreadPath_UsesLockedWire()
    {
        Assert.Equal(
            $"api/Messenger/groups/{Group:D}/unread",
            MessengerGroupMarkReadPreferApi.BuildUnreadPath(Group));
    }

    [Fact]
    public void PreferApi_BatchPath_AndBody_UseLockedWire()
    {
        var path = MessengerGroupMarkReadPreferApi.BuildBatchReadPath(Group);
        Assert.Equal($"api/Messenger/groups/{Group:D}/messages/read", path);

        var body = MessengerGroupMarkReadPreferApi.BuildBatchBody(new[]
        {
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Guid.Empty,
            Guid.Parse("11111111-1111-1111-1111-111111111111")
        });
        var json = System.Text.Json.JsonSerializer.Serialize(body);
        Assert.Contains("messageIds", json, StringComparison.Ordinal);
        Assert.Contains("11111111-1111-1111-1111-111111111111", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("00000000-0000-0000-0000-000000000000", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HasReaderScopedStatusRead_RequiresReaderParent()
    {
        var bare = new[] { Ev("StringValue", MessengerReadReceiptPersist.StatusRead, SystemEntities.Message) };
        Assert.False(MessengerReadReceiptPersist.HasReaderScopedStatusRead(bare, Reader));

        var scoped = new[] { Ev("StringValue", MessengerReadReceiptPersist.StatusRead, Reader) };
        Assert.True(MessengerReadReceiptPersist.HasReaderScopedStatusRead(scoped, Reader));
        Assert.False(MessengerReadReceiptPersist.HasReaderScopedStatusRead(scoped, Sender));
    }

    private static EntityValue Ev(string type, object value, Guid parent) => new()
    {
        Type = type,
        Value = value,
        Parents = new[] { parent }
    };
}

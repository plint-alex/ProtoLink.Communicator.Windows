using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerContactUnreadPaintTests
{
    private static readonly Guid Peer = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Group = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    [Fact]
    public void Snapshot_And_Create_PreservePeerAndGroupUnread()
    {
        var rows = new[]
        {
            new Contact { Id = Peer, Name = "tina", IsGroup = false, UnreadCount = 2 },
            new Contact { Id = Group, Name = "alex+owner+Tina", IsGroup = true, UnreadCount = 3 }
        };
        var snap = MessengerContactUnreadPaint.Snapshot(rows);
        Assert.Equal(2, MessengerContactUnreadPaint.Lookup(snap, Peer, isGroup: false));
        Assert.Equal(3, MessengerContactUnreadPaint.Lookup(snap, Group, isGroup: true));
        Assert.Equal(0, MessengerContactUnreadPaint.Lookup(snap, Peer, isGroup: true));

        var rebuiltPeer = MessengerContactUnreadPaint.Create(Peer, "molina.tina@ya.ru", false, snap);
        Assert.Equal(2, rebuiltPeer.UnreadCount);
        Assert.Equal("molina.tina@ya.ru", rebuiltPeer.Name);

        var rebuiltGroup = MessengerContactUnreadPaint.Create(Group, "alex+owner+Tina", true, snap);
        Assert.Equal(3, rebuiltGroup.UnreadCount);
    }

    [Fact]
    public void CloneWithName_KeepsUnread()
    {
        var c = new Contact { Id = Peer, Name = "old", IsGroup = false, UnreadCount = 7 };
        var next = MessengerContactUnreadPaint.CloneWithName(c, "new-name");
        Assert.Equal(Peer, next.Id);
        Assert.Equal("new-name", next.Name);
        Assert.Equal(7, next.UnreadCount);
        Assert.False(next.IsGroup);
    }
}

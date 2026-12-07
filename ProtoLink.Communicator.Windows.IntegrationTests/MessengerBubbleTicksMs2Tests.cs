using System.Reflection;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// MS2 — restore per-message ✓/✓✓ for mine and peer; DeliveryStatus.Read + unread helpers remain.
/// </summary>
[Trait("Category", "Offline")]
public class MessengerBubbleTicksMs2Tests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var view = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
            if (File.Exists(view))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Communicator.Windows repo root from " + AppContext.BaseDirectory);
    }

    [Fact]
    public void MessageViewModel_ShowTicks_MineAndPeer_ReadUsesDoubleTick()
    {
        var mineSent = new MessageViewModel
        {
            IsFromMe = true,
            DeliveryStatus = MessageDeliveryStatus.Sent
        };
        Assert.True(mineSent.ShowTicks);
        Assert.Equal("✓", mineSent.TicksText);

        var peerRead = new MessageViewModel
        {
            IsFromMe = false,
            DeliveryStatus = MessageDeliveryStatus.Read
        };
        Assert.True(peerRead.ShowTicks);
        Assert.Equal("✓✓", peerRead.TicksText);

        var uploading = new MessageViewModel
        {
            IsFromMe = true,
            DeliveryStatus = MessageDeliveryStatus.Uploading
        };
        Assert.False(uploading.ShowTicks);
        Assert.True(uploading.ShowUploadProgress);

        var failed = new MessageViewModel
        {
            IsFromMe = true,
            DeliveryStatus = MessageDeliveryStatus.Failed
        };
        Assert.False(failed.ShowTicks);
        Assert.True(failed.ShowFailedActions);
        Assert.Equal(0.7, failed.BubbleOpacity);
    }

    [Fact]
    public void MessageViewModel_ExposesTickProperties()
    {
        var type = typeof(MessageViewModel);
        Assert.NotNull(type.GetProperty("ShowTicks", BindingFlags.Instance | BindingFlags.Public));
        Assert.NotNull(type.GetProperty("TicksText", BindingFlags.Instance | BindingFlags.Public));
    }

    [Fact]
    public void MessengerView_BindsBubbleTickChrome()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        var text = File.ReadAllText(path);

        Assert.Contains("TicksText", text, StringComparison.Ordinal);
        Assert.Contains("ShowTicks", text, StringComparison.Ordinal);
        Assert.Contains("DeliveryStatus", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ContactUnreadPaint_StillPreservesBadgeCounts()
    {
        var peer = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var rows = new[]
        {
            new Contact { Id = peer, Name = "peer", IsGroup = false, UnreadCount = 4 }
        };
        var snap = MessengerContactUnreadPaint.Snapshot(rows);
        Assert.Equal(4, MessengerContactUnreadPaint.Lookup(snap, peer, isGroup: false));
    }
}

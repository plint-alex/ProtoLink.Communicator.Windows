using System.Reflection;
using System.Text.RegularExpressions;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// MS1 — no per-message ✓/✓✓ chrome; DeliveryStatus.Read + unread helpers remain.
/// </summary>
[Trait("Category", "Offline")]
public class MessengerBubbleTicksMs1Tests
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
    public void MessageViewModel_HasNoShowTicksOrTicksText()
    {
        var type = typeof(MessageViewModel);
        Assert.Null(type.GetProperty("ShowTicks", BindingFlags.Instance | BindingFlags.Public));
        Assert.Null(type.GetProperty("TicksText", BindingFlags.Instance | BindingFlags.Public));
    }

    [Fact]
    public void MessageViewModel_DeliveryStatusRead_StillSettable_FailedChromeIntact()
    {
        var mine = new MessageViewModel
        {
            IsFromMe = true,
            DeliveryStatus = MessageDeliveryStatus.Read
        };
        Assert.Equal(MessageDeliveryStatus.Read, mine.DeliveryStatus);
        Assert.False(mine.ShowFailedActions);
        Assert.False(mine.ShowUploadProgress);

        mine.DeliveryStatus = MessageDeliveryStatus.Failed;
        Assert.True(mine.ShowFailedActions);
        Assert.Equal(0.7, mine.BubbleOpacity);

        mine.DeliveryStatus = MessageDeliveryStatus.Uploading;
        Assert.True(mine.ShowUploadProgress);
    }

    [Fact]
    public void MessengerView_HasNoBubbleTickBindings()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        var text = File.ReadAllText(path);

        Assert.DoesNotContain("TicksText", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowTicks", text, StringComparison.Ordinal);
        Assert.DoesNotContain("✓✓", text, StringComparison.Ordinal);
        Assert.False(
            Regex.IsMatch(text, @"Text=""✓"""),
            "Lone single-tick glyph must not appear in MessengerView.xaml");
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

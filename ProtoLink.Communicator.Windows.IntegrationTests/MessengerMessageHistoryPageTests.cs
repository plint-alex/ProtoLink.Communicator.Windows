using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerMessageHistoryPageTests
{
    [Fact]
    public void MergeMessagePages_RecentPrefer_KeepsOlderIds()
    {
        var older = new MessageViewModel
        {
            EntityId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
            Text = "old",
            Timestamp = DateTime.UtcNow.AddHours(-2)
        };
        var recentA = new MessageViewModel
        {
            EntityId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"),
            Text = "new",
            Timestamp = DateTime.UtcNow.AddHours(-1)
        };
        var recentUpdated = new MessageViewModel
        {
            EntityId = older.EntityId,
            Text = "old-updated",
            Timestamp = older.Timestamp
        };

        var merged = MessengerViewModel.MergeMessagePages(
            new[] { older },
            new[] { recentA, recentUpdated },
            preferIncoming: true);

        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, m => m.EntityId == recentA.EntityId && m.Text == "new");
        Assert.Contains(merged, m => m.EntityId == older.EntityId && m.Text == "old-updated");
    }

    [Fact]
    public void MergeMessagePages_OlderPrefer_KeepsExistingOverlap()
    {
        var existing = new MessageViewModel
        {
            EntityId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),
            Text = "kept",
            Timestamp = DateTime.UtcNow.AddHours(-3)
        };
        var olderPage = new MessageViewModel
        {
            EntityId = existing.EntityId,
            Text = "stale",
            Timestamp = existing.Timestamp
        };
        var olderOnly = new MessageViewModel
        {
            EntityId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd"),
            Text = "older",
            Timestamp = DateTime.UtcNow.AddHours(-4)
        };

        var merged = MessengerViewModel.MergeMessagePages(
            new[] { existing },
            new[] { olderPage, olderOnly },
            preferIncoming: false);

        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, m => m.EntityId == existing.EntityId && m.Text == "kept");
        Assert.Contains(merged, m => m.EntityId == olderOnly.EntityId);
    }

    [Fact]
    public void PageSize_IsModestBoundedWindow()
    {
        Assert.Equal(100, MessengerMessageHistoryPage.PageSize);
        Assert.True(MessengerMessageHistoryPage.PageSize <= 100);
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(101, true)]
    [InlineData(99, false)]
    [InlineData(0, false)]
    public void HasMoreOlder_WhenPageFull(int rows, bool expected) =>
        Assert.Equal(expected, MessengerMessageHistoryPage.HasMoreOlder(rows));

    [Fact]
    public void NextOlderSkip_UsesFetchedHighWater()
    {
        Assert.Equal(0, MessengerMessageHistoryPage.NextOlderSkip(0));
        Assert.Equal(100, MessengerMessageHistoryPage.NextOlderSkip(100));
        Assert.Equal(250, MessengerMessageHistoryPage.NextOlderSkip(250));
        Assert.Equal(0, MessengerMessageHistoryPage.NextOlderSkip(-5));
    }

    [Fact]
    public void AfterRecentFetch_KeepsOlderHighWater()
    {
        Assert.Equal(100, MessengerMessageHistoryPage.AfterRecentFetch(0, 100));
        Assert.Equal(250, MessengerMessageHistoryPage.AfterRecentFetch(250, 100));
        Assert.Equal(100, MessengerMessageHistoryPage.AfterRecentFetch(50, 100));
    }

    [Fact]
    public void AfterOlderFetch_AdvancesSkipWindow()
    {
        Assert.Equal(200, MessengerMessageHistoryPage.AfterOlderFetch(100, 100));
        Assert.Equal(150, MessengerMessageHistoryPage.AfterOlderFetch(100, 50));
        Assert.Equal(100, MessengerMessageHistoryPage.AfterOlderFetch(100, 0));
    }

    [Fact]
    public void ShouldRequestOlderOnScroll_OpenLayoutAtTop_DoesNotAutoPage()
    {
        // Open/layout: offset still 0, no upward VerticalChange — must not LoadOlder.
        Assert.False(MessengerMessageHistoryPage.ShouldRequestOlderOnScroll(
            stickToBottom: false,
            loadingOlder: false,
            canLoadOlder: true,
            verticalOffset: 0,
            verticalChange: 0));

        Assert.False(MessengerMessageHistoryPage.ShouldRequestOlderOnScroll(
            stickToBottom: true,
            loadingOlder: false,
            canLoadOlder: true,
            verticalOffset: 0,
            verticalChange: 0));

        // Stick settle scrolls down (positive change) — still no older page.
        Assert.False(MessengerMessageHistoryPage.ShouldRequestOlderOnScroll(
            stickToBottom: false,
            loadingOlder: false,
            canLoadOlder: true,
            verticalOffset: 0,
            verticalChange: 120));
    }

    [Fact]
    public void ShouldRequestOlderOnScroll_UserScrollUpNearTop_RequestsPage()
    {
        Assert.True(MessengerMessageHistoryPage.ShouldRequestOlderOnScroll(
            stickToBottom: false,
            loadingOlder: false,
            canLoadOlder: true,
            verticalOffset: 40,
            verticalChange: -12));

        Assert.False(MessengerMessageHistoryPage.ShouldRequestOlderOnScroll(
            stickToBottom: false,
            loadingOlder: false,
            canLoadOlder: true,
            verticalOffset: 200,
            verticalChange: -12));

        Assert.False(MessengerMessageHistoryPage.ShouldRequestOlderOnScroll(
            stickToBottom: false,
            loadingOlder: true,
            canLoadOlder: true,
            verticalOffset: 0,
            verticalChange: -12));

        Assert.False(MessengerMessageHistoryPage.ShouldRequestOlderOnScroll(
            stickToBottom: false,
            loadingOlder: false,
            canLoadOlder: false,
            verticalOffset: 0,
            verticalChange: -12));
    }
}

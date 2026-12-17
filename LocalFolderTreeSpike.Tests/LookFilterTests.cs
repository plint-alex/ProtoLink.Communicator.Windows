using System.IO;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class LookFilterTests
{
    [Fact]
    public void Local_look_hides_cloud_only_Add_rows()
    {
        var local = File("a.txt", BytePlanKind.None, cloudKnown: true);
        var cloudOnly = File("_cloud.txt", BytePlanKind.Add, cloudKnown: true);
        var localOnly = File("gone-from-cloud.txt", BytePlanKind.Remove, cloudKnown: true);

        Assert.True(LookFilter.IsVisible(local, LookMode.Local));
        Assert.False(LookFilter.IsVisible(cloudOnly, LookMode.Local));
        Assert.True(LookFilter.IsVisible(localOnly, LookMode.Local));
    }

    [Fact]
    public void Cloud_look_hides_local_only_Remove_rows_and_unknown_cloud()
    {
        var mapped = File("a.txt", BytePlanKind.None, cloudKnown: true);
        var cloudOnly = File("_cloud.txt", BytePlanKind.Add, cloudKnown: true);
        var localOnly = File("gone-from-cloud.txt", BytePlanKind.Remove, cloudKnown: true);
        var notYetCloud = File("pending.txt", BytePlanKind.None, cloudKnown: false);

        Assert.True(LookFilter.IsVisible(mapped, LookMode.Cloud));
        Assert.True(LookFilter.IsVisible(cloudOnly, LookMode.Cloud));
        Assert.False(LookFilter.IsVisible(localOnly, LookMode.Cloud));
        Assert.False(LookFilter.IsVisible(notYetCloud, LookMode.Cloud));
    }

    [Fact]
    public void Combined_look_keeps_union_and_sync_chrome()
    {
        var update = File("a.txt", BytePlanKind.Update, cloudKnown: true) with
        {
            Chrome = SpikeChromeKind.MappedNotSynced
        };
        var cloudOnly = File("_cloud.txt", BytePlanKind.Add, cloudKnown: true) with
        {
            Chrome = SpikeChromeKind.Cloud
        };
        var localOnly = File("gone.txt", BytePlanKind.Remove, cloudKnown: true) with
        {
            Chrome = SpikeChromeKind.Local
        };

        Assert.True(LookFilter.IsVisible(update, LookMode.Combined));
        Assert.True(LookFilter.IsVisible(cloudOnly, LookMode.Combined));
        Assert.True(LookFilter.IsVisible(localOnly, LookMode.Combined));

        Assert.Equal("MappedNotSynced", LookFilter.StatusDisplay(update, LookMode.Combined));
        Assert.Equal("Update", LookFilter.BytePlanDisplay(update, LookMode.Combined));
        Assert.Equal(SpikeChromeKind.MappedNotSynced, LookFilter.DisplayChrome(update, LookMode.Combined));
    }

    [Fact]
    public void Local_and_Cloud_looks_do_not_invent_sync_status_chrome()
    {
        var update = File("a.txt", BytePlanKind.Update, cloudKnown: true) with
        {
            Chrome = SpikeChromeKind.MappedNotSynced
        };

        Assert.Equal("—", LookFilter.StatusDisplay(update, LookMode.Local));
        Assert.Equal("—", LookFilter.BytePlanDisplay(update, LookMode.Local));
        Assert.Equal(SpikeChromeKind.Incomplete, LookFilter.DisplayChrome(update, LookMode.Local));

        Assert.Equal("—", LookFilter.StatusDisplay(update, LookMode.Cloud));
        Assert.Equal("—", LookFilter.BytePlanDisplay(update, LookMode.Cloud));
        Assert.Equal(SpikeChromeKind.Incomplete, LookFilter.DisplayChrome(update, LookMode.Cloud));
    }

    [Fact]
    public void ProjectRecords_filters_children_by_active_look()
    {
        var parent = Path.Combine(Path.GetTempPath(), "lco1-" + Guid.NewGuid().ToString("N"));
        var stamp = DateTimeOffset.Parse("2026-12-17T13:00:00Z");
        var items = new[]
        {
            new LocalItemRecord
            {
                FullPath = Path.Combine(parent, "keep-local.txt"),
                Name = "keep-local.txt",
                IsDirectory = false,
                SizeBytes = 1,
                ContentHash = "aa",
                CloudMetaKnown = true,
                BytePlan = BytePlanKind.Remove,
                Chrome = SpikeChromeKind.Local,
                StateUpdatedAt = stamp
            },
            new LocalItemRecord
            {
                FullPath = Path.Combine(parent, "_cloud_only.txt"),
                Name = "_cloud_only.txt",
                IsDirectory = false,
                CloudMetaKnown = true,
                BytePlan = BytePlanKind.Add,
                Chrome = SpikeChromeKind.Cloud,
                StateUpdatedAt = stamp
            },
            new LocalItemRecord
            {
                FullPath = Path.Combine(parent, "both.txt"),
                Name = "both.txt",
                IsDirectory = false,
                SizeBytes = 2,
                ContentHash = "bb",
                CloudMetaKnown = true,
                BytePlan = BytePlanKind.None,
                Chrome = SpikeChromeKind.Mapped,
                StateUpdatedAt = stamp
            }
        };

        var localRows = ChildrenProjector.ProjectRecords(items, LookMode.Local);
        Assert.Equal(2, localRows.Count);
        Assert.DoesNotContain(localRows, r => r.Name == "_cloud_only.txt");
        Assert.All(localRows, r => Assert.Equal("—", r.StatusDisplay));

        var cloudRows = ChildrenProjector.ProjectRecords(items, LookMode.Cloud);
        Assert.Equal(2, cloudRows.Count);
        Assert.DoesNotContain(cloudRows, r => r.Name == "keep-local.txt");
        Assert.All(cloudRows, r => Assert.Equal("—", r.BytePlanDisplay));

        var combined = ChildrenProjector.ProjectRecords(items, LookMode.Combined);
        Assert.Equal(3, combined.Count);
        Assert.Contains(combined, r => r.Name == "_cloud_only.txt" && r.StatusDisplay == "Cloud");
        Assert.Contains(combined, r => r.Name == "keep-local.txt" && r.BytePlanDisplay == "Remove");
        Assert.Contains(combined, r => r.Name == "both.txt" && r.StatusDisplay == "Mapped");
    }

    private static LocalItemRecord File(string name, BytePlanKind plan, bool cloudKnown) =>
        new()
        {
            FullPath = @"C:\tmp\" + name,
            Name = name,
            IsDirectory = false,
            SizeBytes = plan == BytePlanKind.Add ? null : 1,
            ContentHash = plan == BytePlanKind.Add ? null : "h",
            CloudMetaKnown = cloudKnown,
            BytePlan = plan,
            Chrome = SpikeChromeKind.Incomplete,
            StateUpdatedAt = DateTimeOffset.Parse("2026-12-17T13:00:00Z")
        };
}

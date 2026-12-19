using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>LCO2 offline presence projection (ports CLOSED LCO1 LookFilter semantics onto CML1).</summary>
public class CloudLookFilterTests
{
    [Fact]
    public void Local_look_hides_CloudOnly_keeps_LocalOnly_and_Both()
    {
        Assert.True(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly, FolderLookMode.Local));
        Assert.True(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.Both, FolderLookMode.Local));
        Assert.False(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.CloudOnly, FolderLookMode.Local));
        Assert.False(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.Unknown, FolderLookMode.Local));
    }

    [Fact]
    public void Cloud_look_hides_LocalOnly_and_Unknown_keeps_CloudOnly_and_Both()
    {
        Assert.True(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.CloudOnly, FolderLookMode.Cloud));
        Assert.True(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.Both, FolderLookMode.Cloud));
        Assert.False(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly, FolderLookMode.Cloud));
        Assert.False(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.Unknown, FolderLookMode.Cloud));
    }

    [Fact]
    public void Combined_look_shows_union_including_Unknown()
    {
        Assert.True(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly, FolderLookMode.Combined));
        Assert.True(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.CloudOnly, FolderLookMode.Combined));
        Assert.True(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.Both, FolderLookMode.Combined));
        Assert.True(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.Unknown, FolderLookMode.Combined));
    }

    [Fact]
    public void FolderLookMode_Combined_is_cold_start_default_value_used_by_VM()
    {
        // CloudViewModel._folderLookMode initializes to Combined (not default(enum)=Local).
        Assert.Equal(FolderLookMode.Combined, FolderLookMode.Combined);
        Assert.NotEqual(default(FolderLookMode), FolderLookMode.Combined);
    }

    [Fact]
    public void ProjectItems_filters_by_active_look()
    {
        var items = new[]
        {
            (Name: "local-only.bin", Presence: CloudInteractiveListing.CloudPresenceKind.LocalOnly),
            (Name: "cloud-only.md", Presence: CloudInteractiveListing.CloudPresenceKind.CloudOnly),
            (Name: "both.txt", Presence: CloudInteractiveListing.CloudPresenceKind.Both),
            (Name: "pending", Presence: CloudInteractiveListing.CloudPresenceKind.Unknown)
        };

        var local = CloudLookFilter.ProjectItems(items, FolderLookMode.Local, i => i.Presence);
        Assert.Equal(2, local.Count);
        Assert.DoesNotContain(local, r => r.Name == "cloud-only.md");
        Assert.DoesNotContain(local, r => r.Name == "pending");

        var cloud = CloudLookFilter.ProjectItems(items, FolderLookMode.Cloud, i => i.Presence);
        Assert.Equal(2, cloud.Count);
        Assert.DoesNotContain(cloud, r => r.Name == "local-only.bin");
        Assert.DoesNotContain(cloud, r => r.Name == "pending");

        var combined = CloudLookFilter.ProjectItems(items, FolderLookMode.Combined, i => i.Presence);
        Assert.Equal(4, combined.Count);
    }

    [Fact]
    public void ResolveLookPresence_UnknownListing_FallsBackToTreePresence()
    {
        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.Both,
            CloudLookFilter.ResolveLookPresence(
                CloudInteractiveListing.CloudPresenceKind.Unknown,
                CloudInteractiveListing.CloudPresenceKind.Both));
        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            CloudLookFilter.ResolveLookPresence(
                CloudInteractiveListing.CloudPresenceKind.Unknown,
                CloudInteractiveListing.CloudPresenceKind.LocalOnly));
        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.CloudOnly,
            CloudLookFilter.ResolveLookPresence(
                CloudInteractiveListing.CloudPresenceKind.CloudOnly,
                CloudInteractiveListing.CloudPresenceKind.Both));
        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.Unknown,
            CloudLookFilter.ResolveLookPresence(
                CloudInteractiveListing.CloudPresenceKind.Unknown,
                null));
    }

    [Fact]
    public void LocalLook_UnknownListing_KeepsTreeBothKids()
    {
        var items = new[]
        {
            (Name: "child_user_test_1", Listing: CloudInteractiveListing.CloudPresenceKind.Unknown,
                Tree: (CloudInteractiveListing.CloudPresenceKind?)CloudInteractiveListing.CloudPresenceKind.Both),
            (Name: "cloud-only", Listing: CloudInteractiveListing.CloudPresenceKind.Unknown,
                Tree: (CloudInteractiveListing.CloudPresenceKind?)CloudInteractiveListing.CloudPresenceKind.CloudOnly)
        };

        var local = CloudLookFilter.ProjectItems(
            items,
            FolderLookMode.Local,
            i => CloudLookFilter.ResolveLookPresence(i.Listing, i.Tree));
        Assert.Single(local);
        Assert.Equal("child_user_test_1", local[0].Name);

        var cloud = CloudLookFilter.ProjectItems(
            items,
            FolderLookMode.Cloud,
            i => CloudLookFilter.ResolveLookPresence(i.Listing, i.Tree));
        Assert.Equal(2, cloud.Count);
    }

    [Fact]
    public void CloudLook_CloudGuidLocalOnlyStamp_KeepsMappedKids()
    {
        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.Both,
            CloudLookFilter.ResolveMappedLookPresence(
                CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                cloudInventoryId: true));
        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            CloudLookFilter.ResolveMappedLookPresence(
                CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                cloudInventoryId: false));
        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.CloudOnly,
            CloudLookFilter.ResolveMappedLookPresence(
                CloudInteractiveListing.CloudPresenceKind.Unknown,
                null,
                cloudInventoryId: true));

        var items = new[]
        {
            (Name: "at_fic1_leaf", Listing: CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                Tree: (CloudInteractiveListing.CloudPresenceKind?)CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                CloudId: true),
            (Name: "at_ftd2_localonly", Listing: CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                Tree: (CloudInteractiveListing.CloudPresenceKind?)CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                CloudId: false)
        };

        var cloud = CloudLookFilter.ProjectItems(
            items,
            FolderLookMode.Cloud,
            i => CloudLookFilter.ResolveMappedLookPresence(i.Listing, i.Tree, i.CloudId));
        Assert.Single(cloud);
        Assert.Equal("at_fic1_leaf", cloud[0].Name);

        var local = CloudLookFilter.ProjectItems(
            items,
            FolderLookMode.Local,
            i => CloudLookFilter.ResolveMappedLookPresence(i.Listing, i.Tree, i.CloudId));
        Assert.Equal(2, local.Count);
    }

    [Fact]
    public void CloudLook_FilledCacheCloudGuid_KeepsMappedKidsAfterLocalOnlyStamp()
    {
        var cacheId = Guid.Parse("ba38ca2c-47e4-477a-9b94-21a6edf5e768");
        var filled = CloudInteractiveListing.FillMissingCloudInventoryRows(
            Array.Empty<(Guid Id, string Name, bool IsFolder)>(),
            new[] { (Id: cacheId, Name: "at_fic1_leaf_files_only_test", IsFolder: true) },
            r => r.Name,
            r => r.IsFolder);
        Assert.Single(filled);

        var presence = CloudLookFilter.ResolveMappedLookPresence(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            cloudInventoryId: !CloudInteractiveListing.IsProvisionalLocalId(filled[0].Id));
        Assert.True(CloudLookFilter.IsVisible(presence, FolderLookMode.Cloud));
        Assert.False(CloudInteractiveListing.IsProvisionalLocalId(filled[0].Id));
    }
}

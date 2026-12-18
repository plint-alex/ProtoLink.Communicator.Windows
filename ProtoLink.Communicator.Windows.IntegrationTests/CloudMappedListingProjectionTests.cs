using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class CloudMappedListingProjectionTests
{
    private sealed record TestCloudRow(string Name, bool IsFolder);

    [Fact]
    public void MergeMappedLocalUnion_Fic1_SoftReadyOmittingDiskFixtures_StillProjectsHumanNames()
    {
        // Soft Only Soft Ready live UT1 (1.2.62 FAIL): Soft Ready/Api listing started at
        // at_fnu1_* while disk still had at_fic1_*. Union must keep disk-present human names.
        var cloud = new[]
        {
            new TestCloudRow("at_fnu1_parent_with_kid_test", true),
            new TestCloudRow("at_fnu1_leaf_files_only_test", true)
        };
        var disk = new[]
        {
            new CloudInteractiveListing.LocalDiskChild(
                "at_fic1_parent_with_kid_test", true, new DateTime(2026, 12, 17, 13, 31, 10, DateTimeKind.Utc)),
            new CloudInteractiveListing.LocalDiskChild(
                "at_fic1_leaf_files_only_test", true, new DateTime(2026, 12, 17, 13, 31, 10, DateTimeKind.Utc)),
            new CloudInteractiveListing.LocalDiskChild(
                "at_fnu1_parent_with_kid_test", true, new DateTime(2026, 12, 17, 13, 43, 37, DateTimeKind.Utc)),
            new CloudInteractiveListing.LocalDiskChild(
                "at_fnu1_leaf_files_only_test", true, new DateTime(2026, 12, 17, 13, 43, 25, DateTimeKind.Utc))
        };

        var merged = CloudInteractiveListing.MergeMappedLocalUnion(
            cloud,
            nameOf: r => r.Name,
            isFolderOf: r => r.IsFolder,
            disk);

        Assert.Contains(merged, m => m.LeafName == "at_fic1_parent_with_kid_test");
        Assert.Contains(merged, m => m.LeafName == "at_fic1_leaf_files_only_test");
        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            merged.Single(m => m.LeafName == "at_fic1_parent_with_kid_test").Presence);
    }

    [Fact]
    public void MergeMappedLocalUnion_Fic1_MappedContentsOrdersByLeafNameNotLastWrite()
    {
        // LastWrite-desc put older FIC1 parent below the Soft Only contents viewport.
        // Name order matches the Folders tree so at_fic1_* stay in the first a11y page.
        var cloud = new[]
        {
            new TestCloudRow("at_fnu1_parent_with_kid_test", true),
            new TestCloudRow("readme.txt", false)
        };
        var older = new DateTime(2026, 12, 17, 13, 31, 10, DateTimeKind.Utc);
        var newer = new DateTime(2026, 12, 17, 13, 43, 37, DateTimeKind.Utc);
        var disk = new[]
        {
            new CloudInteractiveListing.LocalDiskChild("at_fic1_parent_with_kid_test", true, older),
            new CloudInteractiveListing.LocalDiskChild("at_fic1_leaf_files_only_test", true, older),
            new CloudInteractiveListing.LocalDiskChild("at_fnu1_parent_with_kid_test", true, newer),
            new CloudInteractiveListing.LocalDiskChild("readme.txt", false, newer)
        };

        var merged = CloudInteractiveListing.MergeMappedLocalUnion(
            cloud,
            nameOf: r => r.Name,
            isFolderOf: r => r.IsFolder,
            disk);

        var folderNames = merged.Where(m => m.IsFolder).Select(m => m.LeafName).ToList();
        Assert.Equal(
            new[]
            {
                "at_fic1_leaf_files_only_test",
                "at_fic1_parent_with_kid_test",
                "at_fnu1_parent_with_kid_test"
            },
            folderNames);
        Assert.Equal("readme.txt", merged.Last().LeafName);
        Assert.True(folderNames.IndexOf("at_fic1_parent_with_kid_test") < 24);
    }

    [Fact]
    public void PreferHumanFolderTreeName_Fic1_SoftReadyKeepsHumanLeafOnMappedGuid()
    {
        var mapped = Guid.Parse("2af762fd-c685-4c9f-b43f-d103a9d861fd");
        var placeholder = CloudInteractiveListing.UnresolvedFolderUiPlaceholder(mapped);
        var kept = CloudFolderTree.PreferHumanFolderTreeName(
            "at_fic1_parent_with_kid_test",
            placeholder,
            mapped,
            CloudInteractiveListing.IsSyntheticFolderUiLabel,
            CloudInteractiveListing.IsUnresolvedFolderPlaceholder);
        Assert.Equal("at_fic1_parent_with_kid_test", kept);
    }
}

using ProtoLink.Communicator.Windows.Navigation;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class QuickStoreLocalRootTests
{
    [Fact]
    public void RootId_IsStable_And_Marked()
    {
        var a = QuickStoreLocalRoot.RootId(@"C:\Temp\Qsl1Demo");
        var b = QuickStoreLocalRoot.RootId(@"C:\Temp\Qsl1Demo\");
        Assert.Equal(a, b);
        Assert.True(QuickStoreLocalRoot.IsLocalRootId(a));
        Assert.True(QuickStoreLocalRoot.IsLocalBrowseId(a));
        Assert.False(QuickStoreLocalRoot.IsLocalChildId(a));
        Assert.False(CloudInteractiveListingMarker.IsCml1(a));
    }

    [Fact]
    public void ChildId_Differs_From_Root_And_Cml1()
    {
        var root = QuickStoreLocalRoot.RootId(@"D:\Notes\Demo");
        var child = QuickStoreLocalRoot.ChildId(@"D:\Notes\Demo", "sub/file.txt");
        Assert.NotEqual(root, child);
        Assert.True(QuickStoreLocalRoot.IsLocalChildId(child));
        Assert.True(QuickStoreLocalRoot.IsLocalBrowseId(child));
        Assert.False(QuickStoreLocalRoot.IsLocalRootId(child));
    }

    [Fact]
    public void UnmappedRoots_Excludes_Mapped_Coverage()
    {
        var roots = new[] { @"C:\LocalA", @"C:\LocalB\Nested" };
        var mappings = new[] { @"C:\LocalB" };
        var unmapped = QuickStoreLocalRoot.UnmappedRoots(roots, mappings);
        Assert.Single(unmapped);
        Assert.Contains(unmapped, r => r.Contains("LocalA", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MapLocalFolderCta_AddLocal_Allows_Unsigned()
    {
        Assert.True(MapLocalFolderCta.ShouldShowAddLocal(showSharedBrowseOnlyHint: false));
        Assert.False(MapLocalFolderCta.ShouldShowAddLocal(showSharedBrowseOnlyHint: true));
        Assert.False(MapLocalFolderCta.ShouldShow(
            isAuthenticated: false,
            showSharedBrowseOnlyHint: false,
            isCloudHubListing: true,
            canMutateListedFolder: false,
            isInsideMappedTree: false));
        Assert.True(MapLocalFolderCta.ShouldShowMap(
            isAuthenticated: true,
            showSharedBrowseOnlyHint: false,
            isCloudHubListing: true,
            canMutateListedFolder: false,
            isInsideMappedTree: false));
    }

    [Fact]
    public void AddLocalOnly_Strings_Differ_From_Map_HubCta()
    {
        var add = MapLocalFolderStrings.AddLocalOnlyCta("en");
        var map = MapLocalFolderStrings.HubCta("en");
        Assert.Contains("Add local folder", add, StringComparison.Ordinal);
        Assert.DoesNotContain("Cloud", add, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Cloud", map, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Tiny probe so QSL1 tests do not depend on CloudInteractiveListing internals beyond marker.</summary>
internal static class CloudInteractiveListingMarker
{
    public static bool IsCml1(Guid id)
    {
        var bytes = id.ToByteArray();
        return bytes[0] == 0xC1 && bytes[1] == 0x01;
    }
}

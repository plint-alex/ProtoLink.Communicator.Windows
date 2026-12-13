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
    public void ConfiguredRoots_Qsr1_Includes_Mapped_And_Unmapped()
    {
        var roots = new[] { @"C:\LocalA", @"C:\LocalB\Nested", @"C:\LocalA\" };
        var configured = QuickStoreLocalRoot.ConfiguredRoots(roots);
        Assert.Equal(2, configured.Count);
        Assert.Contains(configured, r => r.Contains("LocalA", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(configured, r => r.Contains("LocalB", StringComparison.OrdinalIgnoreCase));
        Assert.True(QuickStoreLocalRoot.IsBrowseHubId(QuickStoreLocalRoot.BrowseHubId));
        Assert.True(QuickStoreLocalRoot.ShouldSkipApiListing(QuickStoreLocalRoot.BrowseHubId));
    }

    [Fact]
    public void ExpandSetForCollapsedFirstPaint_Qse1_OnlyBrowseHub()
    {
        var hub = QuickStoreLocalRoot.BrowseHubId;
        var nested = Guid.NewGuid();
        var set = CloudFolderTree.ExpandSetForCollapsedFirstPaint(hub);
        Assert.Single(set);
        Assert.Contains(hub, set);
        Assert.DoesNotContain(nested, set);
        var refresh = CloudFolderTree.ExpandSetForRefresh(null, hub, new[] { hub, nested });
        Assert.Single(refresh);
        Assert.Contains(hub, refresh);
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

    [Fact]
    public void ShouldSkipApiListing_For_Qsl1_Browse_Ids()
    {
        var root = QuickStoreLocalRoot.RootId(@"C:\Temp\Qsl1SkipApi");
        var child = QuickStoreLocalRoot.ChildId(@"C:\Temp\Qsl1SkipApi", "kid");
        Assert.True(QuickStoreLocalRoot.ShouldSkipApiListing(root));
        Assert.True(QuickStoreLocalRoot.ShouldSkipApiListing(child));
        Assert.False(QuickStoreLocalRoot.ShouldSkipApiListing(Guid.NewGuid()));
    }

    [Fact]
    public void UnmappedRoots_Includes_Disposable_Fixture_Under_Notes_Parent()
    {
        // AT-QSL1-2 plant: qsl1-test-* under MyNotesFolder/ProtoLinkTests while maps stay User_Test_1.
        var notesParent = @"D:\tmp\MyNotesFolder";
        var fixture = @"D:\tmp\MyNotesFolder\ProtoLinkTests\disposable\qsl1-test-demo";
        var unmapped = QuickStoreLocalRoot.UnmappedRoots(
            new[] { notesParent, fixture, @"D:\Cloud\User_Test_1" },
            new[] { @"D:\Cloud\User_Test_1", @"D:\- Projects\Protolink.ru" });
        Assert.Contains(unmapped, r => r.Contains("qsl1-test-demo", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(unmapped, r => r.Equals(notesParent, StringComparison.OrdinalIgnoreCase)
            || r.EndsWith("MyNotesFolder", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(unmapped, r => r.Contains("User_Test_1", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MergeAdditionalFolderRoots_Qsn1_NotesJoinSoftReadySeed()
    {
        // AT-QSN1-1/2: Soft Ready maps + Notes roots on first paint (no Api).
        var mapId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var notesPath = @"C:\Temp\Qsn1Notes";
        var notesId = QuickStoreLocalRoot.RootId(notesPath);
        var softOnly = new[] { new CloudFolderTree.Node(mapId, "MappedFolder") };
        var merged = CloudFolderTree.MergeAdditionalFolderRoots(
            softOnly,
            new[] { (notesId, "Qsn1Notes") });
        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, n => n.Id == mapId);
        Assert.Contains(merged, n => n.Id == notesId && n.Name == "Qsn1Notes");
        // Idempotent — second merge must not duplicate.
        var again = CloudFolderTree.MergeAdditionalFolderRoots(
            merged,
            new[] { (notesId, "Qsn1Notes") });
        Assert.Equal(2, again.Count);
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

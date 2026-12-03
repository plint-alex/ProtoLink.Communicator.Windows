using ProtoLink.Communicator.Windows.Navigation;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MapLocalFolderWizardParentTests
{
    private static readonly Guid MyCloud = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
    private static readonly Guid Drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
    private static readonly Guid DriveChild = Guid.Parse("edbcd1ad-ac92-48b1-bb66-631e6668a1a6");
    private static readonly Guid MyCloudChild = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static HashSet<Guid> KnownRoots() => new() { MyCloud, Drive };

    /// <summary>
    /// Live 2026-12-03 AT-MAP-2: LastOpen empty Drive-child → create-new must nest under My Cloud.
    /// </summary>
    [Fact]
    public void Resolve_ListedUnderDriveChild_ReturnsCanonicalMyCloud()
    {
        var crumbs = new[] { Drive, DriveChild };
        var parent = MapLocalFolderWizardParent.Resolve(
            MyCloud,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            crumbs,
            KnownRoots(),
            listedParentId: Drive);
        Assert.Equal(MyCloud, parent);
        Assert.True(MapLocalFolderWizardParent.IsListedUnderNonCanonicalCloudRoot(
            DriveChild, crumbs, MyCloud, KnownRoots(), Drive));
    }

    [Fact]
    public void Resolve_ListedUnderDriveViaParentOnly_ReturnsCanonicalMyCloud()
    {
        // Breadcrumb omitted Drive (sparse LastOpen) but ParentId is Drive CloudRoot.
        var parent = MapLocalFolderWizardParent.Resolve(
            MyCloud,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            breadcrumbIds: new[] { DriveChild },
            KnownRoots(),
            listedParentId: Drive);
        Assert.Equal(MyCloud, parent);
    }

    /// <summary>
    /// Live 2026-12-03 tip 1.1.19 FAIL: Notes map with LastOpen Drive-child, no Drive crumb,
    /// null listedParent → must still pick My Cloud (not nest under edbcd1ad).
    /// </summary>
    [Fact]
    public void Resolve_SparseLastOpenDriveChild_NullParent_ReturnsCanonicalMyCloud()
    {
        var parent = MapLocalFolderWizardParent.Resolve(
            MyCloud,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            breadcrumbIds: new[] { DriveChild },
            KnownRoots(),
            listedParentId: null);
        Assert.Equal(MyCloud, parent);
        Assert.False(MapLocalFolderWizardParent.IsListedUnderNonCanonicalCloudRoot(
            DriveChild, new[] { DriveChild }, MyCloud, KnownRoots(), null));
        Assert.False(MapLocalFolderWizardParent.HasCanonicalMyCloudEvidence(
            DriveChild, new[] { DriveChild }, MyCloud, null));
    }

    [Fact]
    public void Resolve_EmptyCrumbs_NullParent_MultiRoot_ReturnsCanonicalMyCloud()
    {
        var parent = MapLocalFolderWizardParent.Resolve(
            MyCloud,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            breadcrumbIds: Array.Empty<Guid>(),
            KnownRoots(),
            listedParentId: null);
        Assert.Equal(MyCloud, parent);
    }

    /// <summary>
    /// Live tip 1.1.21 residual: Ensure fast-path left known roots = {MyCloud} only;
    /// sparse Drive-child must still resolve to My Cloud (not return listed).
    /// </summary>
    [Fact]
    public void Resolve_SparseDriveChild_SingleKnownMyCloudRoot_ReturnsCanonicalMyCloud()
    {
        var onlyMyCloud = new HashSet<Guid> { MyCloud };
        var parent = MapLocalFolderWizardParent.Resolve(
            MyCloud,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            breadcrumbIds: new[] { DriveChild },
            onlyMyCloud,
            listedParentId: null);
        Assert.Equal(MyCloud, parent);
    }

    /// <summary>
    /// Tip 1.1.22 live residual Mapping bypass: OfflineRestore crowned Drive-child as canonical
    /// (_myCloudRootId=listed=edbcd1ad, known={edbcd1ad}). PreferVerifiedLineage cannot help —
    /// HasCanonicalMyCloudEvidence(listed==canonical) keeps listed. Ensure must heal first.
    /// </summary>
    [Fact]
    public void Resolve_PollutedCanonicalEqualsListedDriveChild_KeepsListed_UntilEnsureHeals()
    {
        var pollutedKnown = new HashSet<Guid> { DriveChild };
        Assert.Equal(DriveChild, MapLocalFolderWizardParent.Resolve(
            DriveChild,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            breadcrumbIds: new[] { DriveChild },
            pollutedKnown,
            listedParentId: null));

        // After Ensure Api heal + PreferVerifiedLineage (fetch miss or Drive parent):
        var (parentId, crumbs) = MapLocalFolderWizardParent.PreferVerifiedLineage(
            uiListedParentId: null,
            uiBreadcrumbIds: new[] { DriveChild },
            fetchedMainParentId: Drive);
        Assert.Equal(MyCloud, MapLocalFolderWizardParent.Resolve(
            MyCloud,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            crumbs,
            KnownRoots(),
            parentId));
    }

    /// <summary>
    /// Live tip 1.1.21: offline LastOpen paints Drive-child under My Cloud; parent fetch soft-fails
    /// → PreferVerifiedLineage drops lied UI → Resolve → My Cloud (not edbcd1ad).
    /// </summary>
    [Fact]
    public void PreferVerifiedLineage_FetchMiss_ClearsLiedMyCloudUi_ResolveReturnsMyCloud()
    {
        var liedCrumbs = new[] { MyCloud, DriveChild };
        var (parentId, crumbs) = MapLocalFolderWizardParent.PreferVerifiedLineage(
            uiListedParentId: MyCloud,
            uiBreadcrumbIds: liedCrumbs,
            fetchedMainParentId: null);
        Assert.Null(parentId);
        Assert.Null(crumbs);
        Assert.Equal(MyCloud, MapLocalFolderWizardParent.Resolve(
            MyCloud,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            crumbs,
            KnownRoots(),
            parentId));
        // Without clear, lied UI would keep listed:
        Assert.Equal(DriveChild, MapLocalFolderWizardParent.Resolve(
            MyCloud,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            liedCrumbs,
            KnownRoots(),
            listedParentId: MyCloud));
    }

    [Fact]
    public void PreferVerifiedLineage_FetchedDrive_OverridesLiedUi_ResolveReturnsMyCloud()
    {
        var liedCrumbs = new[] { MyCloud, DriveChild };
        var (parentId, crumbs) = MapLocalFolderWizardParent.PreferVerifiedLineage(
            uiListedParentId: MyCloud,
            uiBreadcrumbIds: liedCrumbs,
            fetchedMainParentId: Drive);
        Assert.Equal(Drive, parentId);
        Assert.Equal(MyCloud, MapLocalFolderWizardParent.Resolve(
            MyCloud,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            crumbs,
            KnownRoots(),
            parentId));
    }

    /// <summary>
    /// Tip 1.1.20 live shape: Ensure must not hand Resolve a polluted Drive as myCloudRootId.
    /// Sparse fail-safe returns whatever canonical id Ensure retained — must be My Cloud.
    /// </summary>
    [Fact]
    public void Resolve_SparseLastOpen_WithRetainedMyCloud_NotPollutedDrive()
    {
        var pick = CloudRootSelection.PickWizardCreateParentRoot(
            new[]
            {
                new CloudRootSelection.Candidate(Drive, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
                new CloudRootSelection.Candidate(MyCloud, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
            },
            mappedCloudFolderIds: null,
            folderChildCountByRemoteId: new Dictionary<Guid, int> { [Drive] = 0, [MyCloud] = 0 },
            retainedCanonicalId: MyCloud);
        Assert.Equal(MyCloud, pick);
        Assert.Equal(MyCloud, MapLocalFolderWizardParent.Resolve(
            pick!.Value,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            breadcrumbIds: new[] { DriveChild },
            KnownRoots(),
            listedParentId: null));
    }

    [Fact]
    public void PreferFetchedListedParent_FetchedDriveOverridesLiedUiMyCloud()
    {
        var merged = MapLocalFolderWizardParent.PreferFetchedListedParent(MyCloud, Drive);
        Assert.Equal(Drive, merged);
        Assert.Equal(MyCloud, MapLocalFolderWizardParent.Resolve(
            MyCloud,
            DriveChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            breadcrumbIds: new[] { MyCloud, DriveChild },
            KnownRoots(),
            listedParentId: merged));
    }

    [Fact]
    public void Resolve_ListedUnderMyCloudChild_KeepsListed()
    {
        var crumbs = new[] { MyCloud, MyCloudChild };
        var parent = MapLocalFolderWizardParent.Resolve(
            MyCloud,
            MyCloudChild,
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            crumbs,
            KnownRoots(),
            listedParentId: MyCloud);
        Assert.Equal(MyCloudChild, parent);
    }

    [Fact]
    public void Resolve_HubOrMappedOrCloudRoot_ReturnsMyCloud()
    {
        Assert.Equal(MyCloud, MapLocalFolderWizardParent.Resolve(
            MyCloud, DriveChild, true, isCloudHubListing: true, false, false, null, KnownRoots()));
        Assert.Equal(MyCloud, MapLocalFolderWizardParent.Resolve(
            MyCloud, DriveChild, true, false, isInsideMappedTree: true, false, null, KnownRoots()));
        Assert.Equal(MyCloud, MapLocalFolderWizardParent.Resolve(
            MyCloud, MyCloud, true, false, false, listedIsForbiddenCloudRoot: true, null, KnownRoots()));
    }

    [Fact]
    public void Resolve_NoListed_ReturnsMyCloud()
    {
        Assert.Equal(MyCloud, MapLocalFolderWizardParent.Resolve(
            MyCloud, null, false, false, false, false, null, KnownRoots()));
    }
}

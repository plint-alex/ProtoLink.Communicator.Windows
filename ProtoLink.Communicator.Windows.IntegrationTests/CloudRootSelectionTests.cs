using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Navigation;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class CloudRootSelectionTests
{
    [Fact]
    public void PickCanonical_SingleRoot_ReturnsIt()
    {
        var id = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var roots = new[] { new CloudRootSelection.Candidate(id, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)) };
        Assert.Equal(id, CloudRootSelection.PickCanonical(roots));
    }

    [Fact]
    public void PickCanonical_PrefersNonMappedWhenDuplicate()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var mapped = new HashSet<Guid> { drive };
        Assert.Equal(healthy, CloudRootSelection.PickCanonical(roots, mapped));
    }

    [Fact]
    public void PickCanonical_WhenAllMapped_PrefersEarliestCreation()
    {
        var older = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var newer = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(newer, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(older, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var mapped = new HashSet<Guid> { older, newer };
        Assert.Equal(older, CloudRootSelection.PickCanonical(roots, mapped));
    }

    [Fact]
    public void PickCanonical_KeepsPreferredWhenInNonMappedPool()
    {
        var a = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var b = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(a, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(b, new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        Assert.Equal(b, CloudRootSelection.PickCanonical(roots, preferredId: b));
    }

    /// <summary>
    /// Agents FAIL 1.0.56: mappings [] → both roots non-mapped → earliest CreationTime crowned Drive;
    /// LastOpen healthy must win via preferredId so ShouldSkipLastOpenCloudRoot does not drop it.
    /// </summary>
    [Fact]
    public void PickCanonical_WhenMappingsEmpty_PrefersLastOpenOverEarliestDrive()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var mappedEmpty = new HashSet<Guid>();
        Assert.Equal(drive, CloudRootSelection.PickCanonical(roots, mappedEmpty));
        Assert.Equal(healthy, CloudRootSelection.PickCanonical(roots, mappedEmpty, preferredId: healthy));
        Assert.False(CloudRootSelection.ShouldSkipLastOpenCloudRoot(
            CloudEntityCodes.CloudRoot, healthy, healthy, cloudRootCountUnderUser: 2));
    }

    [Fact]
    public void ResolvePreferredCloudRootId_PrefersLastOpenCloudRootOverStaleMyCloud()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var known = new HashSet<Guid> { healthy, drive };
        Assert.Equal(healthy, CloudRootSelection.ResolvePreferredCloudRootId(known, healthy, drive));
        Assert.Equal(drive, CloudRootSelection.ResolvePreferredCloudRootId(known, Guid.NewGuid(), drive));
        Assert.Null(CloudRootSelection.ResolvePreferredCloudRootId(known, Guid.NewGuid(), Guid.Empty));
    }

    [Fact]
    public void PickWizardCreateParentRoot_NoRetained_PrefersEarliestCanonical_NotNewerDrive()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(roots));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(roots, new HashSet<Guid>()));
    }

    /// <summary>
    /// Live 2026-12-03: create-then-map under empty Drive 3e5a2d6e… — richness must crown canonical My Cloud.
    /// </summary>
    [Fact]
    public void PickWizardCreateParentRoot_PrefersRichCanonical_NotEmptyDriveEvenIfNewer()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var counts = new Dictionary<Guid, int> { [drive] = 0, [healthy] = 24 };
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(roots, folderChildCountByRemoteId: counts));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, new HashSet<Guid>(), counts));
    }

    /// <summary>
    /// Tip 1.1.20 live AT-MAP-2: Notes LastOpen stress → counts empty/hung; newer Drive must not
    /// overwrite retained richness My Cloud (Resolve then returned polluted Drive as "My Cloud").
    /// Tip 1.1.23 residual: Soft Ready no-crown leaves retained Empty — earliest seed still My Cloud.
    /// </summary>
    [Fact]
    public void PickWizardCreateParentRoot_EmptyCounts_KeepsRetainedMyCloud_NotNewerDrive()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var emptyCounts = new Dictionary<Guid, int> { [drive] = 0, [healthy] = 0 };
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(roots, folderChildCountByRemoteId: emptyCounts));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, emptyCounts, retainedCanonicalId: healthy));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, folderChildCountByRemoteId: null, retainedCanonicalId: healthy));
    }

    /// <summary>
    /// Tip 1.1.23 live AT-MAP-2: OfflineRestore no-crown left _myCloudRootId Empty (or LastOpen
    /// Drive-child not in Api pool). Ensure Pick must still choose earliest My Cloud — not newer
    /// empty Drive, even when Drive listing measured a sparse kid count.
    /// </summary>
    [Fact]
    public void PickWizardCreateParentRoot_EmptyOrDriveChildRetained_LiveDriveResidual_ReturnsMyCloud()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var driveChild = Guid.Parse("edbcd1ad-ac92-48b1-bb66-631e6668a1a6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var emptyCounts = new Dictionary<Guid, int> { [drive] = 0, [healthy] = 0 };
        var driveFavouredSparse = new Dictionary<Guid, int> { [drive] = 1 };

        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, emptyCounts, retainedCanonicalId: Guid.Empty));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, emptyCounts, retainedCanonicalId: null));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, emptyCounts, retainedCanonicalId: driveChild));
        // Unmeasured earliest My Cloud beats measured sparse Drive kid (LastOpen under Drive).
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, driveFavouredSparse, retainedCanonicalId: Guid.Empty));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, driveFavouredSparse, retainedCanonicalId: driveChild));
    }

    /// <summary>
    /// Tip 1.1.24 live AT-MAP-2 residual: online LastOpen resolve crowned _myCloudRootId=Drive
    /// (chain[0] under edbcd1ad…). Ensure Pick must heal to earliest My Cloud — sparse Drive kid
    /// (count=1) and empty My Cloud (count=0) must NOT keep Drive.
    /// </summary>
    [Fact]
    public void PickWizardCreateParentRoot_DriveRetained_SparseVsEmptyMyCloud_ReturnsMyCloud()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var emptyBoth = new Dictionary<Guid, int> { [drive] = 0, [healthy] = 0 };
        var driveSparseMyCloudEmpty = new Dictionary<Guid, int> { [drive] = 1, [healthy] = 0 };
        var driveOnlyMeasured = new Dictionary<Guid, int> { [drive] = 1 };

        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, emptyBoth, retainedCanonicalId: drive));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, driveSparseMyCloudEmpty, retainedCanonicalId: drive));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, driveOnlyMeasured, retainedCanonicalId: drive));
        // Resolve then uses Pick result as myCloudRootId — must not stay Drive.
        Assert.Equal(healthy, MapLocalFolderWizardParent.Resolve(
            healthy,
            Guid.Parse("edbcd1ad-ac92-48b1-bb66-631e6668a1a6"),
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            breadcrumbIds: new[] { Guid.Parse("edbcd1ad-ac92-48b1-bb66-631e6668a1a6") },
            new HashSet<Guid> { healthy, drive },
            listedParentId: drive));
    }

    /// <summary>
    /// Tip 1.1.25 live AT-MAP-2 residual (Session-1 2026-12-03): Api shape is the opposite of
    /// prior offline fixtures — Drive <c>3e5a2d6e…</c> CreationTime Feb-2026 (earliest) + kids=2
    /// (MyNotesFolder LastOpen + User_Test_1); My Cloud <c>8aec679c…</c> Sep-2026 + kids=0;
    /// ghosts self-parent. Earliest-sticky retained=Drive returned Drive. Fix: prefer
    /// non-self-parented MainParentId (My Cloud under user) over Drive/ghost twins.
    /// </summary>
    [Fact]
    public void PickWizardCreateParentRoot_LiveDriveEarliestRicherSelfParent_UserOwnedMyCloud_ReturnsMyCloud()
    {
        var userId = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var ghost = Guid.Parse("5c33e350-fedd-4385-97c0-7bae3d2c2c68");
        var twin = Guid.Parse("ba9266e9-ac45-46f3-9b6d-cdde2f4e2d35");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2026, 2, 28, 16, 35, 14, DateTimeKind.Utc), drive),
            new CloudRootSelection.Candidate(healthy, new DateTime(2026, 9, 5, 16, 54, 56, DateTimeKind.Utc), userId),
            new CloudRootSelection.Candidate(ghost, new DateTime(2026, 11, 26, 13, 27, 44, DateTimeKind.Utc), ghost),
            new CloudRootSelection.Candidate(twin, new DateTime(2026, 11, 18, 13, 58, 53, DateTimeKind.Utc), twin)
        };
        var liveCounts = new Dictionary<Guid, int>
        {
            [drive] = 2,
            [healthy] = 0,
            [ghost] = 0,
            [twin] = 0
        };

        Assert.True(CloudRootSelection.IsNonSelfParentedCloudRoot(healthy, userId));
        Assert.False(CloudRootSelection.IsNonSelfParentedCloudRoot(drive, drive));

        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, liveCounts, retainedCanonicalId: drive));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, liveCounts, retainedCanonicalId: Guid.Empty));
        Assert.Equal(healthy, MapLocalFolderWizardParent.Resolve(
            healthy,
            Guid.Parse("edbcd1ad-ac92-48b1-bb66-631e6668a1a6"),
            canMutateListedFolder: true,
            isCloudHubListing: false,
            isInsideMappedTree: false,
            listedIsForbiddenCloudRoot: false,
            breadcrumbIds: new[] { drive, Guid.Parse("edbcd1ad-ac92-48b1-bb66-631e6668a1a6") },
            new HashSet<Guid> { healthy, drive, ghost, twin },
            listedParentId: drive));
    }

    /// <summary>
    /// Hung My Cloud listing (key absent) + Drive measured kids must not steal retained My Cloud.
    /// </summary>
    [Fact]
    public void PickWizardCreateParentRoot_UnmeasuredRetained_IgnoresDriveFavouredCount()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        // My Cloud walk failed/omitted; Drive listing returned kids — retain healthy.
        var driveFavoured = new Dictionary<Guid, int> { [drive] = 3 };
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, driveFavoured, retainedCanonicalId: healthy));
    }

    [Fact]
    public void PickWizardCreateParentRoot_EarliestSticky_DriveRetainedOnlyWhenDominatesNonEmptyEarliest()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        // Earliest My Cloud sticky even when Drive measures more kids against empty My Cloud.
        var richerDriveVsEmpty = new Dictionary<Guid, int> { [drive] = 5, [healthy] = 0 };
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, richerDriveVsEmpty, retainedCanonicalId: healthy));
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, richerDriveVsEmpty, retainedCanonicalId: drive));
        // Drive retained may stick only when earliest itself has content and Drive dominates.
        var driveDominatesNonEmpty = new Dictionary<Guid, int> { [drive] = 30, [healthy] = 5 };
        Assert.Equal(drive, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, driveDominatesNonEmpty, retainedCanonicalId: drive));
        // Rich My Cloud heals Drive crown when Drive is not richer.
        var richerHealthy = new Dictionary<Guid, int> { [drive] = 0, [healthy] = 24 };
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, richerHealthy, retainedCanonicalId: drive));
    }

    /// <summary>
    /// Tip 1.1.22 live AT-MAP-2: Offline LastOpen crowned Drive-child as _myCloudRootId; Ensure must
    /// not fast-path (unproven) and Pick must ignore retained child not in Api CloudRoot pool.
    /// </summary>
    [Fact]
    public void WizardEnsureFastPath_AndPick_HealOfflineLastOpenDriveChildPollution()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var driveChild = Guid.Parse("edbcd1ad-ac92-48b1-bb66-631e6668a1a6");

        Assert.False(CloudRootSelection.CanUseWizardCloudRootFastPath(
            driveChild, knownCloudRootCount: 1, knownContainsMyCloud: true,
            myCloudIsMapped: false, cloudRootsProvenFromApi: false));
        Assert.True(CloudRootSelection.CanUseWizardCloudRootFastPath(
            healthy, knownCloudRootCount: 1, knownContainsMyCloud: true,
            myCloudIsMapped: false, cloudRootsProvenFromApi: true));

        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var counts = new Dictionary<Guid, int> { [drive] = 0, [healthy] = 24 };
        Assert.Equal(healthy, CloudRootSelection.PickWizardCreateParentRoot(
            roots, mappedCloudFolderIds: null, counts, retainedCanonicalId: driveChild));
    }

    [Fact]
    public void ShouldRefuseMapping_CloudRootCode()
    {
        Assert.True(CloudRootSelection.ShouldRefuseMapping(CloudEntityCodes.CloudRoot, Guid.NewGuid()));
        Assert.False(CloudRootSelection.ShouldRefuseMapping(CloudEntityCodes.CloudFolder, Guid.NewGuid()));
    }

    [Fact]
    public void ShouldRefuseMapping_KnownCloudRootIdWithoutCode()
    {
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var known = new HashSet<Guid> { drive };
        Assert.True(CloudRootSelection.ShouldRefuseMapping(null, drive, known));
        Assert.False(CloudRootSelection.ShouldRefuseMapping(
            CloudEntityCodes.CloudFolder, Guid.NewGuid(), known));
    }

    [Fact]
    public void ShouldSkipLastOpenCloudRoot_OnlyNonCanonicalWhenDuplicates()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        Assert.True(CloudRootSelection.ShouldSkipLastOpenCloudRoot(
            CloudEntityCodes.CloudRoot, drive, healthy, cloudRootCountUnderUser: 2));
        Assert.False(CloudRootSelection.ShouldSkipLastOpenCloudRoot(
            CloudEntityCodes.CloudRoot, healthy, healthy, cloudRootCountUnderUser: 2));
        Assert.False(CloudRootSelection.ShouldSkipLastOpenCloudRoot(
            CloudEntityCodes.CloudRoot, drive, healthy, cloudRootCountUnderUser: 1));
        Assert.False(CloudRootSelection.ShouldSkipLastOpenCloudRoot(
            CloudEntityCodes.CloudFolder, drive, healthy, cloudRootCountUnderUser: 2));
    }

    [Fact]
    public void ShouldFallbackToHubAfterListingFailure_OnKnownCloudRoot()
    {
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var known = new HashSet<Guid> { drive };
        Assert.True(CloudRootSelection.ShouldFallbackToHubAfterListingFailure(drive, known));
        Assert.False(CloudRootSelection.ShouldFallbackToHubAfterListingFailure(Guid.NewGuid(), known));
    }

    [Fact]
    public void PickCanonicalPreferringRichness_EmptyPreferredLosesToRicher()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var emptyTwin = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(emptyTwin, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var counts = new Dictionary<Guid, int> { [emptyTwin] = 0, [healthy] = 24 };
        Assert.Equal(healthy, CloudRootSelection.PickCanonicalPreferringRichness(
            roots, preferredId: emptyTwin, folderChildCountByRemoteId: counts));
        // AT-FPI1-5: sparse preferred (2 kids) still loses to richer sibling (24).
        Assert.Equal(healthy, CloudRootSelection.PickCanonicalPreferringRichness(
            roots, preferredId: emptyTwin,
            folderChildCountByRemoteId: new Dictionary<Guid, int> { [emptyTwin] = 2, [healthy] = 24 }));
        // Tied counts keep LastOpen preferred.
        Assert.Equal(emptyTwin, CloudRootSelection.PickCanonicalPreferringRichness(
            roots, preferredId: emptyTwin,
            folderChildCountByRemoteId: new Dictionary<Guid, int> { [emptyTwin] = 24, [healthy] = 24 }));
    }

    [Fact]
    public void PickCanonicalPreferringRichness_IncompleteProbeDropsSparseLastOpen()
    {
        // AT-FPI1-5 residual: probe omit healthy must not treat missing as 0 and keep sparse LastOpen.
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var emptyTwin = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var user = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(emptyTwin, new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc), emptyTwin),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc), user)
        };
        var incomplete = new Dictionary<Guid, int> { [emptyTwin] = 1 }; // healthy omitted
        Assert.Equal(healthy, CloudRootSelection.PickCanonicalPreferringRichness(
            roots, preferredId: emptyTwin, folderChildCountByRemoteId: incomplete));
    }

    [Fact]
    public void CloudRootDiscovery_ShouldClimbWhenOnlySelfParentedGhosts()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var ghost = Guid.Parse("5c33e350-fedd-4385-97c0-7bae3d2c2c68");
        var user = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
        var ghosts = new[]
        {
            new CloudRootSelection.Candidate(ghost, DateTime.UtcNow, ghost)
        };
        Assert.True(CloudRootDiscovery.ShouldClimbOwnedFolderAnchors(ghosts));
        var withHealthy = new[]
        {
            new CloudRootSelection.Candidate(ghost, DateTime.UtcNow, ghost),
            new CloudRootSelection.Candidate(healthy, DateTime.UtcNow, user)
        };
        Assert.False(CloudRootDiscovery.ShouldClimbOwnedFolderAnchors(withHealthy));
    }

    [Fact]
    public void PickCanonicalPreferringRichness_AfterAbsorbHealthyBeatsSparseGhost()
    {
        // Live AT-FPI1-5 after 1.2.19: ghost count=1, healthy maps parent count=2.
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var ghost = Guid.Parse("5c33e350-fedd-4385-97c0-7bae3d2c2c68");
        var user = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(ghost, new DateTime(2026, 11, 26, 0, 0, 0, DateTimeKind.Utc), ghost),
            new CloudRootSelection.Candidate(healthy, new DateTime(2026, 9, 5, 0, 0, 0, DateTimeKind.Utc), user)
        };
        var counts = new Dictionary<Guid, int> { [ghost] = 1, [healthy] = 2 };
        Assert.Equal(healthy, CloudRootSelection.PickCanonicalPreferringRichness(
            roots, preferredId: ghost, folderChildCountByRemoteId: counts));
    }

    /// <summary>
    /// Choose-from-Cloud empty-list class (MCP1 Win FAIL): bare PickCanonical crowns earliest
    /// empty Drive; richness (+ LastOpen when known) opens the folder-rich My Cloud humans see in hub.
    /// </summary>
    [Fact]
    public void PickerCloudRoot_EmptyDriveLosesToRichMyCloud()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        var roots = new[]
        {
            new CloudRootSelection.Candidate(drive, new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            new CloudRootSelection.Candidate(healthy, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        var mappedEmpty = new HashSet<Guid>();
        Assert.Equal(drive, CloudRootSelection.PickCanonical(roots, mappedEmpty));
        var counts = new Dictionary<Guid, int> { [drive] = 0, [healthy] = 12 };
        Assert.Equal(healthy, CloudRootSelection.PickCanonicalPreferringRichness(
            roots, mappedEmpty, preferredId: null, folderChildCountByRemoteId: counts));
        Assert.Equal(healthy, CloudRootSelection.PickCanonicalPreferringRichness(
            roots, mappedEmpty, preferredId: healthy, folderChildCountByRemoteId: counts));
        Assert.Equal(healthy, CloudRootSelection.PickCanonicalPreferringRichness(
            roots, mappedEmpty, preferredId: drive, folderChildCountByRemoteId: counts));
    }

    [Fact]
    public void ShouldSkipLastOpenCloudRoot_KnownRootWithoutLegacyCode()
    {
        var healthy = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var drive = Guid.Parse("3e5a2d6e-27ca-4c8b-89e6-e3cb253c05d6");
        Assert.True(CloudRootSelection.ShouldSkipLastOpenCloudRoot(
            "Облако", drive, healthy, cloudRootCountUnderUser: 2, entityIsKnownCloudRoot: true));
        Assert.False(CloudRootSelection.ShouldSkipLastOpenCloudRoot(
            "Облако", drive, healthy, cloudRootCountUnderUser: 2, entityIsKnownCloudRoot: false));
    }

    [Fact]
    public void IsNotesRootPath_NormalizesTrailingSeparators()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProtoLinkNotesRootTest");
        Directory.CreateDirectory(root);
        try
        {
            Assert.True(CloudRootSelection.IsNotesRootPath(root + Path.DirectorySeparatorChar, root));
            Assert.False(CloudRootSelection.IsNotesRootPath(Path.Combine(root, "child"), root));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }
}

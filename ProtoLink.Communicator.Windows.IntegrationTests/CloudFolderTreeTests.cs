using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class CloudFolderTreeTests
{
    [Fact]
    public void PickTreeRootId_PrefersPhotosLibraryWhenOnTrail()
    {
        var hub = CloudVirtualNodes.HubId;
        var root = Guid.NewGuid();
        var lib = Guid.NewGuid();
        var day = Guid.NewGuid();
        var crumbs = new (Guid, string?)[]
        {
            (hub, null),
            (root, CloudEntityCodes.CloudRoot),
            (lib, CloudEntityCodes.CloudFolder),
            (day, CloudEntityCodes.CloudFolder)
        };
        Assert.Equal(lib, CloudFolderTree.PickTreeRootId(crumbs, lib, CloudVirtualNodes.IsVirtual));
    }

    [Fact]
    public void PickTreeRootId_PrefersCloudRootWithoutPhotos()
    {
        var hub = CloudVirtualNodes.HubId;
        var root = Guid.NewGuid();
        var folder = Guid.NewGuid();
        var crumbs = new (Guid, string?)[]
        {
            (hub, null),
            (root, CloudEntityCodes.CloudRoot),
            (folder, CloudEntityCodes.CloudFolder)
        };
        Assert.Equal(root, CloudFolderTree.PickTreeRootId(crumbs, photosLibraryId: null, CloudVirtualNodes.IsVirtual));
    }

    [Fact]
    public void PickTreeRootId_E9f_MyCloudFirstCrumb_NoHub()
    {
        var root = Guid.NewGuid();
        var folder = Guid.NewGuid();
        var crumbs = new (Guid, string?)[]
        {
            (root, CloudEntityCodes.CloudRoot),
            (folder, CloudEntityCodes.CloudFolder)
        };
        Assert.Equal(root, CloudFolderTree.PickTreeRootId(crumbs, photosLibraryId: null, CloudVirtualNodes.IsVirtual));
    }

    [Fact]
    public void ResolveFoldersTreeRootId_Ftd2_PinsMyCloudWhenLastOpenIsNested()
    {
        var myCloud = Guid.NewGuid();
        var mapped = Guid.NewGuid();
        var provisional = Guid.NewGuid();
        var crumbs = new (Guid, string?)[]
        {
            (myCloud, CloudEntityCodes.CloudRoot),
            (mapped, CloudEntityCodes.CloudFolder),
            (provisional, CloudEntityCodes.CloudFolder)
        };
        Assert.Equal(
            myCloud,
            CloudFolderTree.ResolveFoldersTreeRootId(
                crumbs, photosLibraryId: null, myCloud, CloudVirtualNodes.IsVirtual));
        Assert.Equal(
            myCloud,
            CloudFolderTree.PickTreeRootId(crumbs, photosLibraryId: null, CloudVirtualNodes.IsVirtual));

        var nestedOnly = new (Guid, string?)[]
        {
            (provisional, CloudEntityCodes.CloudFolder)
        };
        Assert.Equal(
            myCloud,
            CloudFolderTree.ResolveFoldersTreeRootId(
                nestedOnly, photosLibraryId: null, myCloud, CloudVirtualNodes.IsVirtual));
        Assert.Equal(
            myCloud,
            CloudFolderTree.ResolveListingSoftFailStubRootId(
                nestedOnly, photosLibraryId: null, provisional, myCloud, CloudVirtualNodes.IsVirtual));
    }

    [Fact]
    public void Flatten_DepthAndSelection()
    {
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(a, "A"), new CloudFolderTree.Node(b, "B") },
            [a] = Array.Empty<CloudFolderTree.Node>(),
            [b] = Array.Empty<CloudFolderTree.Node>()
        };
        var rows = CloudFolderTree.Flatten(new CloudFolderTree.Node(root, "Root"), map, selectedId: b);
        Assert.Equal(3, rows.Count);
        Assert.Equal(0, rows[0].Depth);
        Assert.True(rows[2].Selected);
        Assert.Equal(b, rows[2].Id);
    }

    [Fact]
    public void SelectedFolderId_FileUsesParent()
    {
        var file = Guid.NewGuid();
        var parent = Guid.NewGuid();
        Assert.Equal(parent, CloudFolderTree.SelectedFolderId(isFileOpen: true, file, parent));
        Assert.Equal(file, CloudFolderTree.SelectedFolderId(isFileOpen: false, file, parent));
    }

    /// <summary>AT-FVS1-6: nested open under collapsed parent → expand ancestors + child selected.</summary>
    [Fact]
    public void ExpandSetForSelectedReveal_NestedUnderCollapsed_ParentExpandedChildSelected()
    {
        var root = Guid.NewGuid();
        var parent = Guid.NewGuid();
        var child = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(parent, "Parent") },
            [parent] = new[] { new CloudFolderTree.Node(child, "Child") }
        };
        var trail = new[] { root, parent, child };
        // Cold: only root expanded (parent collapsed) — child not visible.
        var collapsed = new HashSet<Guid> { root };
        Assert.DoesNotContain(
            child,
            CloudFolderTree.ProjectVisible(
                new CloudFolderTree.Node(root, "Root"),
                map,
                collapsed,
                loadedParentIds: new HashSet<Guid> { root, parent },
                selectedId: child).Select(r => r.Id));

        var expand = CloudFolderTree.ExpandSetForSelectedReveal(trail, map, child, root);
        Assert.Contains(root, expand);
        Assert.Contains(parent, expand);
        Assert.DoesNotContain(child, expand); // selected need not be expanded to be visible

        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expand,
            loadedParentIds: new HashSet<Guid> { root, parent },
            selectedId: child);
        Assert.Contains(child, rows.Select(r => r.Id));
        Assert.True(rows.Single(r => r.Id == child).Selected);
        Assert.True(rows.Single(r => r.Id == parent).IsExpanded);
    }

    [Fact]
    public void AncestorIdsToExpandForReveal_StopsAtSelected()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var ids = CloudFolderTree.AncestorIdsToExpandForReveal(new[] { a, b, c }, c);
        Assert.Equal(new[] { a, b }, ids);
        // Selected not on trail → expand full known trail (soft; map walk may refine).
        Assert.Equal(new[] { a, b }, CloudFolderTree.AncestorIdsToExpandForReveal(new[] { a, b }, Guid.NewGuid()));
        Assert.Empty(CloudFolderTree.AncestorIdsToExpandForReveal(new[] { a, b }, Guid.Empty));
    }

    [Fact]
    public void ProjectVisible_StartsCollapsed_HidesGrandchildren()
    {
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(a, "A") },
            [a] = new[] { new CloudFolderTree.Node(a1, "A1") }
        };
        var loaded = new HashSet<Guid> { root, a };
        var expanded = new HashSet<Guid> { root }; // root open → children visible, A collapsed
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expanded,
            loaded,
            selectedId: a);

        Assert.Equal(2, rows.Count);
        Assert.Equal(root, rows[0].Id);
        Assert.True(rows[0].IsExpanded);
        Assert.Equal(a, rows[1].Id);
        Assert.False(rows[1].IsExpanded);
        Assert.True(rows[1].CanExpand);
        Assert.DoesNotContain(rows, r => r.Id == a1);
    }

    [Fact]
    public void ProjectVisible_ExpandRevealsChildren()
    {
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(a, "A") },
            [a] = new[] { new CloudFolderTree.Node(a1, "A1") }
        };
        var loaded = new HashSet<Guid> { root, a };
        var expanded = new HashSet<Guid> { root, a };
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expanded,
            loaded,
            selectedId: null);

        Assert.Equal(3, rows.Count);
        Assert.Equal(a1, rows[2].Id);
        Assert.Equal(2, rows[2].Depth);
    }

    [Fact]
    public void ProjectVisible_Fnu1_UnknownUnloadedIsNotExpandable()
    {
        // AT-FNU1-1/5: kids not stamped/loaded → CanExpand=false (no lasting optimistic ▸).
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(a, "A") }
        };
        var loaded = new HashSet<Guid> { root }; // A not fetched yet
        var expanded = new HashSet<Guid> { root };
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expanded,
            loaded,
            selectedId: null);

        Assert.Equal(2, rows.Count);
        Assert.False(rows[1].CanExpand);
        Assert.False(rows[1].IsExpanded);
    }

    [Fact]
    public void ProjectVisible_LoadedEmptyIsLeaf()
    {
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(a, "A") },
            [a] = Array.Empty<CloudFolderTree.Node>()
        };
        var loaded = new HashSet<Guid> { root, a };
        var expanded = new HashSet<Guid> { root };
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expanded,
            loaded,
            selectedId: null);

        Assert.False(rows[1].CanExpand);
    }

    [Fact]
    public void ProjectVisible_Fne1_KnownEmptyUnloadedIsLeaf()
    {
        // AT-FNE1-4/5: Soft Ready / Ensure stamp empty folder-kids → no lasting ▸ even before Loaded.
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(a, "A") },
            [a] = Array.Empty<CloudFolderTree.Node>()
        };
        var loaded = new HashSet<Guid> { root }; // A stamped empty, not yet in Loaded
        var expanded = new HashSet<Guid> { root };
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expanded,
            loaded,
            selectedId: null);

        Assert.False(rows[1].CanExpand);
        Assert.False(rows[1].IsExpanded);
    }

    [Fact]
    public void ProjectVisible_Fne1_FilesOnlyFixtureIsLeaf()
    {
        // AT-FNE1-2/5: files never enter tree kids → empty dict entry = leaf.
        var root = Guid.NewGuid();
        var filesOnly = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(filesOnly, "Photos") },
            [filesOnly] = Array.Empty<CloudFolderTree.Node>()
        };
        var loaded = new HashSet<Guid> { root, filesOnly };
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expandedIds: new HashSet<Guid> { root },
            loaded,
            selectedId: null);

        Assert.False(rows[1].CanExpand);
    }

    [Fact]
    public void ProjectVisible_Fne1_KnownFolderKidsStillExpandable()
    {
        // AT-FNE1-3 / AT-FNU1-2: ≥1 child folder keeps affordance.
        var root = Guid.NewGuid();
        var parent = Guid.NewGuid();
        var kid = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(parent, "Parent") },
            [parent] = new[] { new CloudFolderTree.Node(kid, "Kid") }
        };
        var loaded = new HashSet<Guid> { root, parent };
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expandedIds: new HashSet<Guid> { root },
            loaded,
            selectedId: null);

        Assert.True(rows[1].CanExpand);
        Assert.False(rows[1].IsExpanded);
    }

    [Fact]
    public void ProjectVisible_Fnu1_KnownEmptyAndKnownKidsParity()
    {
        // AT-FNU1-5 offline: unknown → false; known empty → false; known kids → true.
        var root = Guid.NewGuid();
        var unknown = Guid.NewGuid();
        var empty = Guid.NewGuid();
        var parent = Guid.NewGuid();
        var kid = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[]
            {
                new CloudFolderTree.Node(unknown, "Unknown"),
                new CloudFolderTree.Node(empty, "Empty"),
                new CloudFolderTree.Node(parent, "Parent")
            },
            [empty] = Array.Empty<CloudFolderTree.Node>(),
            [parent] = new[] { new CloudFolderTree.Node(kid, "Kid") }
        };
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expandedIds: new HashSet<Guid> { root },
            loadedParentIds: new HashSet<Guid> { root },
            selectedId: null);

        Assert.False(rows.First(r => r.Id == unknown).CanExpand);
        Assert.False(rows.First(r => r.Id == empty).CanExpand);
        Assert.True(rows.First(r => r.Id == parent).CanExpand);
    }

    [Fact]
    public void CollapseBranch_RemovesDescendantsFromExpanded()
    {
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(a, "A") },
            [a] = new[] { new CloudFolderTree.Node(a1, "A1") },
            [a1] = Array.Empty<CloudFolderTree.Node>()
        };
        var expanded = new HashSet<Guid> { root, a, a1 };
        CloudFolderTree.CollapseBranch(a, map, expanded);
        Assert.Contains(root, expanded);
        Assert.DoesNotContain(a, expanded);
        Assert.DoesNotContain(a1, expanded);
    }

    [Fact]
    public void ExpandSetForRefresh_SameRoot_KeepsNestedExpands()
    {
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var prior = new HashSet<Guid> { root, a, a1 };
        var next = CloudFolderTree.ExpandSetForRefresh(root, root, prior);
        Assert.Contains(root, next);
        Assert.Contains(a, next);
        Assert.Contains(a1, next);
    }

    [Fact]
    public void ExpandSetForRefresh_NewRoot_StartsCollapsedAtRootOnly()
    {
        var oldRoot = Guid.NewGuid();
        var newRoot = Guid.NewGuid();
        var prior = new HashSet<Guid> { oldRoot, Guid.NewGuid() };
        var next = CloudFolderTree.ExpandSetForRefresh(oldRoot, newRoot, prior);
        Assert.Equal(new HashSet<Guid> { newRoot }, next);
    }

    [Fact]
    public void UnionExpandSets_RefreshBaselinePlusLiveToggle_KeepsNestedExpand()
    {
        // Stale Refresh snapshotted {root} before Toggle committed nested A during load.
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var baseline = new HashSet<Guid> { root };
        var live = new HashSet<Guid> { root, a };
        var merged = CloudFolderTree.UnionExpandSets(baseline, live, root);
        Assert.Contains(root, merged);
        Assert.Contains(a, merged);
    }

    [Fact]
    public void ProjectVisible_AfterRefreshWithUnionedLiveExpand_KeepsDescendants()
    {
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(a, "A") },
            [a] = new[] { new CloudFolderTree.Node(a1, "A1") },
            [a1] = Array.Empty<CloudFolderTree.Node>()
        };
        var baseline = CloudFolderTree.ExpandSetForRefresh(root, root, new HashSet<Guid> { root });
        var liveDuringRefresh = new HashSet<Guid> { root, a }; // Toggle committed while Refresh awaited
        var expanded = CloudFolderTree.UnionExpandSets(baseline, liveDuringRefresh, root);
        var loaded = new HashSet<Guid> { root, a, a1 };
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expanded,
            loaded,
            selectedId: a1);

        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, r => r.Id == a1);
        Assert.True(rows.First(r => r.Id == a).IsExpanded);
    }

    [Fact]
    public void ProjectVisible_AfterRefreshRebuild_PreservedExpandsKeepDescendantsVisible()
    {
        // Simulates ResetFolderTreeCache + reload children while expand set was preserved.
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(a, "A") },
            [a] = new[] { new CloudFolderTree.Node(a1, "A1") },
            [a1] = Array.Empty<CloudFolderTree.Node>()
        };
        var priorExpanded = new HashSet<Guid> { root, a };
        var afterRefresh = CloudFolderTree.ExpandSetForRefresh(root, root, priorExpanded);
        var loaded = new HashSet<Guid> { root, a, a1 };
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            afterRefresh,
            loaded,
            selectedId: a1);

        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, r => r.Id == a1);
        Assert.True(rows.First(r => r.Id == a).IsExpanded);
    }

    [Fact]
    public void KeepChildrenAcrossRefresh_SameRoot_True()
    {
        var root = Guid.NewGuid();
        Assert.True(CloudFolderTree.KeepChildrenAcrossRefresh(root, root));
        Assert.False(CloudFolderTree.KeepChildrenAcrossRefresh(null, root));
        Assert.False(CloudFolderTree.KeepChildrenAcrossRefresh(Guid.NewGuid(), root));
    }

    [Fact]
    public void ProjectVisible_SameRootRefresh_ClearedLoadedKeepsPriorChildrenVisible()
    {
        // 1.0.102 wipe: Reset cleared children before Ensure → mid-await Rebuild painted root-only.
        // Same-root refresh must keep prior kids while Loaded is cleared for re-fetch.
        var root = Guid.NewGuid();
        var a = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(a, "A") },
            [a] = new[] { new CloudFolderTree.Node(a1, "A1") }
        };
        Assert.True(CloudFolderTree.KeepChildrenAcrossRefresh(root, root));
        var expanded = CloudFolderTree.ExpandSetForRefresh(root, root, new HashSet<Guid> { root, a });
        var loadedCleared = new HashSet<Guid>(); // mid-refresh: Loaded cleared, children kept
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Root"),
            map,
            expanded,
            loadedCleared,
            selectedId: a);

        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, r => r.Id == a1);
        Assert.True(rows.First(r => r.Id == root).IsExpanded);
        Assert.True(rows.First(r => r.Id == a).IsExpanded);
    }

    [Fact]
    public void ProjectVisible_ChildrenClearedMidRefresh_ShowsRootOnlyWipe()
    {
        // Documents the failing path: expanded root + empty children map = My Cloud only.
        var root = Guid.NewGuid();
        var expanded = new HashSet<Guid> { root };
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "My Cloud"),
            new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>(),
            expanded,
            loadedParentIds: new HashSet<Guid>(),
            selectedId: root);

        Assert.Single(rows);
        // FNU1: empty map + unloaded = unknown → no lasting ▸ / not expanded until known.
        Assert.False(rows[0].IsExpanded);
        Assert.False(rows[0].CanExpand);
    }

    [Fact]
    public void ProjectVisible_FirstPaintSoftFailStub_ShowsNonExpandableUnknownRoot()
    {
        // RefreshFolderTreeAsync: Reset + TryEnsure soft-fail with empty prior → root stub chrome.
        // FNU1: unknown stub keeps a row but no lasting optimistic ▸.
        var root = Guid.NewGuid();
        var expanded = CloudFolderTree.ExpandSetForRefresh(previousRootId: null, root, previousExpanded: null);
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, "Cloud"),
            new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>(),
            expanded,
            loadedParentIds: new HashSet<Guid>(),
            selectedId: null);

        Assert.Single(rows);
        Assert.Equal(root, rows[0].Id);
        Assert.False(rows[0].CanExpand);
        Assert.False(rows[0].IsExpanded);
    }

    [Fact]
    public void ResolveListingSoftFailStubRootId_PrefersBreadcrumbCloudRoot()
    {
        var hub = CloudVirtualNodes.HubId;
        var root = Guid.NewGuid();
        var listed = Guid.NewGuid();
        var crumbs = new (Guid, string?)[]
        {
            (hub, null),
            (root, CloudEntityCodes.CloudRoot),
            (listed, CloudEntityCodes.CloudFolder)
        };
        var resolved = CloudFolderTree.ResolveListingSoftFailStubRootId(
            crumbs,
            photosLibraryId: null,
            listed,
            myCloudRootId: root,
            CloudVirtualNodes.IsVirtual);
        Assert.Equal(root, resolved);
    }

    [Fact]
    public void ResolveListingSoftFailStubRootId_FallsBackToMyCloudWhenCrumbsVirtualOnly()
    {
        var hub = CloudVirtualNodes.HubId;
        var myCloud = Guid.NewGuid();
        var listed = Guid.NewGuid();
        var crumbs = new (Guid, string?)[] { (hub, null) };
        var resolved = CloudFolderTree.ResolveListingSoftFailStubRootId(
            crumbs,
            photosLibraryId: null,
            listed,
            myCloudRootId: myCloud,
            CloudVirtualNodes.IsVirtual);
        Assert.Equal(myCloud, resolved);
    }

    [Fact]
    public void ProjectVisible_ListingCatchFirstPaintStub_ShowsExpandableRoot()
    {
        // Listing catch: GetEntities soft-fail before RefreshFolderTreeAsync → paint root stub.
        var hub = CloudVirtualNodes.HubId;
        var root = Guid.NewGuid();
        var listed = Guid.NewGuid();
        var crumbs = new (Guid, string?)[]
        {
            (hub, null),
            (root, CloudEntityCodes.CloudRoot),
            (listed, CloudEntityCodes.CloudFolder)
        };
        var stubRoot = CloudFolderTree.ResolveListingSoftFailStubRootId(
            crumbs,
            photosLibraryId: null,
            listed,
            myCloudRootId: root,
            CloudVirtualNodes.IsVirtual);
        Assert.NotNull(stubRoot);

        var expanded = CloudFolderTree.ExpandSetForRefresh(previousRootId: null, stubRoot!.Value, previousExpanded: null);
        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(stubRoot.Value, "Cloud"),
            new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>(),
            expanded,
            loadedParentIds: new HashSet<Guid>(),
            selectedId: listed);

        Assert.Single(rows);
        Assert.Equal(stubRoot, rows[0].Id);
        // FNU1: unknown stub paints chrome without lasting optimistic ▸.
        Assert.False(rows[0].CanExpand);
        Assert.False(rows[0].IsExpanded);
        // ShowFolderTree ≡ rows.Count > 0 — listing catch must leave non-empty chrome.
        Assert.True(rows.Count > 0);
    }

    [Fact]
    public void ApplyHumanNames_ReplacesSyntheticTreeLabel_AndChildNode()
    {
        var root = Guid.Parse("ba9266e9-ac45-46f3-9b6d-cdde2f4e2d35");
        var folder = Guid.Parse("321e6beb-1c55-48ca-9a02-5b4405212959");
        var synthetic = $"folder-{folder:N}";
        var names = new Dictionary<Guid, string>
        {
            [root] = "Cloud",
            [folder] = synthetic
        };
        var children = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(folder, synthetic) }
        };

        Assert.True(CloudFolderTree.ApplyHumanNames(
            names,
            children,
            new[] { (folder, "User_Test_1") }));
        Assert.Equal("User_Test_1", names[folder]);
        Assert.Equal("User_Test_1", children[root][0].Name);

        var visible = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(root, names[root]),
            children,
            expandedIds: new HashSet<Guid> { root },
            loadedParentIds: new HashSet<Guid> { root },
            selectedId: folder);
        Assert.Equal(2, visible.Count);
        Assert.Equal("User_Test_1", visible[1].Name);
    }

    [Fact]
    public void ResolveRowName_TreeListRejectSynthetic_Csf1()
    {
        // Folders tree + contents list share ResolveRowName — CSF1 never lasting folder-{guid}.
        var folder = Guid.Parse("321e6beb-1c55-48ca-9a02-5b4405212959");
        var entity = new GetEntitiesResult
        {
            Id = folder,
            Code = CloudEntityCodes.CloudFolder
        };

        var valuesLight = CloudInteractiveListing.ResolveRowName(entity, _ => null);
        Assert.Equal(CloudInteractiveListing.UnresolvedFolderUiPlaceholder(folder), valuesLight);
        Assert.False(CloudInteractiveListing.IsSyntheticFolderUiLabel(folder, valuesLight));

        var withMeta = CloudInteractiveListing.ResolveRowName(
            entity,
            id => id == folder ? "User_Test_1" : null);
        Assert.Equal("User_Test_1", withMeta);

        var hydrated = CloudInteractiveListing.ResolveRowName(
            new GetEntitiesResult
            {
                Id = folder,
                Code = CloudEntityCodes.CloudFolder,
                Values =
                [
                    new EntityValue
                    {
                        Value = "User_Test_1",
                        Parents = [CloudEntityCodes.NameTypeId]
                    }
                ]
            },
            _ => null);
        Assert.Equal("User_Test_1", hydrated);
        Assert.DoesNotContain("folder-", hydrated, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApplyHumanNames_IgnoresUnknownIds_AndNoOpWhenUnchanged()
    {
        var root = Guid.NewGuid();
        var known = Guid.NewGuid();
        var names = new Dictionary<Guid, string> { [root] = "Cloud", [known] = "Keep" };
        var children = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [root] = new[] { new CloudFolderTree.Node(known, "Keep") }
        };

        Assert.False(CloudFolderTree.ApplyHumanNames(
            names,
            children,
            new[] { (Guid.NewGuid(), "Ghost"), (known, "Keep") }));
        Assert.Equal("Keep", names[known]);
    }

    [Fact]
    public void OmitBrowseParentWrapper_OnlyWhenTreeRootIsMyCloud()
    {
        var myCloud = Guid.NewGuid();
        var other = Guid.NewGuid();
        Assert.True(CloudFolderTree.OmitBrowseParentWrapper(myCloud, myCloud));
        Assert.False(CloudFolderTree.OmitBrowseParentWrapper(other, myCloud));
        Assert.False(CloudFolderTree.OmitBrowseParentWrapper(myCloud, Guid.Empty));
        Assert.False(CloudFolderTree.OmitBrowseParentWrapper(Guid.Empty, myCloud));
        // CFL1 / Android parity: CloudRoot code, known roots, EN/RU label before canonical id.
        Assert.True(CloudFolderTree.OmitBrowseParentWrapper(
            other, Guid.Empty, treeRootIsCloudRoot: true));
        Assert.True(CloudFolderTree.OmitBrowseParentWrapper(
            other, Guid.Empty, knownCloudRootIds: new[] { other }));
        Assert.True(CloudFolderTree.OmitBrowseParentWrapper(
            other, Guid.Empty, treeRootName: "My Cloud"));
        Assert.True(CloudFolderTree.OmitBrowseParentWrapper(
            other, Guid.Empty, treeRootName: "Моё облако"));
        Assert.False(CloudFolderTree.OmitBrowseParentWrapper(
            other, Guid.Empty, treeRootName: "Notes"));
    }

    [Fact]
    public void OmitBrowseParentWrapper_LabelAlone_NoLoneWrapperProjection()
    {
        // CFL1-L: early Soft Ready paints browse parent as "My Cloud" before ApplyCanonical —
        // stacked projection must not emit the wrapper row.
        var earlyRoot = Guid.NewGuid();
        Assert.True(CloudFolderTree.OmitBrowseParentWrapper(
            earlyRoot, Guid.Empty, treeRootName: "My Cloud"));
        Assert.Empty(CloudFolderTree.ProjectVisibleStackedChildren(
            earlyRoot,
            new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>(),
            expandedIds: new HashSet<Guid> { earlyRoot },
            loadedParentIds: new HashSet<Guid>(),
            selectedId: earlyRoot));
    }

    [Fact]
    public void ProjectVisibleStackedChildren_OmitsWrapper_ShowsDepth0Roots()
    {
        // AT-CE21 / AT-CE22: no My Cloud row; ≥2 children as sequential depth-0 trees.
        var myCloud = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [myCloud] = new[] { new CloudFolderTree.Node(a, "Notes"), new CloudFolderTree.Node(b, "Photos") },
            [a] = new[] { new CloudFolderTree.Node(a1, "Nested") },
            [b] = Array.Empty<CloudFolderTree.Node>()
        };
        var expanded = new HashSet<Guid> { myCloud }; // browse parent expanded for load; not painted
        var loaded = new HashSet<Guid> { myCloud, b };

        var rows = CloudFolderTree.ProjectVisibleStackedChildren(
            myCloud,
            map,
            expanded,
            loaded,
            selectedId: null);

        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain(rows, r => r.Id == myCloud);
        Assert.Equal(a, rows[0].Id);
        Assert.Equal(0, rows[0].Depth);
        Assert.Equal(b, rows[1].Id);
        Assert.Equal(0, rows[1].Depth);
        Assert.True(rows[0].CanExpand); // unloaded nested → expandable
        Assert.False(rows[1].CanExpand); // loaded empty → leaf
    }

    [Fact]
    public void ProjectVisibleStackedChildren_EmptyOrUnloaded_NoWrapperStub()
    {
        // AT-CE21 soft: Soft Ready / soft-fail must not paint lone My Cloud chrome.
        var myCloud = Guid.NewGuid();
        Assert.Empty(CloudFolderTree.ProjectVisibleStackedChildren(
            myCloud,
            new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>(),
            expandedIds: new HashSet<Guid> { myCloud },
            loadedParentIds: new HashSet<Guid>(),
            selectedId: myCloud));

        var emptyKids = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [myCloud] = Array.Empty<CloudFolderTree.Node>()
        };
        Assert.Empty(CloudFolderTree.ProjectVisibleStackedChildren(
            myCloud,
            emptyKids,
            expandedIds: new HashSet<Guid> { myCloud },
            loadedParentIds: new HashSet<Guid> { myCloud },
            selectedId: myCloud));
    }

    [Fact]
    public void ProjectVisibleStackedChildren_ExpandStackedRoot_RevealsGrandchildren()
    {
        // Soft AT-CE9/CE10 per stacked root.
        var myCloud = Guid.NewGuid();
        var a = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [myCloud] = new[] { new CloudFolderTree.Node(a, "A") },
            [a] = new[] { new CloudFolderTree.Node(a1, "A1") },
            [a1] = Array.Empty<CloudFolderTree.Node>()
        };
        var expanded = new HashSet<Guid> { a };
        var loaded = new HashSet<Guid> { myCloud, a, a1 };

        var rows = CloudFolderTree.ProjectVisibleStackedChildren(
            myCloud,
            map,
            expanded,
            loaded,
            selectedId: a1);

        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain(rows, r => r.Id == myCloud);
        Assert.Equal(a, rows[0].Id);
        Assert.Equal(0, rows[0].Depth);
        Assert.True(rows[0].IsExpanded);
        Assert.Equal(a1, rows[1].Id);
        Assert.Equal(1, rows[1].Depth);
        Assert.True(rows[1].Selected);
    }

    [Fact]
    public void TwinCloudRootIdsForStackedMerge_SkipsBrowseParent()
    {
        var myCloud = Guid.NewGuid();
        var driveTwin = Guid.NewGuid();
        var ghost = Guid.NewGuid();
        var known = new HashSet<Guid> { myCloud, driveTwin, ghost };
        var twins = CloudFolderTree.TwinCloudRootIdsForStackedMerge(myCloud, known);
        Assert.Equal(2, twins.Count);
        Assert.DoesNotContain(myCloud, twins);
        Assert.Contains(driveTwin, twins);
        Assert.Contains(ghost, twins);
        Assert.Empty(CloudFolderTree.TwinCloudRootIdsForStackedMerge(myCloud, null));
        Assert.Empty(CloudFolderTree.TwinCloudRootIdsForStackedMerge(Guid.Empty, known));
    }

    [Fact]
    public void MergeStackedFolderRoots_DriveTwinOrphan_BecomesDepth0StackedRoot()
    {
        // Live class: User_Test_1 ER+MP under Drive twin; My Cloud only had MyNotesFolder.
        var myCloud = Guid.NewGuid();
        var driveTwin = Guid.NewGuid();
        var notes = Guid.NewGuid();
        var userTest1 = Guid.NewGuid();
        var known = new HashSet<Guid> { myCloud, driveTwin };

        var canonical = new[] { new CloudFolderTree.Node(notes, "MyNotesFolder") };
        var twinKids = new[]
        {
            new CloudFolderTree.Node(userTest1, "User_Test_1"),
            new CloudFolderTree.Node(driveTwin, "Drive") // known CloudRoot must not stack
        };

        var merged = CloudFolderTree.MergeStackedFolderRoots(
            canonical, twinKids, myCloud, known);

        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, n => n.Id == notes);
        Assert.Contains(merged, n => n.Id == userTest1);
        Assert.DoesNotContain(merged, n => n.Id == driveTwin);
        Assert.DoesNotContain(merged, n => n.Id == myCloud);

        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [myCloud] = merged,
            [notes] = Array.Empty<CloudFolderTree.Node>(),
            [userTest1] = Array.Empty<CloudFolderTree.Node>()
        };
        var rows = CloudFolderTree.ProjectVisibleStackedChildren(
            myCloud,
            map,
            expandedIds: new HashSet<Guid> { myCloud },
            loadedParentIds: new HashSet<Guid> { myCloud, notes, userTest1 },
            selectedId: null);

        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain(rows, r => r.Id == myCloud);
        Assert.All(rows, r => Assert.Equal(0, r.Depth));
        Assert.Contains(rows, r => r.Id == userTest1 && r.Name == "User_Test_1");
        Assert.Contains(rows, r => r.Id == notes);
    }

    [Fact]
    public void MergeStackedFolderRoots_SoftReadyPrior_DoesNotDropTwinOrphan()
    {
        var myCloud = Guid.NewGuid();
        var notes = Guid.NewGuid();
        var orphan = Guid.NewGuid();
        var known = new HashSet<Guid> { myCloud, Guid.NewGuid() };

        // Soft Ready already painted mapped orphan; Api My Cloud kids only return Notes.
        var fromApi = new[] { new CloudFolderTree.Node(notes, "MyNotesFolder") };
        var softPrior = new[]
        {
            new CloudFolderTree.Node(notes, "MyNotesFolder"),
            new CloudFolderTree.Node(orphan, "User_Test_1")
        };

        var kept = CloudFolderTree.MergeStackedFolderRoots(fromApi, softPrior, myCloud, known);
        Assert.Equal(2, kept.Count);
        Assert.Contains(kept, n => n.Id == orphan);
        Assert.Contains(kept, n => n.Id == notes);
    }

    [Fact]
    public void ProjectVisibleStackedChildren_SkipsSelfChildEcho()
    {
        var myCloud = Guid.NewGuid();
        var a = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [myCloud] = new[]
            {
                new CloudFolderTree.Node(myCloud, "My Cloud"),
                new CloudFolderTree.Node(a, "Notes")
            },
            [a] = Array.Empty<CloudFolderTree.Node>()
        };
        var rows = CloudFolderTree.ProjectVisibleStackedChildren(
            myCloud,
            map,
            expandedIds: new HashSet<Guid> { myCloud },
            loadedParentIds: new HashSet<Guid> { myCloud, a },
            selectedId: null);
        Assert.Single(rows);
        Assert.Equal(a, rows[0].Id);
        Assert.DoesNotContain(rows, r => r.Id == myCloud);
    }

    [Fact]
    public void BuildFolderNodesFromListingRows_FoldersOnly_Ordered()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var file = Guid.NewGuid();
        var nodes = CloudFolderTree.BuildFolderNodesFromListingRows(new[]
        {
            (b, "Beta", true),
            (file, "readme.txt", false),
            (a, "Alpha", true),
            (CloudFolderTree.StartupLoadingPlaceholderId, "Loading…", true)
        });
        Assert.Equal(2, nodes.Count);
        Assert.Equal(a, nodes[0].Id);
        Assert.Equal(b, nodes[1].Id);
    }

    [Fact]
    public void IsOnlyStartupLoadingChrome_TrueWhenPlaceholderOnly()
    {
        Assert.True(CloudFolderTree.IsOnlyStartupLoadingChrome(
            new[] { CloudFolderTree.StartupLoadingPlaceholderId }));
        Assert.False(CloudFolderTree.IsOnlyStartupLoadingChrome(
            new[] { CloudFolderTree.StartupLoadingPlaceholderId, Guid.NewGuid() }));
        Assert.False(CloudFolderTree.IsOnlyStartupLoadingChrome(Array.Empty<Guid>()));
    }

    [Fact]
    public void ShouldSeedFolderTreeAsap_Ctf1_SkipsWhenRealRowsPresent()
    {
        // Empty / Loading-only → CTS1 may Soft Ready seed; real stacked roots → CTF1 no re-seed.
        Assert.True(CloudFolderTree.ShouldSeedFolderTreeAsap(null));
        Assert.True(CloudFolderTree.ShouldSeedFolderTreeAsap(Array.Empty<Guid>()));
        Assert.True(CloudFolderTree.ShouldSeedFolderTreeAsap(
            new[] { CloudFolderTree.StartupLoadingPlaceholderId }));
        var notes = Guid.NewGuid();
        Assert.False(CloudFolderTree.ShouldSeedFolderTreeAsap(new[] { notes }));
        Assert.False(CloudFolderTree.ShouldSeedFolderTreeAsap(
            new[] { CloudFolderTree.StartupLoadingPlaceholderId, notes }));
    }

    [Fact]
    public void MergeStackedFolderRoots_Ctf1_MappingSoftReadyAlone_DoesNotImplyApiKeep()
    {
        // Soft Ready-from-mappings can paint MyNotesFolder under My Cloud; Api kids without that
        // id must not be forced to keep it — CTF1 fix is skip re-seed, not sticky Soft Ready.
        var myCloud = Guid.NewGuid();
        var notes = Guid.NewGuid();
        var other = Guid.NewGuid();
        var known = new HashSet<Guid> { myCloud };
        var softOnly = new[] { new CloudFolderTree.Node(notes, "MyNotesFolder") };
        var fromApi = new[] { new CloudFolderTree.Node(other, "User_Test_1") };
        var afterApi = CloudFolderTree.MergeStackedFolderRoots(fromApi, twinOrphanKids: null, myCloud, known);
        Assert.DoesNotContain(afterApi, n => n.Id == notes);
        Assert.Contains(afterApi, n => n.Id == other);
        // Prior Soft Ready merge path still keeps twin when passed as prior (existing E9g).
        var kept = CloudFolderTree.MergeStackedFolderRoots(fromApi, softOnly, myCloud, known);
        Assert.Contains(kept, n => n.Id == notes);
    }

    [Fact]
    public void ProjectVisibleStackedChildren_Cts1LoadingPlaceholder_PaintsRow()
    {
        // E9g empty kids → 0 rows; CTS1 injects Loading placeholder as stacked child.
        var myCloud = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [myCloud] = new[]
            {
                new CloudFolderTree.Node(
                    CloudFolderTree.StartupLoadingPlaceholderId,
                    "Loading…")
            }
        };
        var loading = new HashSet<Guid>
        {
            myCloud,
            CloudFolderTree.StartupLoadingPlaceholderId
        };
        var rows = CloudFolderTree.ProjectVisibleStackedChildren(
            myCloud,
            map,
            expandedIds: new HashSet<Guid> { myCloud },
            loadedParentIds: new HashSet<Guid>(),
            selectedId: null,
            loadingIds: loading);
        Assert.Single(rows);
        Assert.Equal(CloudFolderTree.StartupLoadingPlaceholderId, rows[0].Id);
        Assert.True(rows[0].IsLoading);
        Assert.True(CloudFolderTree.IsOnlyStartupLoadingChrome(rows.Select(r => r.Id)));
    }

    [Fact]
    public void PreferIncomingFolderKidsOrKeepPrior_Ctd1_EmptyApiKeepsRealPrior()
    {
        var notes = Guid.NewGuid();
        var prior = new[] { new CloudFolderTree.Node(notes, "Notes") };
        var kept = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(
            prior,
            incomingKids: Array.Empty<CloudFolderTree.Node>());
        Assert.Same(prior, kept);
        Assert.Single(kept);
        Assert.Equal(notes, kept[0].Id);

        // E9g: keeping prior avoids zero-row ProjectVisibleStackedChildren → E9d collapse.
        var myCloud = Guid.NewGuid();
        var map = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [myCloud] = kept
        };
        var rows = CloudFolderTree.ProjectVisibleStackedChildren(
            myCloud,
            map,
            expandedIds: new HashSet<Guid> { myCloud },
            loadedParentIds: new HashSet<Guid> { myCloud },
            selectedId: null);
        Assert.Single(rows);
        Assert.Equal(notes, rows[0].Id);
    }

    [Fact]
    public void PreferIncomingFolderKidsOrKeepPrior_Ctd1_NonEmptyIncomingWins_Ctf1()
    {
        var softOnly = Guid.NewGuid();
        var fromApi = Guid.NewGuid();
        var prior = new[] { new CloudFolderTree.Node(softOnly, "MyNotesFolder") };
        var incoming = new[] { new CloudFolderTree.Node(fromApi, "User_Test_1") };
        var next = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(prior, incoming);
        Assert.Same(incoming, next);
        Assert.DoesNotContain(next, n => n.Id == softOnly);
    }

    [Fact]
    public void PreferIncomingFolderKidsOrKeepPrior_Ctd1_LoadingOnlyYieldsToEmpty()
    {
        var prior = new[]
        {
            new CloudFolderTree.Node(
                CloudFolderTree.StartupLoadingPlaceholderId,
                "Loading…")
        };
        var next = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(
            prior,
            Array.Empty<CloudFolderTree.Node>());
        Assert.Empty(next);
    }

    /// <summary>FTV1 AT-FTV1-1: empty projection must not wipe lasting painted chrome mid Sync.</summary>
    [Fact]
    public void ShouldRetainPaintedFolderTreeRows_Ftv1_LastingRowsSurviveEmptyProjection()
    {
        var notes = Guid.NewGuid();
        Assert.True(CloudFolderTree.ShouldRetainPaintedFolderTreeRows(
            new[] { notes },
            newVisibleCount: 0,
            refreshOrBusyInFlight: false));
        Assert.True(CloudFolderTree.ShouldRetainPaintedFolderTreeRows(
            new[] { notes },
            newVisibleCount: 0,
            refreshOrBusyInFlight: true));
        Assert.False(CloudFolderTree.ShouldRetainPaintedFolderTreeRows(
            new[] { notes },
            newVisibleCount: 1,
            refreshOrBusyInFlight: true));
        Assert.False(CloudFolderTree.ShouldRetainPaintedFolderTreeRows(
            Array.Empty<Guid>(),
            newVisibleCount: 0,
            refreshOrBusyInFlight: true));
    }

    /// <summary>FTV1: Loading-only chrome retains while Sync/refresh in flight; settles to E9d when idle.</summary>
    [Fact]
    public void ShouldRetainPaintedFolderTreeRows_Ftv1_LoadingOnlyOnlyWhileBusy()
    {
        var loading = new[] { CloudFolderTree.StartupLoadingPlaceholderId };
        Assert.True(CloudFolderTree.ShouldRetainPaintedFolderTreeRows(
            loading, newVisibleCount: 0, refreshOrBusyInFlight: true));
        Assert.False(CloudFolderTree.ShouldRetainPaintedFolderTreeRows(
            loading, newVisibleCount: 0, refreshOrBusyInFlight: false));
    }

    [Fact]
    public void ShouldBlankExpandForFolderCap_Mlc1_UnderMapNeverBlanks()
    {
        Assert.True(CloudFolderTree.ShouldBlankExpandForFolderCap(
            folderCount: CloudFolderTree.DefaultMaxFolders,
            maxFolders: CloudFolderTree.DefaultMaxFolders,
            parentUnderMap: false));
        Assert.False(CloudFolderTree.ShouldBlankExpandForFolderCap(
            folderCount: CloudFolderTree.DefaultMaxFolders,
            maxFolders: CloudFolderTree.DefaultMaxFolders,
            parentUnderMap: true));
        Assert.False(CloudFolderTree.ShouldBlankExpandForFolderCap(
            folderCount: 0,
            maxFolders: CloudFolderTree.DefaultMaxFolders,
            parentUnderMap: false));
    }

    [Fact]
    public void ShouldStampSoftReadyListingExpandForNestedLastOpen_Fic1_SoftOnlyUt1LivePath()
    {
        // Soft Ready Soft Only FSC1 pin My Cloud while LastOpen is UT1 SyncMapping leaf.
        var myCloud = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var ut1 = Guid.Parse("61d332d2-8bbb-4ee0-a2da-e5ddb667e153");
        Assert.True(CloudFolderTree.ShouldStampSoftReadyListingExpandForNestedLastOpen(ut1, myCloud));
        Assert.False(CloudFolderTree.ShouldStampSoftReadyListingExpandForNestedLastOpen(myCloud, myCloud));
        Assert.False(CloudFolderTree.ShouldStampSoftReadyListingExpandForNestedLastOpen(
            Guid.Empty, myCloud));
    }

    [Fact]
    public void DedupeFolderKidsPreferNonProvisionalByLeaf_Fic1_SoftOnlyDropsProvisionalTwin()
    {
        // Live Soft Only: MergeUnderMapListingFolders kept provisional + Soft Ready Guid twins —
        // Expand sat on provisional neighbor (dY≈55) while PreferIncoming Mapped Guid had none.
        var provisional = CloudInteractiveListing.ProvisionalLocalId(
            "User_Test_1/at_fic1_parent_with_kid_test");
        var canonical = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var twins = new[]
        {
            new CloudFolderTree.Node(provisional, "at_fic1_parent_with_kid_test"),
            new CloudFolderTree.Node(canonical, "at_fic1_parent_with_kid_test"),
            new CloudFolderTree.Node(
                CloudInteractiveListing.ProvisionalLocalId("User_Test_1/other"),
                "other")
        };

        var deduped = CloudFolderTree.DedupeFolderKidsPreferNonProvisionalByLeaf(
            twins,
            CloudInteractiveListing.IsProvisionalLocalId);

        Assert.Equal(2, deduped.Count);
        Assert.Contains(deduped, n => n.Id == canonical && n.Name == "at_fic1_parent_with_kid_test");
        Assert.DoesNotContain(deduped, n => n.Id == provisional);
        var noTwin = new[]
        {
            new CloudFolderTree.Node(canonical, "at_fic1_parent_with_kid_test"),
            new CloudFolderTree.Node(
                CloudInteractiveListing.ProvisionalLocalId("User_Test_1/other"),
                "other")
        };
        Assert.Same(noTwin, CloudFolderTree.DedupeFolderKidsPreferNonProvisionalByLeaf(
            noTwin,
            CloudInteractiveListing.IsProvisionalLocalId));
    }

    [Fact]
    public void ProjectVisible_Fic1_SoftOnlyLiveUt1MappedGuidGetsExpandAfterKidsStamp()
    {
        // Soft Only Soft Ready live-path fixture: PreferIncoming Mapped Guid row must CanExpand
        // when nested disk expand kids are stamped onto that Guid (not only offline rehome unit).
        var ut1 = Guid.Parse("61d332d2-8bbb-4ee0-a2da-e5ddb667e153");
        var parent = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var kid = CloudInteractiveListing.ProvisionalLocalId(
            "User_Test_1/at_fic1_parent_with_kid_test/at_fic1_kid_leaf_test");
        var children = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [ut1] = new[]
            {
                new CloudFolderTree.Node(parent, "at_fic1_parent_with_kid_test")
            },
            [parent] = new[]
            {
                new CloudFolderTree.Node(kid, "at_fic1_kid_leaf_test")
            }
        };
        var expanded = new HashSet<Guid> { ut1 };
        var loaded = new HashSet<Guid>();

        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(ut1, "User_Test_1"),
            children,
            expanded,
            loaded,
            selectedId: parent);

        var parentRow = Assert.Single(rows, r => r.Id == parent);
        Assert.True(parentRow.CanExpand);
        Assert.Equal("at_fic1_parent_with_kid_test", parentRow.Name);
    }

    [Fact]
    public void ProjectVisible_Fic1_SoftOnlyContentsAligned_EnsurePreferIncomingRestampsMappedGuid()
    {
        // Soft Only Soft Ready live UT1 contents-aligned (1.2.60 FAIL dY=56): Soft Ready stamped
        // expand kids on provisional twin; Ensure PreferIncoming keeps Mapped Guid (contents
        // Folder· Y) without kids. After Dedupe+Rehome onto Guid, ProjectVisible CanExpand on the
        // contents-aligned Mapped row (offline stand-in for Expand Y within contents±16).
        var ut1 = Guid.Parse("61d332d2-8bbb-4ee0-a2da-e5ddb667e153");
        var provisional = CloudInteractiveListing.ProvisionalLocalId(
            "User_Test_1/at_fic1_parent_with_kid_test");
        var mapped = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var kid = CloudInteractiveListing.ProvisionalLocalId(
            "User_Test_1/at_fic1_parent_with_kid_test/at_fic1_kid_leaf_test");
        var priorTwins = new[]
        {
            new CloudFolderTree.Node(provisional, "at_fic1_parent_with_kid_test"),
            new CloudFolderTree.Node(mapped, "at_fic1_parent_with_kid_test")
        };
        var afterEnsure = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(
            priorTwins,
            new[] { new CloudFolderTree.Node(mapped, "at_fic1_parent_with_kid_test") });
        afterEnsure = CloudFolderTree.MergePriorProvisionalLocalOnlyKids(
            priorTwins,
            afterEnsure,
            CloudInteractiveListing.IsProvisionalLocalId);
        Assert.True(CloudFolderTree.ShouldRestampSoftReadyExpandAfterUnderMapEnsure(true));
        afterEnsure = CloudFolderTree.DedupeFolderKidsPreferNonProvisionalByLeaf(
            afterEnsure,
            CloudInteractiveListing.IsProvisionalLocalId);
        var kidsByParent = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [provisional] = new[] { new CloudFolderTree.Node(kid, "at_fic1_kid_leaf_test") }
        };
        var rehomes = CloudFolderTree.FindSoftReadyExpandKidsRehomes(
            priorTwins,
            afterEnsure,
            CloudInteractiveListing.IsProvisionalLocalId,
            id => kidsByParent.TryGetValue(id, out var k) ? k : null);
        Assert.Single(rehomes);
        kidsByParent[mapped] = kidsByParent[provisional];
        kidsByParent[ut1] = afterEnsure;

        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(ut1, "User_Test_1"),
            kidsByParent,
            expandedIds: new HashSet<Guid> { ut1 },
            loadedParentIds: new HashSet<Guid>(),
            selectedId: mapped);

        var mappedRow = Assert.Single(rows, r => r.Id == mapped);
        Assert.True(mappedRow.CanExpand);
        Assert.DoesNotContain(rows, r => r.Id == provisional);
        Assert.Equal("at_fic1_parent_with_kid_test", mappedRow.Name);
    }

    [Fact]
    public void PreferHumanFolderTreeName_Fic1_SoftOnlyKeepsSoftReadyLeafOverCsf1Placeholder()
    {
        // Soft Only Soft Ready live Folder· Expand bind (1.2.61 FAIL dY=19): Ensure values-light
        // ResolveRowName stamps CSF1 8-hex placeholder onto Soft Ready Guid — union then invents
        // LocalOnly provisional twin (Expand on neighbor) while contents Mapped Guid stays leaf.
        var mapped = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var placeholder = CloudInteractiveListing.UnresolvedFolderUiPlaceholder(mapped);
        var kept = CloudFolderTree.PreferHumanFolderTreeName(
            "at_fic1_parent_with_kid_test",
            placeholder,
            mapped,
            CloudInteractiveListing.IsSyntheticFolderUiLabel,
            CloudInteractiveListing.IsUnresolvedFolderPlaceholder);
        Assert.Equal("at_fic1_parent_with_kid_test", kept);

        var incomingHuman = CloudFolderTree.PreferHumanFolderTreeName(
            placeholder,
            "at_fic1_parent_with_kid_test",
            mapped,
            CloudInteractiveListing.IsSyntheticFolderUiLabel,
            CloudInteractiveListing.IsUnresolvedFolderPlaceholder);
        Assert.Equal("at_fic1_parent_with_kid_test", incomingHuman);
    }

    [Fact]
    public void ResolveSoftReadyMappedChildLocalDirectory_Fic1_IgnoresStaleMapRootCache()
    {
        var parent = @"D:\Cloud\User_Test_1";
        var leaf = "at_fic1_parent_with_kid_test";
        var expected = Path.Combine(parent, leaf);
        Assert.Equal(
            expected,
            CloudFolderTree.ResolveSoftReadyMappedChildLocalDirectory(parent, leaf, parent));
        Assert.Equal(
            expected,
            CloudFolderTree.ResolveSoftReadyMappedChildLocalDirectory(parent, leaf, null));
        Assert.Equal(
            expected,
            CloudFolderTree.ResolveSoftReadyMappedChildLocalDirectory(parent, leaf, expected));
    }

    [Fact]
    public void ProjectVisible_Fic1_SoftOnlyFolderRowExpandBind_Dy16_PlaceholderTwinRehomes()
    {
        // Soft Only Soft Ready live UT1 Folder· Expand bind (1.2.61 FAIL dY=19): Ensure stamped
        // CSF1 placeholder on Mapped Guid so union kept provisional human-named twin with ▸ while
        // contents-aligned Guid Folder· stayed leaf. PreferHuman + Dedup + Rehome → Guid CanExpand
        // only (offline stand-in for Expand |ΔY|≤16 vs contents Folder·).
        var ut1 = Guid.Parse("61d332d2-8bbb-4ee0-a2da-e5ddb667e153");
        var provisional = CloudInteractiveListing.ProvisionalLocalId(
            "User_Test_1/at_fic1_parent_with_kid_test");
        var mapped = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var kid = CloudInteractiveListing.ProvisionalLocalId(
            "User_Test_1/at_fic1_parent_with_kid_test/at_fic1_kid_leaf_test");
        var placeholder = CloudInteractiveListing.UnresolvedFolderUiPlaceholder(mapped);
        var prior = new[]
        {
            new CloudFolderTree.Node(provisional, "at_fic1_parent_with_kid_test"),
            new CloudFolderTree.Node(mapped, "at_fic1_parent_with_kid_test")
        };
        var afterEnsure = new[]
        {
            new CloudFolderTree.Node(mapped, placeholder),
            new CloudFolderTree.Node(provisional, "at_fic1_parent_with_kid_test")
        };
        afterEnsure = afterEnsure
            .Select(n =>
            {
                var priorName = prior.FirstOrDefault(p => p.Id == n.Id)?.Name;
                var bound = CloudFolderTree.PreferHumanFolderTreeName(
                    priorName,
                    n.Name,
                    n.Id,
                    CloudInteractiveListing.IsSyntheticFolderUiLabel,
                    CloudInteractiveListing.IsUnresolvedFolderPlaceholder);
                return new CloudFolderTree.Node(n.Id, bound);
            })
            .ToArray();
        afterEnsure = CloudFolderTree.DedupeFolderKidsPreferNonProvisionalByLeaf(
            afterEnsure,
            CloudInteractiveListing.IsProvisionalLocalId)
            .ToArray();
        var kidsByParent = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [provisional] = new[] { new CloudFolderTree.Node(kid, "at_fic1_kid_leaf_test") }
        };
        var rehomes = CloudFolderTree.FindSoftReadyExpandKidsRehomes(
            prior,
            afterEnsure,
            CloudInteractiveListing.IsProvisionalLocalId,
            id => kidsByParent.TryGetValue(id, out var k) ? k : null);
        Assert.Single(rehomes);
        kidsByParent[mapped] = kidsByParent[provisional];
        kidsByParent[ut1] = afterEnsure;

        var rows = CloudFolderTree.ProjectVisible(
            new CloudFolderTree.Node(ut1, "User_Test_1"),
            kidsByParent,
            expandedIds: new HashSet<Guid> { ut1 },
            loadedParentIds: new HashSet<Guid>(),
            selectedId: mapped);

        var mappedRow = Assert.Single(rows, r => r.Id == mapped);
        Assert.True(mappedRow.CanExpand);
        Assert.Equal("at_fic1_parent_with_kid_test", mappedRow.Name);
        Assert.DoesNotContain(rows, r => r.Id == provisional);
    }

    [Fact]
    public void FindSoftReadyExpandKidsRehomes_Fic1_SoftOnlyMappedParentGetsProvisionalKids()
    {
        // Soft Ready Soft Only: PreferIncoming keeps cloud Guid for at_fic1_parent_with_kid_test
        // and drops provisional twin — expand kids must rehome onto Mapped canonical id.
        var provisional = CloudInteractiveListing.ProvisionalLocalId(
            "User_Test_1/at_fic1_parent_with_kid_test");
        var canonical = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var kid = CloudInteractiveListing.ProvisionalLocalId(
            "User_Test_1/at_fic1_parent_with_kid_test/at_fic1_kid_leaf_test");
        var prior = new[] { new CloudFolderTree.Node(provisional, "at_fic1_parent_with_kid_test") };
        var incoming = new[] { new CloudFolderTree.Node(canonical, "at_fic1_parent_with_kid_test") };
        var kidsByParent = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>
        {
            [provisional] = new[] { new CloudFolderTree.Node(kid, "at_fic1_kid_leaf_test") }
        };

        var rehomes = CloudFolderTree.FindSoftReadyExpandKidsRehomes(
            prior,
            incoming,
            CloudInteractiveListing.IsProvisionalLocalId,
            id => kidsByParent.TryGetValue(id, out var k) ? k : null);

        Assert.Single(rehomes);
        Assert.Equal(provisional, rehomes[0].DonorProvisionalId);
        Assert.Equal(canonical, rehomes[0].CanonicalId);

        // Canonical already has kids → no rehome.
        kidsByParent[canonical] = new[] { new CloudFolderTree.Node(kid, "at_fic1_kid_leaf_test") };
        Assert.Empty(CloudFolderTree.FindSoftReadyExpandKidsRehomes(
            prior,
            incoming,
            CloudInteractiveListing.IsProvisionalLocalId,
            id => kidsByParent.TryGetValue(id, out var k) ? k : null));
    }

    [Fact]
    public void FindSoftReadyMappedLeavesForLocalExpandStamp_Fic1_SoftOnlyPreferIncomingCloudGuid()
    {
        // Soft Ready Soft Only PreferIncoming/FTD1: Soft Ready cloud Guid already owns the leaf;
        // SoftReadyLocalExpandKids invents provisional same-leaf — stamp nested expand onto Guid.
        var canonical = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var siblings = new[]
        {
            new CloudFolderTree.Node(canonical, "at_fic1_parent_with_kid_test"),
            new CloudFolderTree.Node(
                CloudInteractiveListing.ProvisionalLocalId("User_Test_1/other"),
                "other")
        };
        var expandKids = new[]
        {
            (
                CloudInteractiveListing.ProvisionalLocalId(
                    "User_Test_1/at_fic1_parent_with_kid_test"),
                "at_fic1_parent_with_kid_test",
                "User_Test_1/at_fic1_parent_with_kid_test"),
            (
                CloudInteractiveListing.ProvisionalLocalId("User_Test_1/local-only"),
                "local-only",
                "User_Test_1/local-only")
        };

        var needs = CloudFolderTree.FindSoftReadyMappedLeavesForLocalExpandStamp(
            siblings,
            expandKids,
            CloudInteractiveListing.IsProvisionalLocalId,
            _ => null);

        Assert.Single(needs);
        Assert.Equal(canonical, needs[0].CanonicalId);
        Assert.Equal("at_fic1_parent_with_kid_test", needs[0].LeafName);

        // Already has expand kids → skip.
        var kid = CloudInteractiveListing.ProvisionalLocalId(
            "User_Test_1/at_fic1_parent_with_kid_test/at_fic1_kid_leaf_test");
        Assert.Empty(CloudFolderTree.FindSoftReadyMappedLeavesForLocalExpandStamp(
            siblings,
            expandKids,
            CloudInteractiveListing.IsProvisionalLocalId,
            id => id == canonical
                ? new[] { new CloudFolderTree.Node(kid, "at_fic1_kid_leaf_test") }
                : null));
    }

    [Fact]
    public void MergeSoftReadyExpandKidsByLeaf_Fic1_KeepsCloudGuidAddsMissingLocalLeaf()
    {
        var cloud = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var localOnly = CloudInteractiveListing.ProvisionalLocalId("map/local-only-kid");
        var existing = new[] { new CloudFolderTree.Node(cloud, "at_fic1_parent_with_kid_test") };
        var expand = new[]
        {
            new CloudFolderTree.Node(
                CloudInteractiveListing.ProvisionalLocalId("map/at_fic1_parent_with_kid_test"),
                "at_fic1_parent_with_kid_test"),
            new CloudFolderTree.Node(localOnly, "local-only-kid")
        };

        var merged = CloudFolderTree.MergeSoftReadyExpandKidsByLeaf(existing, expand);
        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, n => n.Id == cloud && n.Name == "at_fic1_parent_with_kid_test");
        Assert.Contains(merged, n => n.Id == localOnly && n.Name == "local-only-kid");
        Assert.Same(existing, CloudFolderTree.MergeSoftReadyExpandKidsByLeaf(existing, Array.Empty<CloudFolderTree.Node>()));
    }

    [Fact]
    public void MergePriorProvisionalLocalOnlyKids_Mlc1_ReattachesMissingProvisional()
    {
        var provisional = CloudInteractiveListing.ProvisionalLocalId("roles/frontend-developer");
        var fromApi = Guid.NewGuid();
        var prior = new[]
        {
            new CloudFolderTree.Node(provisional, "frontend-developer"),
            new CloudFolderTree.Node(fromApi, "User_Test_1")
        };
        var incoming = new[] { new CloudFolderTree.Node(fromApi, "User_Test_1") };
        var merged = CloudFolderTree.MergePriorProvisionalLocalOnlyKids(
            prior,
            incoming,
            CloudInteractiveListing.IsProvisionalLocalId);
        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, n => n.Id == provisional && n.Name == "frontend-developer");
        Assert.Contains(merged, n => n.Id == fromApi);

        var unchanged = CloudFolderTree.MergePriorProvisionalLocalOnlyKids(
            prior,
            prior,
            CloudInteractiveListing.IsProvisionalLocalId);
        Assert.Same(prior, unchanged);
    }

    [Fact]
    public void MergePriorProvisionalLocalOnlyKids_Ftd1_SameLeafDifferentId_NoTwin()
    {
        var provisional = CloudInteractiveListing.ProvisionalLocalId("map/Agents");
        var fromApi = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var prior = new[]
        {
            new CloudFolderTree.Node(provisional, "Agents"),
            new CloudFolderTree.Node(fromApi, "User_Test_1")
        };
        // Soft Ready→Api refresh keeps Api leaf "Agents" while prior still has provisional twin.
        var incoming = new[]
        {
            new CloudFolderTree.Node(fromApi, "User_Test_1"),
            new CloudFolderTree.Node(Guid.Parse("11111111-2222-3333-4444-555555555555"), "Agents")
        };

        var merged = CloudFolderTree.MergePriorProvisionalLocalOnlyKids(
            prior,
            incoming,
            CloudInteractiveListing.IsProvisionalLocalId);

        Assert.Equal(2, merged.Count);
        Assert.DoesNotContain(merged, n => n.Id == provisional);
        Assert.Single(merged, n =>
            string.Equals(n.Name, "Agents", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MergePriorProvisionalLocalOnlyKids_Ftd1_DualProvisionalsSameLeaf_OneRow()
    {
        var a = CloudInteractiveListing.ProvisionalLocalId("map/Agents");
        var b = CloudInteractiveListing.ProvisionalLocalId("other-prefix/Agents");
        Assert.NotEqual(a, b);
        var prior = new[]
        {
            new CloudFolderTree.Node(a, "Agents"),
            new CloudFolderTree.Node(b, "Agents")
        };
        var incoming = Array.Empty<CloudFolderTree.Node>();

        var merged = CloudFolderTree.MergePriorProvisionalLocalOnlyKids(
            prior,
            incoming,
            CloudInteractiveListing.IsProvisionalLocalId);

        Assert.Single(merged);
        Assert.Equal("Agents", merged[0].Name);
        Assert.Equal(a, merged[0].Id);
    }
}

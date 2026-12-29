using System.Collections.ObjectModel;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>AT-CFD-6 / NFR-SYNC-1 — local mirror delete soft-fail.</summary>
[Trait("Category", "Offline")]
public class CloudMappingMirrorPathsTests
{
    public CloudMappingMirrorPathsTests()
    {
        DeletedLocalMirrorTombstones.ClearForTests();
    }

    [Fact]
    public void AddMissing_MergesStoreDedicatedMap_WithoutDroppingParent()
    {
        var parentId = Guid.NewGuid();
        var mapId = Guid.NewGuid();
        var parentLocal = Path.Combine(Path.GetTempPath(), "pl-cfd-parent-" + Guid.NewGuid().ToString("N"));
        var mapLocal = Path.Combine(Path.GetTempPath(), "pl-cfd-ded-" + Guid.NewGuid().ToString("N"));
        var live = new ObservableCollection<CloudSyncMapping>
        {
            new() { CloudFolderId = parentId, LocalPath = parentLocal, CloudFolderName = "MyNotesFolder" }
        };
        var store = new[]
        {
            new CloudSyncMapping { CloudFolderId = parentId, LocalPath = parentLocal, CloudFolderName = "MyNotesFolder" },
            new CloudSyncMapping { CloudFolderId = mapId, LocalPath = mapLocal, CloudFolderName = "AT-CFD-map" }
        };

        Assert.Equal(1, CloudSyncMappingsMerge.AddMissing(live, store));
        Assert.Equal(2, live.Count);
        Assert.Contains(live, m => m.CloudFolderId == parentId);
        Assert.Contains(live, m => m.CloudFolderId == mapId && m.LocalPath == mapLocal);
        Assert.Equal(0, CloudSyncMappingsMerge.AddMissing(live, store));
    }

    [Fact]
    public void AddMissing_ThenMappedRootDelete_RemovesLocalTree()
    {
        var mapId = Guid.NewGuid();
        var cloudRootId = Guid.NewGuid();
        var localRoot = Path.Combine(Path.GetTempPath(), "pl-cfd-merge-del-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(localRoot, "nested"));
        File.WriteAllText(Path.Combine(localRoot, "nested", "a.txt"), "x");
        var live = new ObservableCollection<CloudSyncMapping>();
        var store = new[]
        {
            new CloudSyncMapping { CloudFolderId = mapId, LocalPath = localRoot, CloudFolderName = "MappedRoot" }
        };
        CloudSyncMappingsMerge.AddMissing(live, store);
        var crumbs = new[] { new CloudBreadcrumbEntry { Id = cloudRootId, Name = "My Cloud", Index = 0 } };
        var item = new CloudItemViewModel { Id = mapId, Name = "MappedRoot", IsFolder = true };

        var path = CloudMappingMirrorPaths.GetLocalPathForCloudItem(item, crumbs, live);
        Assert.Equal(localRoot, path);
        Assert.True(CloudMappingMirrorPaths.DeleteLocalMirror(item, path));
        Assert.False(Directory.Exists(localRoot));
    }

    [Fact]
    public void DeleteLocalMirror_MissingPath_ReturnsTrue()
    {
        var item = new CloudItemViewModel { Id = Guid.NewGuid(), Name = "gone", IsFolder = true };
        Assert.True(CloudMappingMirrorPaths.DeleteLocalMirror(item, null));
        Assert.True(CloudMappingMirrorPaths.DeleteLocalMirror(
            item,
            Path.Combine(Path.GetTempPath(), "pl-cfd-missing-" + Guid.NewGuid().ToString("N"))));
    }

    [Fact]
    public void DeleteLocalMirror_ExistingFolder_RemovesTree()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-cfd-folder-" + Guid.NewGuid().ToString("N"));
        var nested = Path.Combine(root, "child");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "a.txt"), "x");
        var item = new CloudItemViewModel { Id = Guid.NewGuid(), Name = "root", IsFolder = true };

        Assert.True(CloudMappingMirrorPaths.DeleteLocalMirror(item, root));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void DeleteLocalMirror_ExistingFile_RemovesFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "pl-cfd-file-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, "x");
        var item = new CloudItemViewModel { Id = Guid.NewGuid(), Name = "f.txt", IsFolder = false };

        Assert.True(CloudMappingMirrorPaths.DeleteLocalMirror(item, path));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void GetLocalPathForCloudItem_UnderMappedBreadcrumb_CombinesSegments()
    {
        var mapId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var localRoot = Path.Combine(Path.GetTempPath(), "pl-cfd-map");
        var crumbs = new[]
        {
            new CloudBreadcrumbEntry { Id = mapId, Name = "Mapped", Index = 0 },
            new CloudBreadcrumbEntry { Id = childId, Name = "Child", Index = 1 }
        };
        var mappings = new[]
        {
            new CloudSyncMapping
            {
                CloudFolderId = mapId,
                CloudFolderName = "Mapped",
                LocalPath = localRoot
            }
        };
        var item = new CloudItemViewModel { Id = Guid.NewGuid(), Name = "doc.txt", IsFolder = false };

        var path = CloudMappingMirrorPaths.GetLocalPathForCloudItem(item, crumbs, mappings);
        Assert.Equal(Path.Combine(localRoot, "Child", "doc.txt"), path);
    }

    /// <summary>
    /// AT-CFD-6: deleting a mapped root from My Cloud (parent list) — breadcrumb has no mapping;
    /// local path must resolve from item.Id mapping, not null.
    /// </summary>
    [Fact]
    public void GetLocalPathForCloudItem_MappedRootFromParentList_UsesItemMapping()
    {
        var mapId = Guid.NewGuid();
        var cloudRootId = Guid.NewGuid();
        var localRoot = Path.Combine(Path.GetTempPath(), "pl-cfd-map-root-" + Guid.NewGuid().ToString("N"));
        var crumbs = new[]
        {
            new CloudBreadcrumbEntry { Id = cloudRootId, Name = "My Cloud", Index = 0 }
        };
        var mappings = new[]
        {
            new CloudSyncMapping
            {
                CloudFolderId = mapId,
                CloudFolderName = "MappedRoot",
                LocalPath = localRoot
            }
        };
        var item = new CloudItemViewModel { Id = mapId, Name = "MappedRoot", IsFolder = true };

        var path = CloudMappingMirrorPaths.GetLocalPathForCloudItem(item, crumbs, mappings);
        Assert.Equal(localRoot, path);
    }

    [Fact]
    public void GetLocalPathForCloudItem_MappedRootFromParentList_ThenDeleteRemovesTree()
    {
        var mapId = Guid.NewGuid();
        var cloudRootId = Guid.NewGuid();
        var localRoot = Path.Combine(Path.GetTempPath(), "pl-cfd-map-del-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(localRoot, "nested"));
        File.WriteAllText(Path.Combine(localRoot, "nested", "a.txt"), "x");
        var crumbs = new[]
        {
            new CloudBreadcrumbEntry { Id = cloudRootId, Name = "My Cloud", Index = 0 }
        };
        var mappings = new[]
        {
            new CloudSyncMapping
            {
                CloudFolderId = mapId,
                CloudFolderName = "MappedRoot",
                LocalPath = localRoot
            }
        };
        var item = new CloudItemViewModel { Id = mapId, Name = "MappedRoot", IsFolder = true };

        var path = CloudMappingMirrorPaths.GetLocalPathForCloudItem(item, crumbs, mappings);
        Assert.True(CloudMappingMirrorPaths.DeleteLocalMirror(item, path));
        Assert.False(Directory.Exists(localRoot));
    }

    [Fact]
    public void UnionFromStore_RefreshesStaleLocalPath_ForExistingId()
    {
        var mapId = Guid.NewGuid();
        var stale = Path.Combine(Path.GetTempPath(), "pl-cfd-stale-" + Guid.NewGuid().ToString("N"));
        var fresh = Path.Combine(Path.GetTempPath(), "pl-cfd-fresh-" + Guid.NewGuid().ToString("N"));
        var live = new ObservableCollection<CloudSyncMapping>
        {
            new() { CloudFolderId = mapId, LocalPath = stale, CloudFolderName = "Old" }
        };
        var store = new[]
        {
            new CloudSyncMapping { CloudFolderId = mapId, LocalPath = fresh, CloudFolderName = "AT-CFD-map" }
        };

        Assert.Equal(1, CloudSyncMappingsMerge.UnionFromStore(live, store));
        Assert.Single(live);
        Assert.Equal(fresh, live[0].LocalPath);
        Assert.Equal("AT-CFD-map", live[0].CloudFolderName);
    }

    [Fact]
    public void TryFindMappingCoveringLocalPath_Ftd2_MappedNotesRootReturnsCloudFolder()
    {
        var ut1 = Guid.Parse("61d332d2-8bbb-4ee0-a2da-e5ddb667e153");
        var maps = new[]
        {
            new CloudSyncMapping
            {
                CloudFolderId = ut1,
                LocalPath = @"D:\Cloud\User_Test_1",
                CloudFolderName = "User_Test_1"
            },
            new CloudSyncMapping
            {
                CloudFolderId = Guid.Parse("ae7c01a2-f94d-4c49-a146-5ae355534c08"),
                LocalPath = @"D:\- Projects\Protolink.ru",
                CloudFolderName = "Protolink.ru"
            }
        };

        Assert.True(CloudMappingMirrorPaths.TryFindMappingCoveringLocalPath(
            @"D:\Cloud\User_Test_1", maps, out var mapped));
        Assert.Equal(ut1, mapped.CloudFolderId);
        Assert.False(CloudMappingMirrorPaths.TryFindMappingCoveringLocalPath(
            @"D:\tmp\MyNotesFolder", maps, out _));
    }

    [Fact]
    public void TryFindProvisionalMirror_Ftd2_ColdLastOpenRecoversMappedDiskFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-ftd2-prov-" + Guid.NewGuid().ToString("N"));
        var nested = Path.Combine(root, "child_user_test_1", "leaf_empty");
        Directory.CreateDirectory(nested);
        try
        {
            var mapId = Guid.NewGuid();
            var maps = new[]
            {
                new CloudSyncMapping
                {
                    CloudFolderId = mapId,
                    LocalPath = root,
                    CloudFolderName = "User_Test_1"
                }
            };
            var provisional = CloudInteractiveListing.ProvisionalLocalId("child_user_test_1/leaf_empty");
            Assert.True(CloudInteractiveListing.IsProvisionalLocalId(provisional));
            Assert.True(CloudMappingMirrorPaths.TryFindProvisionalMirror(
                provisional, maps, out var mapped, out var dir, out var rel));
            Assert.Equal(mapId, mapped.CloudFolderId);
            Assert.Equal(nested, dir);
            Assert.Equal("child_user_test_1/leaf_empty", rel);
            Assert.False(CloudMappingMirrorPaths.TryFindProvisionalMirror(
                Guid.NewGuid(), maps, out _, out _, out _));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public void DeletedLocalMirrorTombstones_BlocksDescendantPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-cfd-tomb-" + Guid.NewGuid().ToString("N"));
        DeletedLocalMirrorTombstones.Remember(root);
        Assert.True(DeletedLocalMirrorTombstones.IsUnderTombstone(root));
        Assert.True(DeletedLocalMirrorTombstones.IsUnderTombstone(Path.Combine(root, "nested", "a.txt")));
        Assert.False(DeletedLocalMirrorTombstones.IsUnderTombstone(Path.Combine(Path.GetTempPath(), "other")));
    }
}

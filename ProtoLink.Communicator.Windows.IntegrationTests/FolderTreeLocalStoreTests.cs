using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services.Cloud;
using ProtoLink.Communicator.Windows.Services.Sync;
using System.Windows.Threading;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class FolderTreeLocalStoreTests
{
    [Fact]
    public void ReloadPriority_YieldsToInput()
    {
        Assert.Equal(DispatcherPriority.Background, FolderTreeLocalStore.ReloadPriority);
        Assert.True((int)FolderTreeLocalStore.ReloadPriority < (int)DispatcherPriority.Input);
        Assert.True((int)FolderTreeLocalStore.ReloadPriority < (int)DispatcherPriority.Normal);
    }

    [Fact]
    public void TryResolve_UnknownWhenNoStoreSource()
    {
        var ok = FolderTreeLocalStore.TryResolveFolderKids(
            listingCachePresent: false,
            listingKids: null,
            metaKnown: false,
            metaKids: null,
            diskFolderKids: null,
            out var kids);
        Assert.False(ok);
        Assert.Empty(kids);
    }

    [Fact]
    public void TryResolve_ListingCacheKnownEmptyIsLeaf()
    {
        var ok = FolderTreeLocalStore.TryResolveFolderKids(
            listingCachePresent: true,
            listingKids: Array.Empty<FolderTreeLocalStore.StoreKid>(),
            metaKnown: false,
            metaKids: null,
            diskFolderKids: null,
            out var kids);
        Assert.True(ok);
        Assert.Empty(kids);
    }

    [Fact]
    public void TryResolve_MergesListingMetaAndDiskFolderKids()
    {
        var cacheId = Guid.NewGuid();
        var metaId = Guid.NewGuid();
        var diskId = Guid.NewGuid();
        var ok = FolderTreeLocalStore.TryResolveFolderKids(
            listingCachePresent: true,
            listingKids: new[] { new FolderTreeLocalStore.StoreKid(cacheId, "CacheKid", true) },
            metaKnown: true,
            metaKids: new[]
            {
                new FolderTreeLocalStore.StoreKid(metaId, "MetaKid", true),
                new FolderTreeLocalStore.StoreKid(Guid.NewGuid(), "file.txt", false)
            },
            diskFolderKids: new[] { new FolderTreeLocalStore.StoreKid(diskId, "DiskKid", true) },
            out var kids);
        Assert.True(ok);
        Assert.Equal(3, kids.Count);
        Assert.Contains(kids, n => n.Id == cacheId);
        Assert.Contains(kids, n => n.Id == metaId);
        Assert.Contains(kids, n => n.Id == diskId);
    }

    [Fact]
    public void TryResolve_DiskEmptyAloneStaysUnknown()
    {
        var ok = FolderTreeLocalStore.TryResolveFolderKids(
            listingCachePresent: false,
            listingKids: null,
            metaKnown: false,
            metaKids: null,
            diskFolderKids: Array.Empty<FolderTreeLocalStore.StoreKid>(),
            out _);
        Assert.False(ok);
    }

    [Fact]
    public void ListingCache_HasSavedListing_DistinguishesMissingAndEmpty()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-lfb1-listing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cache = new CloudListingDiskCache(root);
            var folderId = Guid.NewGuid();
            Assert.False(cache.HasSavedListing(folderId));
            File.WriteAllText(
                Path.Combine(root, $"listing-{folderId:N}.json"),
                "{\"folderId\":\"" + folderId.ToString("D") + "\",\"savedUtc\":\"2026-12-29T00:00:00Z\",\"items\":[]}");
            Assert.True(cache.HasSavedListing(folderId));
            Assert.Empty(cache.TryLoad(folderId));

            var corruptId = Guid.NewGuid();
            var corruptPath = Path.Combine(root, $"listing-{corruptId:N}.json");
            File.WriteAllBytes(corruptPath, new byte[104]);
            Assert.False(cache.HasSavedListing(corruptId));
            Assert.Empty(cache.TryLoad(corruptId));
            Assert.False(File.Exists(corruptPath));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public void MetadataStore_WarmLoad_ServesChildrenWithoutUiParseLater()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pl-lfb1-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new JsonSyncMetadataStore(dir);
            var parent = Guid.NewGuid();
            var child = Guid.NewGuid();
            store.Upsert(new SyncItemMeta
            {
                MappingId = "map",
                RemoteId = parent,
                ParentRemoteId = Guid.NewGuid(),
                RelativePath = "Parent",
                IsFolder = true
            });
            store.Upsert(new SyncItemMeta
            {
                MappingId = "map",
                RemoteId = child,
                ParentRemoteId = parent,
                RelativePath = "Parent/Kid",
                IsFolder = true
            });

            var warmed = new JsonSyncMetadataStore(dir);
            warmed.WarmLoad();
            var kids = warmed.FindChildrenByParentRemoteId(parent);
            Assert.Single(kids);
            Assert.Equal(child, kids[0].RemoteId);
            Assert.True(warmed.IsParentKnown(parent));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best-effort */ }
        }
    }
}

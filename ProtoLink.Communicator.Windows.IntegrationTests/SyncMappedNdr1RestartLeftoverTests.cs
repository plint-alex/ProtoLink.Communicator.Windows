using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// AT-NDR1-10…15 / 20…49: Cloud-first rename, CFD/MHC restart persist,
/// remote Agents leftover no-resurrect, leftover LocalOnly store snapshot and look.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMappedNdr1RestartLeftoverTests
{
    [Fact]
    public async Task Reconcile_CloudFirstRename_DoesNotTombstoneOldPath()
    {
        var fx = Ndr1RestartFixture.Create();
        try
        {
            fx.Handler.CloudRenameFileTo = "renamed_cloud_test.txt";
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            var dest = Path.Combine(fx.Root, "renamed_cloud_test.txt");
            Assert.True(File.Exists(dest), "AT-NDR1-10: Cloud-first rename must follow locally");
            Assert.False(File.Exists(fx.FileFullPath));
            Assert.False(fx.Store.Tombstones.Contains(fx.Mapping.Id, fx.FileRel, fx.FileId));
            Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m =>
                m.RemoteId == fx.FileId
                && string.Equals(m.RelativePath, "renamed_cloud_test.txt", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(0, fx.Handler.DeleteEntityCalls);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Restart_AfterCfdPersist_SeedInventoryDoesNotRematerialize()
    {
        var fx = Ndr1RestartFixture.Create();
        try
        {
            fx.Store.Tombstones.PersistDelete(fx.Mapping.Id, fx.FolderRel, fx.FolderId, isFolder: true);
            fx.Store.RemoveByRemoteIds(new[] { fx.FolderId });
            Directory.Delete(fx.FolderFullPath, recursive: true);

            var restartedStore = new JsonSyncMetadataStore(fx.MetaDir);
            restartedStore.WarmLoad();
            var restarted = new SyncEngine(restartedStore, new CloudApiService(fx.Http));
            await restarted.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.False(Directory.Exists(fx.FolderFullPath), "AT-NDR1-12: CFD durable tombstone must survive restart");
            Assert.True(restartedStore.Tombstones.Contains(fx.Mapping.Id, fx.FolderRel, fx.FolderId));
            Assert.DoesNotContain(restartedStore.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.FolderId);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public void CfdDeleteAsync_PersistsDurableTombstone_BeforeBindDrop()
    {
        var src = ReadRepoFile("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.Mutations.cs");
        var deleteAt = src.IndexOf("PersistDelete", StringComparison.Ordinal);
        var dropAt = src.IndexOf("RemoveByRemoteIds(deletedIds)", StringComparison.Ordinal);
        Assert.True(deleteAt >= 0, "AT-NDR1-12: CFD path must persist durable tombstones");
        Assert.True(dropAt > deleteAt, "AT-NDR1-16: persist tombstone first, then drop the present bind");
        var deleteAsync = ExtractAround(src, "FinishDeleteBackgroundAsync");
        Assert.DoesNotContain("IsUnderAgentsTree", src.Substring(Math.Max(0, deleteAt - 800), 1600), StringComparison.Ordinal);
        Assert.DoesNotContain("IsUnderAgentsTree", deleteAsync, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restart_AfterMhcHide_DoesNotAddEntityLeftoverDisk()
    {
        var fx = HideRestartFixture.Create();
        try
        {
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });
            Assert.True(fx.Store.Tombstones.Contains(fx.Mapping.Id, fx.HiddenRel, fx.HiddenFileId));
            Assert.Equal(SyncTombstoneStore.KindHide, fx.Store.Tombstones.KindOf(fx.Mapping.Id, fx.HiddenRel, fx.HiddenFileId));

            File.WriteAllText(fx.HiddenFullPath, "fic1-hidden-body");
            DeletedLocalMirrorTombstones.ClearForTests();
            var restartedStore = new JsonSyncMetadataStore(fx.MetaDir);
            restartedStore.WarmLoad();
            var restarted = new SyncEngine(restartedStore, new CloudApiService(fx.Http));
            await restarted.PushLocalChangesAsync(new[] { fx.Mapping });

            Assert.Equal(0, fx.Handler.AddEntityCalls);
            Assert.Equal(0, fx.Handler.AddEntitiesCalls);
            Assert.True(restartedStore.Tombstones.Contains(fx.Mapping.Id, fx.HiddenRel, fx.HiddenFileId));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_RemoteAgentsCloudDelete_KeepsLeftover_DoesNotAddEntity()
    {
        var fx = Ndr1RestartFixture.Create(agentsShaped: true);
        try
        {
            SeedParentListing(fx);
            fx.Handler.OmitFolder = true;
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(Directory.Exists(fx.FolderFullPath), "AT-NDR1-22: Agents skip keeps leftover local");
            Assert.Equal(0, fx.Handler.AddEntityCalls);
            Assert.Equal(0, fx.Handler.AddEntitiesCalls);
            Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.FolderId);
            Assert.Equal(
                SyncTombstoneStore.KindNoResurrect,
                fx.Store.Tombstones.KindOf(fx.Mapping.Id, fx.FolderRel, fx.FolderId));
            Assert.Contains(
                fx.Store.GetAll(fx.Mapping.Id),
                m => m.RemoteId == Guid.Empty
                     && string.Equals(m.RelativePath, fx.FolderRel, StringComparison.OrdinalIgnoreCase)
                     && m.IsFolder);
            Assert.True(File.Exists(fx.FileFullPath), "AT-NDR1-24: leftover landed file stays");
            Assert.Contains(
                fx.Store.GetAll(fx.Mapping.Id),
                m => m.RemoteId == Guid.Empty
                     && string.Equals(m.RelativePath, fx.FileRel, StringComparison.OrdinalIgnoreCase)
                     && !m.IsFolder);

            var cache = new CloudListingDiskCache(Path.Combine(fx.MetaDir, "cloud-listing-cache"));
            Assert.DoesNotContain(cache.TryLoad(fx.FolderParentId), c => c.Id == fx.FolderId);
            Assert.DoesNotContain(cache.TryLoad(fx.FolderId), c => c.Id == fx.FileId);

            DeletedLocalMirrorTombstones.ClearForTests();
            var restartedStore = new JsonSyncMetadataStore(fx.MetaDir);
            restartedStore.WarmLoad();
            var restarted = new SyncEngine(restartedStore, new CloudApiService(fx.Http));
            await restarted.PushLocalChangesAsync(new[] { fx.Mapping });
            Assert.Equal(0, fx.Handler.AddEntityCalls);
            Assert.Equal(0, fx.Handler.AddEntitiesCalls);
            Assert.True(Directory.Exists(fx.FolderFullPath));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_EmptyRootListing_DoesNotMassMarkAgentsNoResurrect()
    {
        var fx = Ndr1RestartFixture.Create(agentsShaped: true);
        try
        {
            fx.Handler.EmptyRootListing = true;
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(Directory.Exists(fx.FolderFullPath));
            Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.FolderId);
            Assert.False(fx.Store.Tombstones.Contains(fx.Mapping.Id, fx.FolderRel, fx.FolderId));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_RemoteAgentsCloudDelete_FileLeftover_DoesNotAddEntity()
    {
        var fx = Ndr1RestartFixture.Create(agentsShaped: true);
        try
        {
            SeedParentListing(fx);
            SeedFolderListing(fx);
            fx.Handler.OmitFile = true;
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(File.Exists(fx.FileFullPath), "AT-NDR1-22: Agents skip keeps leftover file");
            Assert.True(Directory.Exists(fx.FolderFullPath));
            Assert.Equal(0, fx.Handler.AddEntityCalls);
            Assert.Equal(0, fx.Handler.AddEntitiesCalls);
            Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.FileId);
            Assert.Equal(
                SyncTombstoneStore.KindNoResurrect,
                fx.Store.Tombstones.KindOf(fx.Mapping.Id, fx.FileRel, fx.FileId));
            Assert.Contains(
                fx.Store.GetAll(fx.Mapping.Id),
                m => m.RemoteId == Guid.Empty
                     && string.Equals(m.RelativePath, fx.FileRel, StringComparison.OrdinalIgnoreCase)
                     && !m.IsFolder);

            var cache = new CloudListingDiskCache(Path.Combine(fx.MetaDir, "cloud-listing-cache"));
            Assert.DoesNotContain(cache.TryLoad(fx.FolderId), c => c.Id == fx.FileId);

            DeletedLocalMirrorTombstones.ClearForTests();
            var restartedStore = new JsonSyncMetadataStore(fx.MetaDir);
            restartedStore.WarmLoad();
            var restarted = new SyncEngine(restartedStore, new CloudApiService(fx.Http));
            await restarted.PushLocalChangesAsync(new[] { fx.Mapping });
            Assert.Equal(0, fx.Handler.AddEntityCalls);
            Assert.Equal(0, fx.Handler.AddEntitiesCalls);
            Assert.True(File.Exists(fx.FileFullPath));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public void LookMode_StoredLeftoverLocalOnly_LocalKeeps_CloudOmits()
    {
        var relFolder = "Agents/roles/wiki-curator/done/ndr1_test_folder";
        var relFile = relFolder + "/ndr1_file_test.txt";
        var folderId = FolderTreeExpandCollapseRefreshLocalFxc1.StoredLocalOnlyId(relFolder, Guid.Empty);
        var fileId = FolderTreeExpandCollapseRefreshLocalFxc1.StoredLocalOnlyId(relFile, Guid.Empty);
        Assert.True(CloudInteractiveListing.IsProvisionalLocalId(folderId), "AT-NDR1-40: leftover uses provisional UI identity");
        Assert.True(CloudInteractiveListing.IsProvisionalLocalId(fileId));

        var leftover = CloudLookFilter.ResolveMappedLookPresence(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            cloudInventoryId: false);
        Assert.Equal(CloudInteractiveListing.CloudPresenceKind.LocalOnly, leftover);
        Assert.True(CloudLookFilter.IsVisible(leftover, FolderLookMode.Combined), "AT-NDR1-24: Combined still shows leftover");
        Assert.True(CloudLookFilter.IsVisible(leftover, FolderLookMode.Local), "AT-NDR1-40: Local look keeps leftover LocalOnly");
        Assert.False(CloudLookFilter.IsVisible(leftover, FolderLookMode.Cloud), "AT-NDR1-42: Cloud look omits leftover LocalOnly");

        var staleCloudGuid = CloudLookFilter.ResolveMappedLookPresence(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            cloudInventoryId: true);
        Assert.True(
            CloudLookFilter.IsVisible(staleCloudGuid, FolderLookMode.Cloud),
            "AT-NDR1-42: leftover must not keep Cloud Guid or FTD2 paints stale Both on Cloud look");

        var fxc1 = ReadRepoFile("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.Fxc1.cs");
        var union = ExtractMethod(fxc1, "UnionStoredLeftoverLocalOnly");
        Assert.Contains("Presence = CloudInteractiveListing.CloudPresenceKind.LocalOnly", union, StringComparison.Ordinal);
        Assert.Contains("StoredLocalOnlyId", union, StringComparison.Ordinal);
        Assert.Contains("IsLocalProvisional = true", union, StringComparison.Ordinal);
        Assert.Contains("RemoteId != Guid.Empty", union, StringComparison.Ordinal);
        var stored = ExtractMethod(fxc1, "BuildFxc1StoredListing");
        Assert.Contains("RemoteId == Guid.Empty", stored, StringComparison.Ordinal);
        Assert.Contains("LocalOnly", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("TryListLocalChildren", stored, StringComparison.Ordinal);

        var vm = ReadRepoFile("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.cs");
        var lastOpen = ExtractMethod(vm, "TryPaintListingFromDisk");
        Assert.Contains("UnionStoredLeftoverLocalOnly", lastOpen, StringComparison.Ordinal);
        Assert.Contains("PaintListingThroughLook", lastOpen, StringComparison.Ordinal);
        Assert.DoesNotContain("TryListLocalChildren", lastOpen, StringComparison.Ordinal);
        var soft = ExtractMethod(vm, "TryApplySyncMetaSoftReady");
        Assert.Contains("UnionStoredLeftoverLocalOnly", soft, StringComparison.Ordinal);
        Assert.Contains("PaintListingThroughLook", soft, StringComparison.Ordinal);
        var paint = ExtractMethod(vm, "PaintListingThroughLook");
        Assert.Contains("ProjectItems", paint, StringComparison.Ordinal);
        Assert.Contains("LookPresenceOf", paint, StringComparison.Ordinal);
        Assert.Contains("_lookSourceListing = fullUnion", paint, StringComparison.Ordinal);

        var look = ReadRepoFile("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.QuickStore.cs");
        Assert.Contains("_lookSourceListing", ExtractMethod(look, "ApplyFolderLookProjection"), StringComparison.Ordinal);
        var presenceOf = ExtractMethod(look, "LookPresenceOf");
        Assert.Contains("IsProvisionalLocalId", presenceOf, StringComparison.Ordinal);
        Assert.Contains("ResolveMappedLookPresence", presenceOf, StringComparison.Ordinal);

        var tree = ReadRepoFile("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.FolderTree.cs");
        var treeLook = ExtractMethod(tree, "ProjectFolderTreeChildrenForLook");
        Assert.Contains("IsProvisionalLocalId", treeLook, StringComparison.Ordinal);
        Assert.Contains("ResolveMappedLookPresence", treeLook, StringComparison.Ordinal);
        Assert.Contains("FolderLookMode", treeLook, StringComparison.Ordinal);

        var treeFirst = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.FolderTreeLocalFirst.cs");
        var treeUnion = ExtractMethod(treeFirst, "UnionStoredLeftoverLocalOnlyFolderKids");
        Assert.Contains("StoredLocalOnlyId", treeUnion, StringComparison.Ordinal);
        Assert.Contains("CloudPresenceKind.LocalOnly", treeUnion, StringComparison.Ordinal);
        Assert.DoesNotContain("TryListLocalChildren", treeUnion, StringComparison.Ordinal);
    }

    [Fact]
    public void StoreFirstPaint_UnionsStoredLeftoverLocalOnly()
    {
        var vm = ReadRepoFile("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.cs");
        var disk = ExtractMethod(vm, "TryPaintListingFromDisk");
        Assert.Contains("UnionStoredLeftoverLocalOnly", disk, StringComparison.Ordinal);
        Assert.DoesNotContain("TryListLocalChildren", disk, StringComparison.Ordinal);
        var soft = ExtractMethod(vm, "TryApplySyncMetaSoftReady");
        Assert.Contains("UnionStoredLeftoverLocalOnly", soft, StringComparison.Ordinal);
        Assert.DoesNotContain("TryListLocalChildren", soft, StringComparison.Ordinal);

        var tree = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.FolderTreeLocalFirst.cs");
        Assert.Contains("UnionStoredLeftoverLocalOnlyFolderKids", tree, StringComparison.Ordinal);
        Assert.DoesNotContain("TryListLocalChildren", ExtractMethod(tree, "TryApplyFolderTreeChildrenFromLocalStore"), StringComparison.Ordinal);
    }

    private static void SeedParentListing(Ndr1RestartFixture fx)
    {
        var cache = new CloudListingDiskCache(Path.Combine(fx.MetaDir, "cloud-listing-cache"));
        cache.SaveAsap(
            fx.FolderParentId,
            new[]
            {
                new CloudListingDiskCache.CachedListingItem(
                    fx.FolderId,
                    Path.GetFileName(fx.FolderRel.Replace('/', Path.DirectorySeparatorChar)),
                    true,
                    null,
                    DateTime.UtcNow,
                    Presence: "Both")
            });
    }

    private static void SeedFolderListing(Ndr1RestartFixture fx)
    {
        var cache = new CloudListingDiskCache(Path.Combine(fx.MetaDir, "cloud-listing-cache"));
        cache.SaveAsap(
            fx.FolderId,
            new[]
            {
                new CloudListingDiskCache.CachedListingItem(
                    fx.FileId,
                    Path.GetFileName(fx.FileRel.Replace('/', Path.DirectorySeparatorChar)),
                    false,
                    null,
                    DateTime.UtcNow,
                    Presence: "Both")
            });
    }

    private static string ExtractMethod(string src, string name)
    {
        var start = src.IndexOf("bool " + name, StringComparison.Ordinal);
        if (start < 0)
            start = src.IndexOf("void " + name, StringComparison.Ordinal);
        if (start < 0)
            start = src.IndexOf("List<CloudItemViewModel> " + name, StringComparison.Ordinal);
        if (start < 0)
            start = src.IndexOf("IReadOnlyList<CloudFolderTree.Node> " + name, StringComparison.Ordinal);
        if (start < 0)
            start = src.IndexOf("IReadOnlyDictionary<Guid, IReadOnlyList<CloudFolderTree.Node>> " + name, StringComparison.Ordinal);
        if (start < 0)
            start = src.IndexOf("CloudInteractiveListing.CloudPresenceKind " + name, StringComparison.Ordinal);
        if (start < 0)
            start = src.IndexOf(name + "(", StringComparison.Ordinal);
        Assert.True(start >= 0, "missing " + name);
        var brace = src.IndexOf('{', start);
        Assert.True(brace > start);
        var depth = 0;
        for (var i = brace; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}')
            {
                depth--;
                if (depth == 0)
                    return src.Substring(start, i - start + 1);
            }
        }

        throw new InvalidOperationException("unclosed " + name);
    }

    private static string ExtractAround(string src, string name)
    {
        var start = src.IndexOf(name, StringComparison.Ordinal);
        Assert.True(start >= 0, "missing " + name);
        return src.Substring(start, Math.Min(800, src.Length - start));
    }

    private static string ReadRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var probe = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
            if (File.Exists(probe))
                return File.ReadAllText(Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray()));
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate Communicator.Windows repo root from " + AppContext.BaseDirectory);
    }

    private sealed class Ndr1RestartFixture
    {
        public required string Root { get; init; }
        public required string MetaDir { get; init; }
        public required JsonSyncMetadataStore Store { get; init; }
        public required SyncEngine Engine { get; init; }
        public required SyncMappingInfo Mapping { get; init; }
        public required Ndr1RestartHttpHandler Handler { get; init; }
        public required HttpClient Http { get; init; }
        public required Guid FolderId { get; init; }
        public required Guid FolderParentId { get; init; }
        public required Guid FileId { get; init; }
        public required string FolderRel { get; init; }
        public required string FileRel { get; init; }
        public string FolderFullPath => Path.Combine(Root, FolderRel.Replace('/', Path.DirectorySeparatorChar));
        public string FileFullPath => Path.Combine(Root, FileRel.Replace('/', Path.DirectorySeparatorChar));

        public static Ndr1RestartFixture Create(bool agentsShaped = false)
        {
            DeletedLocalMirrorTombstones.ClearForTests();
            var root = Path.Combine(Path.GetTempPath(), "pl-ndr1r-" + Guid.NewGuid().ToString("N"));
            var metaDir = Path.Combine(Path.GetTempPath(), "pl-ndr1r-meta-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(metaDir);
            var folderRel = agentsShaped
                ? "Agents/roles/wiki-curator/done/ndr1_test_folder"
                : "ndr1_folder_test";
            var fileRel = agentsShaped
                ? folderRel + "/ndr1_file_test.txt"
                : "ndr1_file_test.txt";
            Directory.CreateDirectory(Path.Combine(root, folderRel.Replace('/', Path.DirectorySeparatorChar)));
            File.WriteAllText(Path.Combine(root, fileRel.Replace('/', Path.DirectorySeparatorChar)), "ndr1-file-body");
            File.WriteAllText(Path.Combine(root, "keep.txt"), "keep");

            var mappingId = Guid.NewGuid().ToString("N");
            var cloudFolderId = Guid.NewGuid();
            var folderId = Guid.NewGuid();
            var fileId = Guid.NewGuid();
            var keepId = Guid.NewGuid();
            var store = new JsonSyncMetadataStore(metaDir);
            var chain = new List<(string Path, Guid Id, Guid ParentId)>();
            var folderParentId = cloudFolderId;
            if (agentsShaped)
            {
                var parts = folderRel.Split('/');
                var parent = cloudFolderId;
                var acc = "";
                for (var i = 0; i < parts.Length - 1; i++)
                {
                    acc = string.IsNullOrEmpty(acc) ? parts[i] : acc + "/" + parts[i];
                    var id = Guid.NewGuid();
                    Directory.CreateDirectory(Path.Combine(root, acc.Replace('/', Path.DirectorySeparatorChar)));
                    store.Upsert(new SyncItemMeta
                    {
                        MappingId = mappingId,
                        RemoteId = id,
                        ParentRemoteId = parent,
                        RelativePath = acc,
                        IsFolder = true,
                        SyncPhase = CloudItemSyncStatus.PhaseSynced
                    });
                    chain.Add((acc, id, parent));
                    parent = id;
                }

                folderParentId = parent;
                store.Upsert(new SyncItemMeta
                {
                    MappingId = mappingId,
                    RemoteId = folderId,
                    ParentRemoteId = parent,
                    RelativePath = folderRel,
                    IsFolder = true,
                    SyncPhase = CloudItemSyncStatus.PhaseSynced
                });
            }
            else
            {
                store.Upsert(new SyncItemMeta
                {
                    MappingId = mappingId,
                    RemoteId = folderId,
                    ParentRemoteId = cloudFolderId,
                    RelativePath = folderRel,
                    IsFolder = true,
                    SyncPhase = CloudItemSyncStatus.PhaseSynced
                });
            }

            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = fileId,
                ParentRemoteId = agentsShaped ? folderId : cloudFolderId,
                RelativePath = fileRel,
                SizeBytes = "ndr1-file-body".Length,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("ndr1-file-body")),
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = keepId,
                ParentRemoteId = cloudFolderId,
                RelativePath = "keep.txt",
                SizeBytes = 4,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("keep")),
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });

            var handler = new Ndr1RestartHttpHandler(
                cloudFolderId, folderId, fileId, keepId, folderRel, fileRel, chain,
                fileParentId: agentsShaped ? folderId : cloudFolderId);
            var http = new HttpClient(handler) { BaseAddress = new Uri("http://ndr1r.local/") };
            return new Ndr1RestartFixture
            {
                Root = root,
                MetaDir = metaDir,
                Store = store,
                Engine = new SyncEngine(store, new CloudApiService(http)),
                Mapping = new SyncMappingInfo
                {
                    Id = mappingId,
                    CloudFolderId = cloudFolderId,
                    LocalRootPath = root
                },
                Handler = handler,
                Http = http,
                FolderId = folderId,
                FolderParentId = folderParentId,
                FileId = fileId,
                FolderRel = folderRel,
                FileRel = fileRel
            };
        }

        public void Dispose()
        {
            Http.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class Ndr1RestartHttpHandler : HttpMessageHandler
    {
        private readonly Guid _rootId;
        private readonly Guid _folderId;
        private readonly Guid _fileId;
        private readonly Guid _keepId;
        private readonly string _folderRel;
        private readonly string _fileRel;
        private readonly List<(string Path, Guid Id, Guid ParentId)> _chain;
        private readonly Guid _fileParentId;
        public int DeleteEntityCalls { get; private set; }
        public int AddEntityCalls { get; private set; }
        public int AddEntitiesCalls { get; private set; }
        public bool OmitFolder { get; set; }
        public bool OmitFile { get; set; }
        public bool EmptyRootListing { get; set; }
        public string? CloudRenameFileTo { get; set; }

        public Ndr1RestartHttpHandler(
            Guid rootId,
            Guid folderId,
            Guid fileId,
            Guid keepId,
            string folderRel,
            string fileRel,
            List<(string Path, Guid Id, Guid ParentId)> chain,
            Guid fileParentId)
        {
            _rootId = rootId;
            _folderId = folderId;
            _fileId = fileId;
            _keepId = keepId;
            _folderRel = folderRel;
            _fileRel = fileRel;
            _chain = chain;
            _fileParentId = fileParentId;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(GetEntities(request));
            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                var idText = path.Split('/').LastOrDefault() ?? "";
                if (Guid.TryParse(idText, out var id) && id == _fileId)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(Encoding.UTF8.GetBytes("ndr1-file-body"))
                    });
                }
                if (Guid.TryParse(idText, out id) && id == _keepId)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(Encoding.UTF8.GetBytes("keep"))
                    });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (path.Contains("DeleteEntity", StringComparison.OrdinalIgnoreCase))
            {
                DeleteEntityCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                });
            }
            if (OfflineAddEntitiesStub.IsAddEntitiesPath(path))
            {
                AddEntitiesCalls++;
                var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "";
                return Task.FromResult(OfflineAddEntitiesStub.Respond(body));
            }
            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase))
            {
                AddEntityCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"id\":\"{Guid.NewGuid()}\"}}", Encoding.UTF8, "application/json")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
        }

        private HttpResponseMessage GetEntities(HttpRequestMessage request)
        {
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "{}";
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(body) ? "{}" : body);
            var list = new List<object>();
            if (TryGuids(doc.RootElement, "ids", out var ids))
            {
                foreach (var id in ids)
                    AddById(list, id);
            }
            else if (TryGuids(doc.RootElement, "parentIds", out var parents))
            {
                foreach (var parent in parents)
                    AddChildren(list, parent);
            }
            else
            {
                AddChildren(list, _rootId);
            }

            var json = JsonSerializer.Serialize(list);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }

        private void AddById(List<object> list, Guid id)
        {
            if (OmitFolder && id == _folderId)
                return;
            if (OmitFile && id == _fileId)
                return;
            if (id == _folderId)
                list.Add(Folder(_folderId, FolderParentId(), LeafName(_folderRel)));
            else if (id == _fileId)
                list.Add(FileEnt(_fileId, _fileParentId, CloudRenameFileTo ?? LeafName(_fileRel)));
            else if (id == _keepId)
                list.Add(FileEnt(_keepId, _rootId, "keep.txt"));
            else
            {
                var hit = _chain.FirstOrDefault(c => c.Id == id);
                if (hit.Id == id)
                    list.Add(Folder(hit.Id, hit.ParentId, LeafName(hit.Path)));
            }
        }

        private void AddChildren(List<object> list, Guid parent)
        {
            if (parent == _rootId)
            {
                if (EmptyRootListing)
                    return;
                if (_chain.Count == 0)
                {
                    if (!OmitFolder)
                        list.Add(Folder(_folderId, _rootId, LeafName(_folderRel)));
                }
                else
                    list.Add(Folder(_chain[0].Id, _rootId, LeafName(_chain[0].Path)));
                if (_fileParentId == _rootId && !OmitFile)
                    list.Add(FileEnt(_fileId, _rootId, CloudRenameFileTo ?? LeafName(_fileRel)));
                list.Add(FileEnt(_keepId, _rootId, "keep.txt"));
                return;
            }

            if (parent == _folderId)
            {
                if (!OmitFolder && !OmitFile && _fileParentId == _folderId)
                    list.Add(FileEnt(_fileId, _folderId, CloudRenameFileTo ?? LeafName(_fileRel)));
                return;
            }

            var idx = _chain.FindIndex(c => c.Id == parent);
            if (idx >= 0 && idx + 1 < _chain.Count)
            {
                var next = _chain[idx + 1];
                list.Add(Folder(next.Id, parent, LeafName(next.Path)));
            }
            else if (idx == _chain.Count - 1 && !OmitFolder)
            {
                list.Add(Folder(_folderId, parent, LeafName(_folderRel)));
            }
        }

        private Guid FolderParentId() =>
            _chain.Count == 0 ? _rootId : _chain[^1].Id;

        private static string LeafName(string relativePath) =>
            Path.GetFileName(relativePath.Replace('/', Path.DirectorySeparatorChar));

        private static bool TryGuids(JsonElement root, string name, out List<Guid> ids)
        {
            ids = new List<Guid>();
            if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Array || el.GetArrayLength() == 0)
                return false;
            foreach (var item in el.EnumerateArray())
                ids.Add(item.GetGuid());
            return ids.Count > 0;
        }

        private static object Folder(Guid id, Guid parent, string name) => new
        {
            id,
            parentIds = new[] { parent },
            code = CloudEntityCodes.CloudFolder,
            hidden = false,
            values = new[] { new { typeId = CloudEntityCodes.NameTypeId, value = name } }
        };

        private static object FileEnt(Guid id, Guid parent, string name) => new
        {
            id,
            parentIds = new[] { parent },
            code = CloudEntityCodes.CloudFile,
            hidden = false,
            values = new[] { new { typeId = CloudEntityCodes.NameTypeId, value = name } }
        };
    }

    private sealed class HideRestartFixture
    {
        public required string Root { get; init; }
        public required string MetaDir { get; init; }
        public required JsonSyncMetadataStore Store { get; init; }
        public required SyncEngine Engine { get; init; }
        public required SyncMappingInfo Mapping { get; init; }
        public required HideRestartHttpHandler Handler { get; init; }
        public required HttpClient Http { get; init; }
        public required Guid HiddenFileId { get; init; }
        public string HiddenRel => "at_fic1_leaf_files_only_test/readme_test.txt";
        public string HiddenFullPath => Path.Combine(Root, HiddenRel.Replace('/', Path.DirectorySeparatorChar));

        public static HideRestartFixture Create()
        {
            DeletedLocalMirrorTombstones.ClearForTests();
            var root = Path.Combine(Path.GetTempPath(), "pl-ndr1-mhc-" + Guid.NewGuid().ToString("N"));
            var metaDir = Path.Combine(Path.GetTempPath(), "pl-ndr1-mhc-meta-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "at_fic1_leaf_files_only_test"));
            Directory.CreateDirectory(Path.Combine(root, "child_user_test_1"));
            File.WriteAllText(Path.Combine(root, "at_fic1_leaf_files_only_test", "readme_test.txt"), "fic1-hidden-body");
            File.WriteAllText(Path.Combine(root, "keep.txt"), "keep");
            Directory.CreateDirectory(metaDir);

            var mappingId = Guid.NewGuid().ToString("N");
            var cloudFolderId = Guid.NewGuid();
            var parentFolderId = Guid.NewGuid();
            var hiddenFileId = Guid.NewGuid();
            var keepFileId = Guid.NewGuid();
            var stayFolderId = Guid.NewGuid();
            var store = new JsonSyncMetadataStore(metaDir);
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = parentFolderId,
                ParentRemoteId = cloudFolderId,
                RelativePath = "at_fic1_leaf_files_only_test",
                IsFolder = true,
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = hiddenFileId,
                ParentRemoteId = parentFolderId,
                RelativePath = "at_fic1_leaf_files_only_test/readme_test.txt",
                SizeBytes = "fic1-hidden-body".Length,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("fic1-hidden-body")),
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = keepFileId,
                ParentRemoteId = cloudFolderId,
                RelativePath = "keep.txt",
                SizeBytes = 4,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("keep")),
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = stayFolderId,
                ParentRemoteId = cloudFolderId,
                RelativePath = "child_user_test_1",
                IsFolder = true,
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });

            var handler = new HideRestartHttpHandler(cloudFolderId, parentFolderId, keepFileId, stayFolderId);
            var http = new HttpClient(handler) { BaseAddress = new Uri("http://ndr1-mhc.local/") };
            return new HideRestartFixture
            {
                Root = root,
                MetaDir = metaDir,
                Store = store,
                Engine = new SyncEngine(store, new CloudApiService(http)),
                Mapping = new SyncMappingInfo
                {
                    Id = mappingId,
                    CloudFolderId = cloudFolderId,
                    LocalRootPath = root
                },
                Handler = handler,
                Http = http,
                HiddenFileId = hiddenFileId
            };
        }

        public void Dispose()
        {
            Http.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class HideRestartHttpHandler : HttpMessageHandler
    {
        private readonly Guid _rootFolderId;
        private readonly Guid _parentFolderId;
        private readonly Guid _keepFileId;
        private readonly Guid _stayFolderId;
        public int AddEntityCalls { get; private set; }
        public int AddEntitiesCalls { get; private set; }

        public HideRestartHttpHandler(Guid rootFolderId, Guid parentFolderId, Guid keepFileId, Guid stayFolderId)
        {
            _rootFolderId = rootFolderId;
            _parentFolderId = parentFolderId;
            _keepFileId = keepFileId;
            _stayFolderId = stayFolderId;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(GetEntities(request));
            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("keep"))
                });
            }
            if (OfflineAddEntitiesStub.IsAddEntitiesPath(path))
            {
                AddEntitiesCalls++;
                var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "";
                return Task.FromResult(OfflineAddEntitiesStub.Respond(body));
            }
            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase))
            {
                AddEntityCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"id\":\"{Guid.NewGuid()}\"}}", Encoding.UTF8, "application/json")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
        }

        private HttpResponseMessage GetEntities(HttpRequestMessage request)
        {
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "{}";
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(body) ? "{}" : body);
            var list = new List<object>();
            if (doc.RootElement.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
            {
                foreach (var idEl in ids.EnumerateArray())
                {
                    var id = idEl.GetGuid();
                    if (id == _parentFolderId)
                        list.Add(Ent(_parentFolderId, CloudEntityCodes.CloudFolder, "at_fic1_leaf_files_only_test"));
                    else if (id == _keepFileId)
                        list.Add(Ent(_keepFileId, CloudEntityCodes.CloudFile, "keep.txt"));
                    else if (id == _stayFolderId)
                        list.Add(Ent(_stayFolderId, CloudEntityCodes.CloudFolder, "child_user_test_1"));
                    else if (id == _rootFolderId)
                        list.Add(Ent(_rootFolderId, CloudEntityCodes.CloudFolder, "User_Test_1"));
                }
            }
            else if (doc.RootElement.TryGetProperty("parentIds", out var parents)
                     && parents.ValueKind == JsonValueKind.Array
                     && parents.GetArrayLength() > 0
                     && parents[0].GetGuid() == _rootFolderId)
            {
                list.Add(Ent(_parentFolderId, CloudEntityCodes.CloudFolder, "at_fic1_leaf_files_only_test"));
                list.Add(Ent(_keepFileId, CloudEntityCodes.CloudFile, "keep.txt"));
                list.Add(Ent(_stayFolderId, CloudEntityCodes.CloudFolder, "child_user_test_1"));
            }
            else if (doc.RootElement.TryGetProperty("parentIds", out parents)
                     && parents.ValueKind == JsonValueKind.Array
                     && parents.GetArrayLength() > 0
                     && parents[0].GetGuid() == _parentFolderId)
            {
                // hidden CloudFile omitted from parent listing
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
            };
        }

        private static object Ent(Guid id, string code, string name) => new
        {
            id,
            parentIds = Array.Empty<Guid>(),
            code,
            hidden = false,
            values = new[] { new { typeId = CloudEntityCodes.NameTypeId, value = name } }
        };
    }
}

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// AT-NDR1-1/2/6/7/16/17/18: disk-first mapped delete persists sidecar tombstones
/// and Sync must not rematerialize.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMappedNdr1LocalDeleteTests
{
    [Fact]
    public void TombstoneSidecar_SurvivesMetaQuarantine_AndDoesNotGrowItemsJson()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pl-ndr1-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new JsonSyncMetadataStore(dir);
            store.Upsert(new SyncItemMeta
            {
                MappingId = "map",
                RemoteId = Guid.NewGuid(),
                ParentRemoteId = Guid.NewGuid(),
                RelativePath = "keep.txt",
                SizeBytes = 1,
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
            var remoteId = Guid.NewGuid();
            store.Tombstones.PersistDelete("map", "gone_test/folder", remoteId, isFolder: true);
            var itemsPath = Path.Combine(dir, "cloud-sync-metadata.json");
            var itemsJson = File.ReadAllText(itemsPath);
            Assert.DoesNotContain("gone_test/folder", itemsJson, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(Path.Combine(dir, SyncTombstoneStore.FileName)));

            File.WriteAllText(itemsPath, "{not-json");
            var restarted = new JsonSyncMetadataStore(dir);
            restarted.WarmLoad();
            Assert.Empty(restarted.GetAll("map"));
            Assert.True(restarted.Tombstones.Contains("map", "gone_test/folder", remoteId));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* temp */ }
        }
    }

    [Fact]
    public async Task Reconcile_MappedFolderDelete_PersistsTombstone_DoesNotRematerialize()
    {
        var fx = Ndr1Fixture.Create();
        try
        {
            Directory.Delete(fx.FolderFullPath, recursive: true);
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.False(Directory.Exists(fx.FolderFullPath), "AT-NDR1-2: deleted folder must stay gone");
            Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.FolderId);
            Assert.True(fx.Store.Tombstones.Contains(fx.Mapping.Id, fx.FolderRel, fx.FolderId));
            Assert.True(fx.Handler.DeleteEntityCalls >= 1);
            Assert.True(File.Exists(fx.KeepFullPath));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_RestartAfterFileDelete_SeedInventoryDoesNotRematerialize()
    {
        var fx = Ndr1Fixture.Create();
        try
        {
            File.Delete(fx.FileFullPath);
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });
            Assert.False(File.Exists(fx.FileFullPath));

            var restartedStore = new JsonSyncMetadataStore(fx.MetaDir);
            restartedStore.WarmLoad();
            var restarted = new SyncEngine(restartedStore, new CloudApiService(fx.Http));
            await restarted.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.False(File.Exists(fx.FileFullPath), "AT-NDR1-7: restart must not FileBytes-rewrite a recorded file delete");
            Assert.True(restartedStore.Tombstones.Contains(fx.Mapping.Id, fx.FileRel, fx.FileId));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_MappedRename_DoesNotTombstoneOldPath()
    {
        var fx = Ndr1Fixture.Create();
        try
        {
            var dest = Path.Combine(fx.Root, "renamed_test.txt");
            File.Move(fx.FileFullPath, dest);
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(File.Exists(dest));
            Assert.False(File.Exists(fx.FileFullPath));
            Assert.False(fx.Store.Tombstones.Contains(fx.Mapping.Id, fx.FileRel, fx.FileId));
            Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m =>
                m.RemoteId == fx.FileId
                && string.Equals(m.RelativePath, "renamed_test.txt", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(0, fx.Handler.DeleteEntityCalls);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_AgentsShapedFolderDelete_PersistsAndDoesNotRematerialize()
    {
        var fx = Ndr1Fixture.Create(agentsShaped: true);
        try
        {
            Directory.Delete(fx.FolderFullPath, recursive: true);
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.False(Directory.Exists(fx.FolderFullPath), "AT-NDR1-18: Agents/roles disk delete must stay gone");
            Assert.True(fx.Store.Tombstones.Contains(fx.Mapping.Id, fx.FolderRel, fx.FolderId));
            Assert.Equal(SyncTombstoneStore.KindDelete, fx.Store.Tombstones.KindOf(fx.Mapping.Id, fx.FolderRel, fx.FolderId));
            Assert.True(fx.Handler.DeleteEntityCalls >= 1);
        }
        finally
        {
            fx.Dispose();
        }
    }

    private sealed class Ndr1Fixture
    {
        public required string Root { get; init; }
        public required string MetaDir { get; init; }
        public required JsonSyncMetadataStore Store { get; init; }
        public required SyncEngine Engine { get; init; }
        public required SyncMappingInfo Mapping { get; init; }
        public required Ndr1HttpHandler Handler { get; init; }
        public required HttpClient Http { get; init; }
        public required Guid FolderId { get; init; }
        public required Guid FileId { get; init; }
        public required string FolderRel { get; init; }
        public required string FileRel { get; init; }
        public string FolderFullPath => Path.Combine(Root, FolderRel.Replace('/', Path.DirectorySeparatorChar));
        public string FileFullPath => Path.Combine(Root, FileRel.Replace('/', Path.DirectorySeparatorChar));
        public string KeepFullPath => Path.Combine(Root, "keep.txt");

        public static Ndr1Fixture Create(bool agentsShaped = false)
        {
            DeletedLocalMirrorTombstones.ClearForTests();
            var root = Path.Combine(Path.GetTempPath(), "pl-ndr1-" + Guid.NewGuid().ToString("N"));
            var metaDir = Path.Combine(Path.GetTempPath(), "pl-ndr1-meta-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(metaDir);
            var folderRel = agentsShaped
                ? "Agents/roles/wiki-curator/done/ndr1_test_folder"
                : "ndr1_folder_test";
            var fileRel = "ndr1_file_test.txt";
            Directory.CreateDirectory(Path.Combine(root, folderRel.Replace('/', Path.DirectorySeparatorChar)));
            File.WriteAllText(Path.Combine(root, fileRel), "ndr1-file-body");
            File.WriteAllText(Path.Combine(root, "keep.txt"), "keep");

            var mappingId = Guid.NewGuid().ToString("N");
            var cloudFolderId = Guid.NewGuid();
            var folderId = Guid.NewGuid();
            var fileId = Guid.NewGuid();
            var keepId = Guid.NewGuid();
            var store = new JsonSyncMetadataStore(metaDir);
            var chain = new List<(string Path, Guid Id, Guid ParentId)>();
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
                ParentRemoteId = cloudFolderId,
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

            var handler = new Ndr1HttpHandler(cloudFolderId, folderId, fileId, keepId, folderRel, fileRel, chain);
            var http = new HttpClient(handler) { BaseAddress = new Uri("http://ndr1.local/") };
            return new Ndr1Fixture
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

    private sealed class Ndr1HttpHandler : HttpMessageHandler
    {
        private readonly Guid _rootId;
        private readonly Guid _folderId;
        private readonly Guid _fileId;
        private readonly Guid _keepId;
        private readonly string _folderRel;
        private readonly string _fileRel;
        private readonly List<(string Path, Guid Id, Guid ParentId)> _chain;
        public int DeleteEntityCalls { get; private set; }

        public Ndr1HttpHandler(
            Guid rootId,
            Guid folderId,
            Guid fileId,
            Guid keepId,
            string folderRel,
            string fileRel,
            List<(string Path, Guid Id, Guid ParentId)> chain)
        {
            _rootId = rootId;
            _folderId = folderId;
            _fileId = fileId;
            _keepId = keepId;
            _folderRel = folderRel;
            _fileRel = fileRel;
            _chain = chain;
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
                var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "";
                return Task.FromResult(OfflineAddEntitiesStub.Respond(body));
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
            if (id == _folderId)
                list.Add(Folder(_folderId, FolderParentId(), LeafName(_folderRel)));
            else if (id == _fileId)
                list.Add(FileEnt(_fileId, _rootId, _fileRel));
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
                if (_chain.Count == 0)
                    list.Add(Folder(_folderId, _rootId, LeafName(_folderRel)));
                else
                    list.Add(Folder(_chain[0].Id, _rootId, LeafName(_chain[0].Path)));
                list.Add(FileEnt(_fileId, _rootId, _fileRel));
                list.Add(FileEnt(_keepId, _rootId, "keep.txt"));
                return;
            }

            var idx = _chain.FindIndex(c => c.Id == parent);
            if (idx >= 0 && idx + 1 < _chain.Count)
            {
                var next = _chain[idx + 1];
                list.Add(Folder(next.Id, parent, LeafName(next.Path)));
            }
            else if (idx == _chain.Count - 1)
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
}

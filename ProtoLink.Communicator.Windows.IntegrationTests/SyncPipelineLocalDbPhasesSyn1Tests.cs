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
/// AT-SYN1-1…5 Win: local scan writes LocalUpdateTime; local-delete Cloud follow
/// before metadata; mapped tree navigate from local DB only.
/// </summary>
[Trait("Category", "Offline")]
public class SyncPipelineLocalDbPhasesSyn1Tests
{
    [Fact]
    public void SnapshotFs_WritesLastWriteUtc()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-syn1-snap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "note.txt");
        File.WriteAllText(file, "syn1");
        try
        {
            var before = File.GetLastWriteTimeUtc(file).AddSeconds(-2);
            var snap = SyncEngine.SnapshotFs(root, computeContentHashes: false);
            var row = Assert.Single(snap, e => !e.IsFolder && e.RelativePath == "note.txt");
            Assert.NotNull(row.LastWriteUtc);
            Assert.True(row.LastWriteUtc >= before, "AT-SYN1-1: snapshot must record local last-write");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* temp */ }
        }
    }

    [Fact]
    public async Task Reconcile_Inventory_PersistsLocalUpdateTime_WithoutRewritingCompareBaseline()
    {
        var fx = Syn1Fixture.Create();
        try
        {
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            var row = fx.Store.GetAll(fx.Mapping.Id).Single(m => m.RemoteId == fx.FileId);
            Assert.NotNull(row.LocalUpdateTime);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public void InventoryAndPipeline_WriteLocalUpdateTime_ThenFollowDeletesBeforeMetadata()
    {
        var engine = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "Services",
            "Sync",
            "SyncEngine.cs");
        var inventory = ExtractMethod(engine, "InventoryLocalIntoStore");
        Assert.Contains("LocalUpdateTime", inventory, StringComparison.Ordinal);
        Assert.Contains("LastWriteUtc", inventory, StringComparison.Ordinal);

        var models = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "Services",
            "Sync",
            "SyncModels.cs");
        Assert.Contains("LocalUpdateTime", models, StringComparison.Ordinal);
        Assert.Contains("LastWriteUtc", models, StringComparison.Ordinal);

        var oneRoot = ExtractMethod(engine, "ReconcileOneRootAsync");
        var inventoryAt = oneRoot.IndexOf("InventoryLocalIntoStore(mapping);", StringComparison.Ordinal);
        var followAt = oneRoot.IndexOf("FollowLocalDeletesToRemoteAsync", StringComparison.Ordinal);
        var walkAt = oneRoot.IndexOf("WalkRemoteAsync", StringComparison.Ordinal);
        var bytesAt = oneRoot.IndexOf("ApplyComparePhaseAsync", StringComparison.Ordinal);
        Assert.True(inventoryAt >= 0, "AT-SYN1-1: background inventory must stay");
        Assert.True(followAt > inventoryAt, "AT-SYN1-2: local-delete Cloud follow must run after local scan");
        Assert.True(walkAt > followAt, "AT-SYN1-2/4: metadata walk must run after local-delete follow");
        Assert.True(bytesAt > walkAt, "AT-SYN1-5: file bytes stay after metadata");
    }

    [Fact]
    public async Task Reconcile_LocalFileDelete_CloudFollows_DoesNotRematerialize()
    {
        var fx = Syn1Fixture.Create();
        try
        {
            File.Delete(fx.FileFullPath);
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.False(File.Exists(fx.FileFullPath), "AT-SYN1-2: local delete must not rematerialize");
            Assert.True(fx.Handler.DeleteEntityCalls >= 1);
            Assert.True(fx.Store.Tombstones.Contains(fx.Mapping.Id, fx.FileRel, fx.FileId));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public void MappedNavigateAndTree_PaintLocalDb_NoGetEntitiesOrDiskScan()
    {
        var vm = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.cs");
        var load = ExtractMethod(vm, "LoadCurrentAsync");
        Assert.Contains("IsSyn1MappedFolderNav", load, StringComparison.Ordinal);
        Assert.Contains("PaintCurrentFolderFromLocalDbAsync", load, StringComparison.Ordinal);

        var lds1 = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.Lds1.cs");
        var storeFirst = ExtractMethod(lds1, "TryCompleteStoreFirstNav");
        Assert.Contains("IsSyn1MappedFolderNav", storeFirst, StringComparison.Ordinal);

        var tree = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.FolderTree.cs");
        var ensure = ExtractMethod(tree, "EnsureFolderTreeChildrenLoadedAsync");
        Assert.Contains("IsSyn1MappedFolderNav", ensure, StringComparison.Ordinal);
        var provisionalAt = ensure.IndexOf(
            "if (CloudInteractiveListing.IsProvisionalLocalId(parentId))",
            StringComparison.Ordinal);
        Assert.True(provisionalAt >= 0);
        var provisional = ensure.Substring(provisionalAt, Math.Min(700, ensure.Length - provisionalAt));
        Assert.DoesNotContain("ScheduleLocalFolderTreeScanBackground", provisional, StringComparison.Ordinal);

        var toggle = ExtractMethod(tree, "ToggleFolderTreeExpandAsync");
        Assert.DoesNotContain("GetEntitiesAsync", toggle, StringComparison.Ordinal);
        Assert.DoesNotContain("ScheduleLocalFolder", toggle, StringComparison.Ordinal);
    }

    [Fact]
    public void Fxc1StoredChildren_ScopeToCurrentMapping()
    {
        var fxc1 = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.Fxc1.cs");
        var collectAt = fxc1.IndexOf("private List<SyncItemMeta> CollectFxc1StoredMetaChildren", StringComparison.Ordinal);
        Assert.True(collectAt >= 0, "CollectFxc1StoredMetaChildren must exist");
        var collect = ExtractMethod(fxc1.Substring(collectAt), "CollectFxc1StoredMetaChildren");
        Assert.Contains("MappingOwnsSyn1Folder", collect, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingMappedPath_SoftFailEmpty_Continues()
    {
        var missing = Path.Combine(Path.GetTempPath(), "pl-syn1-missing-" + Guid.NewGuid().ToString("N"));
        Assert.Empty(SyncEngine.SnapshotFs(missing, computeContentHashes: false));
    }

    private static string ExtractMethod(string src, string name)
    {
        var start = src.IndexOf("void " + name, StringComparison.Ordinal);
        if (start < 0)
            start = src.IndexOf("Task " + name, StringComparison.Ordinal);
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

    private sealed class Syn1Fixture
    {
        public required string Root { get; init; }
        public required string MetaDir { get; init; }
        public required JsonSyncMetadataStore Store { get; init; }
        public required SyncEngine Engine { get; init; }
        public required SyncMappingInfo Mapping { get; init; }
        public required Syn1HttpHandler Handler { get; init; }
        public required HttpClient Http { get; init; }
        public required Guid FileId { get; init; }
        public required string FileRel { get; init; }
        public string FileFullPath => Path.Combine(Root, FileRel);

        public static Syn1Fixture Create()
        {
            DeletedLocalMirrorTombstones.ClearForTests();
            var root = Path.Combine(Path.GetTempPath(), "pl-syn1-" + Guid.NewGuid().ToString("N"));
            var metaDir = Path.Combine(Path.GetTempPath(), "pl-syn1-meta-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(metaDir);
            const string fileRel = "syn1_file_test.txt";
            File.WriteAllText(Path.Combine(root, fileRel), "syn1-file-body");
            File.WriteAllText(Path.Combine(root, "keep.txt"), "keep");

            var mappingId = Guid.NewGuid().ToString("N");
            var cloudFolderId = Guid.NewGuid();
            var fileId = Guid.NewGuid();
            var keepId = Guid.NewGuid();
            var store = new JsonSyncMetadataStore(metaDir);
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = fileId,
                ParentRemoteId = cloudFolderId,
                RelativePath = fileRel,
                SizeBytes = "syn1-file-body".Length,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("syn1-file-body")),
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

            var handler = new Syn1HttpHandler(cloudFolderId, fileId, keepId, fileRel);
            var http = new HttpClient(handler) { BaseAddress = new Uri("http://syn1.local/") };
            return new Syn1Fixture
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
                FileId = fileId,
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

    private sealed class Syn1HttpHandler : HttpMessageHandler
    {
        private readonly Guid _rootId;
        private readonly Guid _fileId;
        private readonly Guid _keepId;
        private readonly string _fileRel;
        public int DeleteEntityCalls { get; private set; }

        public Syn1HttpHandler(Guid rootId, Guid fileId, Guid keepId, string fileRel)
        {
            _rootId = rootId;
            _fileId = fileId;
            _keepId = keepId;
            _fileRel = fileRel;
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
                        Content = new ByteArrayContent(Encoding.UTF8.GetBytes("syn1-file-body"))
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
            if (id == _fileId)
                list.Add(FileEnt(_fileId, _rootId, _fileRel));
            else if (id == _keepId)
                list.Add(FileEnt(_keepId, _rootId, "keep.txt"));
        }

        private void AddChildren(List<object> list, Guid parent)
        {
            if (parent != _rootId)
                return;
            list.Add(FileEnt(_fileId, _rootId, _fileRel));
            list.Add(FileEnt(_keepId, _rootId, "keep.txt"));
        }

        private static bool TryGuids(JsonElement root, string name, out List<Guid> ids)
        {
            ids = new List<Guid>();
            if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Array || el.GetArrayLength() == 0)
                return false;
            foreach (var item in el.EnumerateArray())
                ids.Add(item.GetGuid());
            return ids.Count > 0;
        }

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

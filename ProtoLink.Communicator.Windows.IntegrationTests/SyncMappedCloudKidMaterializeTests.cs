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
/// Mapped Sync must write Cloud-visible kids onto empty local folders after LastSync,
/// rematerialize when local bytes are gone, and must not DeleteEntity awaiting-local-bytes rows.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMappedCloudKidMaterializeTests
{
    [Fact]
    public async Task Reconcile_MappedEmptyFolder_CloudOnlyKid_MaterializesBoth()
    {
        var fx = CloudKidFixture.Create(kidOnDisk: false, kidInMeta: false);
        try
        {
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(File.Exists(fx.KidFullPath), "ordinary Sync must write the mapped Cloud-only kid to disk");
            Assert.Equal(CloudKidFixture.KidBody, File.ReadAllText(fx.KidFullPath));
            Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.KidId && !m.IsFolder);
            Assert.Equal(0, fx.Handler.DeleteEntityCalls);
            Assert.True(File.Exists(fx.KeepFullPath));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_LocalGone_CloudStillListsKid_DoesNotRematerialize_Ndr1()
    {
        var fx = CloudKidFixture.Create(kidOnDisk: true, kidInMeta: true);
        try
        {
            File.Delete(fx.KidFullPath);
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.False(File.Exists(fx.KidFullPath), "NDR1: previously landed file delete must stay deleted");
            Assert.True(fx.Handler.DeleteEntityCalls >= 1);
            Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.KidId);
            Assert.True(fx.Store.Tombstones.Contains(fx.Mapping.Id, "at_nbp1_note_test/index.html", fx.KidId));
            Assert.True(File.Exists(Path.Combine(fx.MetaDir, "cloud-sync-tombstones.json")));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task AutoPush_MappedEmptyFolder_CloudOnlyKid_MaterializesBoth()
    {
        var fx = CloudKidFixture.Create(kidOnDisk: false, kidInMeta: false);
        try
        {
            await fx.Engine.PushLocalChangesAsync(new[] { fx.Mapping });

            Assert.True(File.Exists(fx.KidFullPath), "AutoPush must write the mapped Cloud-only kid to disk");
            Assert.Equal(CloudKidFixture.KidBody, File.ReadAllText(fx.KidFullPath));
            Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.KidId && !m.IsFolder);
            Assert.Equal(0, fx.Handler.DeleteEntityCalls);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task AutoPush_AwaitingLocalBytes_DoesNotDeleteEntity()
    {
        var fx = CloudKidFixture.Create(kidOnDisk: false, kidInMeta: true, kidPhase: CloudItemSyncStatus.PhaseTransferring);
        try
        {
            await fx.Engine.PushLocalChangesAsync(new[] { fx.Mapping });

            Assert.Equal(0, fx.Handler.DeleteEntityCalls);
            Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.KidId);
            Assert.True(File.Exists(fx.KidFullPath), "awaiting-local-bytes must rematerialize on AutoPush");
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task AutoPush_LocalGone_CloudStillListsKid_DoesNotRematerialize_Ndr1()
    {
        var fx = CloudKidFixture.Create(kidOnDisk: true, kidInMeta: true);
        try
        {
            File.Delete(fx.KidFullPath);
            await fx.Engine.PushLocalChangesAsync(new[] { fx.Mapping });

            Assert.False(File.Exists(fx.KidFullPath), "NDR1: AutoPush must not rematerialize a previously landed file delete");
            Assert.True(fx.Handler.DeleteEntityCalls >= 1);
            Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.KidId);
            Assert.True(fx.Store.Tombstones.Contains(fx.Mapping.Id, "at_nbp1_note_test/index.html", fx.KidId));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_LocalGone_WalkOmitsKid_ByIdVisible_Rematerializes()
    {
        var fx = CloudKidFixture.Create(kidOnDisk: true, kidInMeta: true, omitKidFromParentList: true);
        try
        {
            File.Delete(fx.KidFullPath);
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(File.Exists(fx.KidFullPath), "by-id visible Cloud kid must rematerialize when the parent walk omitted it");
            Assert.Equal(CloudKidFixture.KidBody, File.ReadAllText(fx.KidFullPath));
            Assert.Equal(0, fx.Handler.DeleteEntityCalls);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_WarmValuesLightListing_CloudOnlyKid_MaterializesBoth()
    {
        var fx = CloudKidFixture.Create(kidOnDisk: false, kidInMeta: false, valuesLight: true);
        try
        {
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(fx.Handler.SawIncludeValuesList, "unknown Cloud kid on a warm walk must IncludeValues re-list");
            Assert.True(File.Exists(fx.KidFullPath), "values-light warm listing must still materialize the Cloud-only kid");
            Assert.Equal(0, fx.Handler.DeleteEntityCalls);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_CloudOnlyKid_LastSyncStampsAfterBoth()
    {
        var fx = CloudKidFixture.Create(kidOnDisk: false, kidInMeta: false);
        try
        {
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(File.Exists(fx.KidFullPath), "ordinary Sync must write the mapped Cloud-only kid to disk");
            Assert.NotNull(fx.Store.GetLastSyncUtc(fx.Mapping.Id));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_LargeMapFirst_SmallMapCloudOnlyKid_MaterializesBoth()
    {
        var small = CloudKidFixture.Create(kidOnDisk: false, kidInMeta: false);
        var largeRoot = Path.Combine(Path.GetTempPath(), "pl-kid-large-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(largeRoot);
        var large = new SyncMappingInfo
        {
            Id = Guid.NewGuid().ToString("N"),
            CloudFolderId = Guid.NewGuid(),
            LocalRootPath = largeRoot
        };
        try
        {
            for (var i = 0; i < 501; i++)
            {
                var name = $"bulk-{i:D3}.txt";
                File.WriteAllText(Path.Combine(largeRoot, name), "x");
                small.Store.Upsert(new SyncItemMeta
                {
                    MappingId = large.Id,
                    RemoteId = Guid.NewGuid(),
                    ParentRemoteId = large.CloudFolderId,
                    RelativePath = name,
                    IsFolder = false,
                    SizeBytes = 1,
                    ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("x")),
                    SyncPhase = CloudItemSyncStatus.PhaseSynced
                });
            }

            await small.Engine.ReconcileAllAsync(new[] { large, small.Mapping });

            Assert.True(File.Exists(small.KidFullPath), "small mapped Cloud-only kid must land even when a large sibling walks first");
            Assert.Equal(CloudKidFixture.KidBody, File.ReadAllText(small.KidFullPath));
            Assert.Equal(0, small.Handler.DeleteEntityCalls);
        }
        finally
        {
            small.Dispose();
            try { Directory.Delete(largeRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class CloudKidFixture
    {
        public const string KidBody = "cloud-only-kid-body";
        public required string Root { get; init; }
        public required string MetaDir { get; init; }
        public required JsonSyncMetadataStore Store { get; init; }
        public required SyncEngine Engine { get; init; }
        public required SyncMappingInfo Mapping { get; init; }
        public required CloudKidHttpHandler Handler { get; init; }
        public required HttpClient Http { get; init; }
        public required Guid KidId { get; init; }
        public string KidFullPath => Path.Combine(Root, "at_nbp1_note_test", "index.html");
        public string KeepFullPath => Path.Combine(Root, "keep.txt");

        public static CloudKidFixture Create(
            bool kidOnDisk,
            bool kidInMeta,
            string? kidPhase = null,
            bool valuesLight = false,
            bool omitKidFromParentList = false)
        {
            DeletedLocalMirrorTombstones.ClearForTests();
            var root = Path.Combine(Path.GetTempPath(), "pl-kid-mat-" + Guid.NewGuid().ToString("N"));
            var metaDir = Path.Combine(Path.GetTempPath(), "pl-kid-mat-meta-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(metaDir);
            Directory.CreateDirectory(Path.Combine(root, "at_nbp1_note_test"));
            File.WriteAllText(Path.Combine(root, "keep.txt"), "keep");
            if (kidOnDisk)
                File.WriteAllText(Path.Combine(root, "at_nbp1_note_test", "index.html"), KidBody);

            var mappingId = Guid.NewGuid().ToString("N");
            var cloudFolderId = Guid.NewGuid();
            var keeperFolderId = Guid.NewGuid();
            var kidId = Guid.NewGuid();
            var keepFileId = Guid.NewGuid();
            var store = new JsonSyncMetadataStore(metaDir);
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = keeperFolderId,
                ParentRemoteId = cloudFolderId,
                RelativePath = "at_nbp1_note_test",
                IsFolder = true,
                SizeBytes = 0,
                RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = keepFileId,
                ParentRemoteId = cloudFolderId,
                RelativePath = "keep.txt",
                IsFolder = false,
                SizeBytes = 4,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("keep")),
                RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
            if (kidInMeta)
            {
                store.Upsert(new SyncItemMeta
                {
                    MappingId = mappingId,
                    RemoteId = kidId,
                    ParentRemoteId = keeperFolderId,
                    RelativePath = "at_nbp1_note_test/index.html",
                    IsFolder = false,
                    SizeBytes = KidBody.Length,
                    ContentHash = kidOnDisk ? ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes(KidBody)) : "",
                    RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
                    SyncPhase = kidPhase ?? CloudItemSyncStatus.PhaseSynced
                });
            }

            var handler = new CloudKidHttpHandler(
                cloudFolderId, keeperFolderId, kidId, keepFileId, Encoding.UTF8.GetBytes(KidBody), valuesLight, omitKidFromParentList);
            var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-kid.local/") };
            return new CloudKidFixture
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
                KidId = kidId
            };
        }

        public void Dispose()
        {
            Http.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class CloudKidHttpHandler : HttpMessageHandler
    {
        private readonly Guid _rootFolderId;
        private readonly Guid _keeperFolderId;
        private readonly Guid _kidId;
        private readonly Guid _keepFileId;
        private readonly byte[] _kidBytes;
        private readonly bool _valuesLight;
        private readonly bool _omitKidFromParentList;

        public int DeleteEntityCalls { get; private set; }
        public bool SawIncludeValuesList { get; private set; }

        public CloudKidHttpHandler(
            Guid rootFolderId,
            Guid keeperFolderId,
            Guid kidId,
            Guid keepFileId,
            byte[] kidBytes,
            bool valuesLight,
            bool omitKidFromParentList = false)
        {
            _rootFolderId = rootFolderId;
            _keeperFolderId = keeperFolderId;
            _kidId = kidId;
            _keepFileId = keepFileId;
            _kidBytes = kidBytes;
            _valuesLight = valuesLight;
            _omitKidFromParentList = omitKidFromParentList;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(GetEntities(request));
            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                var idText = path.Split('/').LastOrDefault() ?? "";
                if (!Guid.TryParse(idText, out var id))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                if (id == _kidId)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(_kidBytes)
                    });
                }
                if (id == _keepFileId)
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
            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase))
            {
                var id = Guid.NewGuid();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"id\":\"{id}\"}}", Encoding.UTF8, "application/json")
                });
            }
            if (path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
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
            var includeValues = !doc.RootElement.TryGetProperty("includeValues", out var iv)
                                || iv.ValueKind != JsonValueKind.False;
            if (doc.RootElement.TryGetProperty("IncludeValues", out var iv2) && iv2.ValueKind == JsonValueKind.False)
                includeValues = false;
            if (includeValues) SawIncludeValuesList = true;
            var withValues = includeValues || !_valuesLight;

            var list = new List<object>();
            if (doc.RootElement.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
            {
                foreach (var idEl in ids.EnumerateArray())
                {
                    var id = idEl.GetGuid();
                    if (id == _keeperFolderId)
                        list.Add(EntityJson(_keeperFolderId, CloudEntityCodes.CloudFolder, "at_nbp1_note_test", withValues));
                    else if (id == _kidId)
                        list.Add(EntityJson(_kidId, CloudEntityCodes.CloudFile, "index.html", withValues));
                    else if (id == _keepFileId)
                        list.Add(EntityJson(_keepFileId, CloudEntityCodes.CloudFile, "keep.txt", withValues));
                    else if (id == _rootFolderId)
                        list.Add(EntityJson(_rootFolderId, CloudEntityCodes.CloudFolder, "User_Test_1", withValues));
                }
            }
            else
            {
                Guid? parentId = null;
                if (doc.RootElement.TryGetProperty("parentIds", out var parents)
                    && parents.ValueKind == JsonValueKind.Array
                    && parents.GetArrayLength() > 0)
                    parentId = parents[0].GetGuid();

                if (parentId == _rootFolderId)
                {
                    list.Add(EntityJson(_keeperFolderId, CloudEntityCodes.CloudFolder, "at_nbp1_note_test", withValues));
                    list.Add(EntityJson(_keepFileId, CloudEntityCodes.CloudFile, "keep.txt", withValues));
                }
                else if (parentId == _keeperFolderId && !_omitKidFromParentList)
                    list.Add(EntityJson(_kidId, CloudEntityCodes.CloudFile, "index.html", withValues));
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
            };
        }

        private static object EntityJson(Guid id, string code, string name, bool withValues)
        {
            var typeId = code == CloudEntityCodes.CloudFolder
                ? CloudEntityCodes.TypeCloudFolderId
                : CloudEntityCodes.TypeCloudFileId;
            if (!withValues)
            {
                return new
                {
                    id,
                    code,
                    typeEntityId = typeId,
                    version = 1,
                    creationTime = DateTime.UtcNow,
                    updateTime = DateTime.UtcNow
                };
            }

            return new
            {
                id,
                code,
                typeEntityId = typeId,
                version = 1,
                creationTime = DateTime.UtcNow,
                updateTime = DateTime.UtcNow,
                values = new[]
                {
                    new
                    {
                        id = Guid.NewGuid(),
                        type = "String",
                        value = name,
                        parents = new[] { CloudEntityCodes.NameTypeId }
                    }
                }
            };
        }
    }
}

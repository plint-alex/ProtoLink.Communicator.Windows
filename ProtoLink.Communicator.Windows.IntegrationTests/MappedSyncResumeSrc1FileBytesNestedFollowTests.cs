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
/// SRC1: unfinished FileBytes resume of a large map must start nested FileBytes
/// from the stored cursor, persist LastWrite / item / relativePath, and finish
/// that root before sibling User_Test_1 local or FileBytes.
/// </summary>
[Trait("Category", "Offline")]
public class MappedSyncResumeSrc1FileBytesNestedFollowTests
{
    private static readonly Guid NameTypeId = CloudEntityCodes.NameTypeId;
    private const string Nested = "plru-nested";
    private const string SiblingNest = "at_sps1_parent_test/at_sps1_child_b_test";
    private const string LeftoverTask = "Agents/roles/tester/done/p1-leftover-native";
    private const string NativeRel =
        LeftoverTask + "/live-verify/bin/release/native";

    [Fact]
    public async Task Reconcile_LargeMap_ResumeFileBytes_StartsNestedFileBytesFromStoredCursor()
    {
        var fx = CreateLargeRoot();
        try
        {
            var cursorPath = Path.Combine(fx.MetaDir, MappedSyncResumeCursorStore.FileName);
            new MappedSyncResumeCursorStore(fx.MetaDir).Save(new MappedSyncResumeCursor
            {
                MappingId = fx.Mapping.Id,
                Step = MappedSyncPipelineStep.FileBytes,
                RelativePath = Nested,
                Item = "",
                SettledFolders = new List<string> { "", Nested },
                Complete = false
            });
            var lastWriteBefore = File.GetLastWriteTimeUtc(cursorPath);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var handler = new NestedHandler(fx) { HangAddFile = true };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var sawFileBytes = false;
            var sawEmptyFileBytes = false;
            var sawNestedFileBytes = false;
            var cursorFollowedNested = false;
            var engine = new SyncEngine(fx.Store, new CloudApiService(http))
            {
                FileBytesEnabled = true,
                OnLiveStatus = status =>
                {
                    if (!string.Equals(status.FolderName, fx.Mapping.CloudFolderName, StringComparison.Ordinal))
                        return;
                    if (status.Step != MappedSyncPipelineStep.FileBytes)
                        return;
                    sawFileBytes = true;
                    var rel = status.RelativePath ?? "";
                    if (string.IsNullOrEmpty(rel))
                    {
                        sawEmptyFileBytes = true;
                        return;
                    }

                    if (!rel.Equals(Nested, StringComparison.OrdinalIgnoreCase)
                        && !rel.StartsWith(Nested + "/", StringComparison.OrdinalIgnoreCase))
                        return;

                    sawNestedFileBytes = true;
                    var live = new MappedSyncResumeCursorStore(fx.MetaDir).TryGetUnsettled(fx.Mapping.Id);
                    var lastWrite = File.GetLastWriteTimeUtc(cursorPath);
                    cursorFollowedNested = live != null
                        && lastWrite > lastWriteBefore
                        && string.Equals(live.RelativePath, rel, StringComparison.OrdinalIgnoreCase)
                        && ItemStaysUnder(live.Item, rel);
                    cts.Cancel();
                }
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => engine.ReconcileAllAsync(new[] { fx.Mapping }, cts.Token));

            Assert.True(sawFileBytes, "unfinished FileBytes resume must reach FileBytes after MSC3 inventory");
            Assert.False(
                sawEmptyFileBytes,
                "FileBytes resume must not paint a root FileBytes line with no nested relativePath");
            Assert.True(
                sawNestedFileBytes,
                "FileBytes resume must start nested FileBytes from the stored cursor relativePath");
            Assert.True(
                cursorFollowedNested,
                "while nested FileBytes moves, that root’s cursor LastWrite / item / relativePath must follow");
            Assert.Null(fx.Store.GetLastSyncUtc(fx.Mapping.Id));
            var cursor = new MappedSyncResumeCursorStore(fx.MetaDir).TryGetUnsettled(fx.Mapping.Id);
            Assert.NotNull(cursor);
            Assert.False(cursor!.Complete);
            Assert.Equal(MappedSyncPipelineStep.FileBytes, cursor.Step);
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_LargeMap_ResumeFileBytes_FinishesUnfinishedBeforeSiblingListedFirst()
    {
        var large = CreateLargeRoot();
        var small = CreateSiblingRoot(large.Store);
        try
        {
            new MappedSyncResumeCursorStore(large.MetaDir).Save(new MappedSyncResumeCursor
            {
                MappingId = large.Mapping.Id,
                Step = MappedSyncPipelineStep.FileBytes,
                RelativePath = Nested,
                Item = "",
                SettledFolders = new List<string> { "", Nested },
                Complete = false
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var handler = new NestedHandler(large) { HangAddFile = true };
            handler.SeedSibling(small);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var sawLargeNestedFileBytes = false;
            var sawSiblingBeforeLargeNested = false;
            var engine = new SyncEngine(large.Store, new CloudApiService(http))
            {
                FileBytesEnabled = true,
                OnLiveStatus = status =>
                {
                    var folder = status.FolderName ?? "";
                    if (!sawLargeNestedFileBytes
                        && string.Equals(folder, small.Mapping.CloudFolderName, StringComparison.Ordinal))
                    {
                        sawSiblingBeforeLargeNested = true;
                    }

                    if (status.Step != MappedSyncPipelineStep.FileBytes
                        || !string.Equals(folder, large.Mapping.CloudFolderName, StringComparison.Ordinal))
                        return;
                    var rel = status.RelativePath ?? "";
                    if (string.IsNullOrEmpty(rel))
                        return;
                    sawLargeNestedFileBytes = true;
                    cts.Cancel();
                }
            };

            try
            {
                await engine.ReconcileAllAsync(
                    new[] { small.Mapping, large.Mapping },
                    cts.Token);
            }
            catch (OperationCanceledException)
            {
                // leftover native AddFile may hang after nested FileBytes starts
            }

            Assert.True(
                sawLargeNestedFileBytes,
                "FileBytes resume must start nested FileBytes even when User_Test_1 is listed first");
            Assert.False(
                sawSiblingBeforeLargeNested,
                "sibling User_Test_1 local / FileBytes must not run while unfinished Protolink.ru FileBytes stays unsettled");
            Assert.Null(large.Store.GetLastSyncUtc(large.Mapping.Id));
            var cursor = new MappedSyncResumeCursorStore(large.MetaDir).TryGetUnsettled(large.Mapping.Id);
            Assert.NotNull(cursor);
            Assert.False(cursor!.Complete);
            Assert.Equal(MappedSyncPipelineStep.FileBytes, cursor.Step);
        }
        finally
        {
            small.Cleanup();
            large.Cleanup();
        }
    }

    [Fact]
    public void Source_FileBytesResume_OrdersUnfinishedFirstAndPaintsNestedPath()
    {
        var engine = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.cs"));
        Assert.Contains("OrderMappingsUnfinishedFirst", engine);
        Assert.Contains("ShouldDeferSiblingWhileFileBytesUnfinished", engine);
        var oneRootAt = engine.IndexOf("private async Task ReconcileOneRootAsync", StringComparison.Ordinal);
        Assert.True(oneRootAt >= 0, "ReconcileOneRootAsync must exist");
        var nextAt = engine.IndexOf("private void InventoryLocalIntoStore", oneRootAt, StringComparison.Ordinal);
        var body = engine.Substring(oneRootAt, nextAt - oneRootAt);
        Assert.Contains("ResumeSkipsCloudWalk()", body);
        var fileBytesAt = body.IndexOf("MappedSyncPipelineStep.FileBytes", StringComparison.Ordinal);
        Assert.True(fileBytesAt >= 0);
        var afterFileBytes = body.Substring(fileBytesAt);
        var paintAt = afterFileBytes.IndexOf("EmitWalkFolder", StringComparison.Ordinal);
        var catchUpAt = afterFileBytes.IndexOf("CatchUpLargeMapLeftoverAndQueueMovesAsync", StringComparison.Ordinal);
        var compareAt = afterFileBytes.IndexOf("ApplyComparePhaseAsync", StringComparison.Ordinal);
        Assert.True(paintAt >= 0, "FileBytes resume must paint the stored nested relativePath");
        Assert.True(
            compareAt > paintAt,
            "nested FileBytes compare must start after the stored nested path is painted");
        Assert.True(
            catchUpAt >= 0 && compareAt > catchUpAt && catchUpAt > paintAt,
            "FileBytes resume must paint nested path before leftover catch-up, then compare");
    }

    private static bool ItemStaysUnder(string? item, string relativePath)
    {
        if (string.IsNullOrEmpty(item))
            return true;
        if (string.IsNullOrEmpty(relativePath))
            return true;
        return item.Equals(relativePath, StringComparison.OrdinalIgnoreCase)
               || item.StartsWith(relativePath + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new FileNotFoundException(string.Join("/", parts));
    }

    private static RootFx CreateLargeRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-src1-fb-nest-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-src1-fb-nest-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        Directory.CreateDirectory(Path.Combine(root, Nested));
        File.WriteAllText(Path.Combine(root, Nested, "leaf.txt"), "leaf-plru");
        File.WriteAllText(Path.Combine(root, Nested, "later.txt"), "later-plru");
        var nativeDir = Path.Combine(root, NativeRel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(nativeDir);
        File.WriteAllBytes(Path.Combine(nativeDir, "webview2loader.dll"), new byte[] { 1, 2, 3, 4 });

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var nestedFolderId = Guid.NewGuid();
        var nestedFileId = Guid.NewGuid();
        var laterFileId = Guid.NewGuid();
        var store = new JsonSyncMetadataStore(metaDir);
        var leftoverParent = cloudFolderId;
        foreach (var folder in new[]
                 {
                     "Agents",
                     "Agents/roles",
                     "Agents/roles/tester",
                     "Agents/roles/tester/done",
                     LeftoverTask
                 })
        {
            var id = Guid.NewGuid();
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = id,
                ParentRemoteId = leftoverParent,
                RelativePath = folder,
                IsFolder = true,
                SizeBytes = 0,
                RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
            leftoverParent = id;
        }

        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = nestedFolderId,
            ParentRemoteId = cloudFolderId,
            RelativePath = Nested,
            IsFolder = true,
            SizeBytes = 0,
            RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
            SyncPhase = CloudItemSyncStatus.PhaseSynced
        });
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = nestedFileId,
            ParentRemoteId = nestedFolderId,
            RelativePath = Nested + "/leaf.txt",
            IsFolder = false,
            SizeBytes = 9,
            ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("leaf-plru")),
            RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
            SyncPhase = CloudItemSyncStatus.PhaseSynced
        });
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = laterFileId,
            ParentRemoteId = nestedFolderId,
            RelativePath = Nested + "/later.txt",
            IsFolder = false,
            SizeBytes = 10,
            ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("later-plru")),
            RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
            SyncPhase = CloudItemSyncStatus.PhaseSynced
        });

        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            var id = Guid.NewGuid();
            File.WriteAllText(Path.Combine(root, name), "x");
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = id,
                ParentRemoteId = cloudFolderId,
                RelativePath = name,
                IsFolder = false,
                SizeBytes = 1,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("x")),
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
        }

        return new RootFx(
            root,
            metaDir,
            store,
            new SyncMappingInfo
            {
                Id = mappingId,
                CloudFolderId = cloudFolderId,
                LocalRootPath = root,
                CloudFolderName = "plru-resume"
            });
    }

    private static SiblingFx CreateSiblingRoot(JsonSyncMetadataStore store)
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-src1-fb-ut1n-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, SiblingNest.Replace('/', Path.DirectorySeparatorChar)));
        File.WriteAllText(
            Path.Combine(root, SiblingNest.Replace('/', Path.DirectorySeparatorChar), "leaf.txt"),
            "ut1-leaf");

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = parentId,
            ParentRemoteId = cloudFolderId,
            RelativePath = "at_sps1_parent_test",
            IsFolder = true,
            SizeBytes = 0,
            RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
            SyncPhase = CloudItemSyncStatus.PhaseSynced
        });
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = childId,
            ParentRemoteId = parentId,
            RelativePath = SiblingNest,
            IsFolder = true,
            SizeBytes = 0,
            RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
            SyncPhase = CloudItemSyncStatus.PhaseSynced
        });
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = fileId,
            ParentRemoteId = childId,
            RelativePath = SiblingNest + "/leaf.txt",
            IsFolder = false,
            SizeBytes = 8,
            ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("ut1-leaf")),
            RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
            SyncPhase = CloudItemSyncStatus.PhaseSynced
        });

        return new SiblingFx(
            root,
            store,
            new SyncMappingInfo
            {
                Id = mappingId,
                CloudFolderId = cloudFolderId,
                LocalRootPath = root,
                CloudFolderName = "User_Test_1"
            });
    }

    private sealed class RootFx
    {
        public RootFx(string root, string metaDir, JsonSyncMetadataStore store, SyncMappingInfo mapping)
        {
            Root = root;
            MetaDir = metaDir;
            Store = store;
            Mapping = mapping;
        }

        public string Root { get; }
        public string MetaDir { get; }
        public JsonSyncMetadataStore Store { get; }
        public SyncMappingInfo Mapping { get; }

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class SiblingFx
    {
        public SiblingFx(string root, JsonSyncMetadataStore store, SyncMappingInfo mapping)
        {
            Root = root;
            Store = store;
            Mapping = mapping;
        }

        public string Root { get; }
        public JsonSyncMetadataStore Store { get; }
        public SyncMappingInfo Mapping { get; }

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class NestedHandler : HttpMessageHandler
    {
        private readonly RootFx _fx;
        private SiblingFx? _sibling;

        public NestedHandler(RootFx fx) => _fx = fx;

        public bool HangAddFile { get; init; }

        public void SeedSibling(SiblingFx sibling) => _sibling = sibling;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content == null
                    ? "{}"
                    : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(body) ? "{}" : body);
                Guid? parentId = null;
                if (doc.RootElement.TryGetProperty("parentIds", out var parents)
                    && parents.ValueKind == JsonValueKind.Array
                    && parents.GetArrayLength() > 0)
                    parentId = parents[0].GetGuid();
                return Page(ListChildren(parentId));
            }

            if (path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                if (HangAddFile)
                {
                    var raw = request.Content == null
                        ? ""
                        : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    if (raw.IndexOf("webview2loader.dll", StringComparison.OrdinalIgnoreCase) >= 0
                        || raw.IndexOf("/bin/", StringComparison.OrdinalIgnoreCase) >= 0)
                        await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                }

                return Ok();
            }

            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("x"))
                };
            }

            if (OfflineAddEntitiesStub.IsAddEntitiesPath(path))
            {
                var body = request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return OfflineAddEntitiesStub.Respond(body);
            }

            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase))
            {
                var id = Guid.NewGuid();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"id\":\"{id}\"}}", Encoding.UTF8, "application/json")
                };
            }

            return Ok();
        }

        private List<object> ListChildren(Guid? parentId)
        {
            var list = new List<object>();
            if (parentId == _fx.Mapping.CloudFolderId)
            {
                list.Add(EntityJson(
                    _fx.Store.GetAll(_fx.Mapping.Id).First(m => m.RelativePath == Nested).RemoteId,
                    CloudEntityCodes.CloudFolder,
                    Nested));
                return list;
            }

            if (_sibling != null && parentId == _sibling.Mapping.CloudFolderId)
            {
                list.Add(EntityJson(
                    _sibling.Store.GetAll(_sibling.Mapping.Id)
                        .First(m => m.RelativePath == "at_sps1_parent_test").RemoteId,
                    CloudEntityCodes.CloudFolder,
                    "at_sps1_parent_test"));
            }

            return list;
        }

        private static HttpResponseMessage Page(List<object> list) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
        };

        private static HttpResponseMessage Ok() => new(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };

        private static object EntityJson(Guid id, string code, string name) => new
        {
            id,
            code,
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
                    parents = new[] { NameTypeId }
                }
            }
        };
    }
}

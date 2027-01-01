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
/// SRC1: unfinished FileBytes resume of a large map must reach FileBytes after
/// MSC3 inventory. Leftover native local inventory must not stall before FileBytes.
/// </summary>
[Trait("Category", "Offline")]
public class MappedSyncResumeSrc1FileBytesResumeTests
{
    private static readonly Guid NameTypeId = CloudEntityCodes.NameTypeId;
    private const string Nested = "plru-nested";
    private const string StoredItem = "plru-nested/leaf.txt";
    private const string LeftoverTask = "Agents/roles/tester/done/p1-leftover-native";
    private const string NativeRel =
        LeftoverTask + "/live-verify/bin/release/native";
    private const string LeftoverEvidenceRel =
        LeftoverTask + "/evidence/win-qs.png";

    [Fact]
    public async Task Reconcile_LargeMap_ResumeFileBytes_ReachesFileBytesWhenLeftoverNativeUploadHangs()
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
                Item = StoredItem,
                SettledFolders = new List<string> { "", Nested },
                Complete = false
            });
            var lastWriteBefore = File.GetLastWriteTimeUtc(cursorPath);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var handler = new ResumeFileBytesHandler(fx) { HangAddFile = true };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var sawLocalInventory = false;
            var sawLeftoverNativeLocal = false;
            var sawFileBytes = false;
            var cursorFollowedWalk = false;
            DateTime? lastWriteAtFileBytes = null;
            string? itemAtFileBytes = null;
            var engine = new SyncEngine(fx.Store, new CloudApiService(http))
            {
                FileBytesEnabled = true,
                OnLiveStatus = status =>
                {
                    if (!string.Equals(status.FolderName, fx.Mapping.CloudFolderName, StringComparison.Ordinal))
                        return;
                    var rel = status.RelativePath ?? "";
                    if (status.Step == MappedSyncPipelineStep.LocalStore)
                    {
                        sawLocalInventory = true;
                        if (rel.IndexOf("/bin/", StringComparison.OrdinalIgnoreCase) >= 0
                            || rel.IndexOf("/obj/", StringComparison.OrdinalIgnoreCase) >= 0)
                            sawLeftoverNativeLocal = true;
                    }

                    if (status.Step != MappedSyncPipelineStep.FileBytes)
                        return;
                    sawFileBytes = true;
                    lastWriteAtFileBytes = File.GetLastWriteTimeUtc(cursorPath);
                    var live = new MappedSyncResumeCursorStore(fx.MetaDir).TryGetUnsettled(fx.Mapping.Id);
                    if (live == null)
                        return;
                    itemAtFileBytes = live.Item;
                    if (string.IsNullOrEmpty(rel)
                        || string.Equals(rel, Nested, StringComparison.OrdinalIgnoreCase))
                        return;
                    cursorFollowedWalk = lastWriteAtFileBytes > lastWriteBefore
                        && string.Equals(live.RelativePath, rel, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrEmpty(live.Item)
                            || live.Item.Equals(rel, StringComparison.OrdinalIgnoreCase)
                            || live.Item.StartsWith(rel + "/", StringComparison.OrdinalIgnoreCase))
                        && !string.Equals(live.Item, StoredItem, StringComparison.OrdinalIgnoreCase);
                    cts.Cancel();
                }
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => engine.ReconcileAllAsync(new[] { fx.Mapping }, cts.Token));

            Assert.True(sawLocalInventory, "MSC3 resume inventory must emit local");
            Assert.False(
                sawLeftoverNativeLocal,
                "leftover native local inventory must not stall FileBytes resume");
            Assert.True(sawFileBytes, "unfinished FileBytes resume must reach FileBytes after MSC3 inventory");
            Assert.True(
                cursorFollowedWalk,
                "while FileBytes walk moves, cursor LastWrite / item must follow");
            Assert.NotNull(lastWriteAtFileBytes);
            Assert.True(
                lastWriteAtFileBytes > lastWriteBefore,
                "cursor LastWrite must follow the FileBytes walk");
            Assert.False(
                string.Equals(itemAtFileBytes, StoredItem, StringComparison.OrdinalIgnoreCase)
                && !cursorFollowedWalk,
                "FileBytes resume must not leave the stored item frozen while FileBytes moves");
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
    public void Source_FileBytesResume_ReachesFileBytesAfterInventory()
    {
        var engine = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.cs"));
        var oneRootAt = engine.IndexOf("private async Task ReconcileOneRootAsync", StringComparison.Ordinal);
        Assert.True(oneRootAt >= 0, "ReconcileOneRootAsync must exist");
        var nextAt = engine.IndexOf("private void InventoryLocalIntoStore", oneRootAt, StringComparison.Ordinal);
        Assert.True(nextAt > oneRootAt);
        var body = engine.Substring(oneRootAt, nextAt - oneRootAt);
        Assert.Contains("InventoryLocalIntoStore(mapping);", body);
        Assert.Contains("ResumeSkipsLocalInventory", body);
        Assert.Contains("ResumeSkipsCloudWalk", body);
        var leftoverAt = body.IndexOf("BindUnboundMappedQueueLeftoversAsync", StringComparison.Ordinal);
        var walkAt = body.IndexOf("WalkRemoteAsync", StringComparison.Ordinal);
        var fileBytesAt = body.IndexOf("MappedSyncPipelineStep.FileBytes", StringComparison.Ordinal);
        Assert.True(leftoverAt >= 0 && walkAt > leftoverAt,
            "large-map leftover queue-task bind stays before WalkRemote");
        Assert.True(fileBytesAt > walkAt, "FileBytes follows the Cloud walk on from-start / CloudMeta resume");
        Assert.Contains("deferBuildOutputUpload: true", body);
        Assert.Contains("!ResumeSkipsCloudWalk()", body);
        Assert.Contains("ResumeSkipsCloudWalk()", body);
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
        var root = Path.Combine(Path.GetTempPath(), "pl-src1-fb-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-src1-fb-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        Directory.CreateDirectory(Path.Combine(root, Nested));
        File.WriteAllText(Path.Combine(root, Nested, "leaf.txt"), "leaf-plru");
        File.WriteAllText(Path.Combine(root, Nested, "later.txt"), "later-plru");
        var nativeDir = Path.Combine(root, NativeRel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(nativeDir);
        File.WriteAllBytes(Path.Combine(nativeDir, "webview2loader.dll"), new byte[] { 1, 2, 3, 4 });
        var evidenceDir = Path.Combine(root, Path.GetDirectoryName(LeftoverEvidenceRel)!.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(evidenceDir);
        File.WriteAllBytes(Path.Combine(root, LeftoverEvidenceRel.Replace('/', Path.DirectorySeparatorChar)), new byte[] { 9, 8, 7 });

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
                     LeftoverTask,
                     LeftoverTask + "/evidence"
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
            RelativePath = StoredItem,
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
            },
            nestedFolderId,
            nestedFileId);
    }

    private sealed class RootFx
    {
        public RootFx(
            string root,
            string metaDir,
            JsonSyncMetadataStore store,
            SyncMappingInfo mapping,
            Guid nestedFolderId,
            Guid nestedFileId)
        {
            Root = root;
            MetaDir = metaDir;
            Store = store;
            Mapping = mapping;
            NestedFolderId = nestedFolderId;
            NestedFileId = nestedFileId;
        }

        public string Root { get; }
        public string MetaDir { get; }
        public JsonSyncMetadataStore Store { get; }
        public SyncMappingInfo Mapping { get; }
        public Guid NestedFolderId { get; }
        public Guid NestedFileId { get; }

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class ResumeFileBytesHandler : HttpMessageHandler
    {
        private readonly RootFx _fx;

        public ResumeFileBytesHandler(RootFx fx) => _fx = fx;

        public bool HangAddFile { get; init; }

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
                list.Add(EntityJson(_fx.NestedFolderId, CloudEntityCodes.CloudFolder, Nested));
                return list;
            }

            if (parentId == _fx.NestedFolderId)
            {
                list.Add(EntityJson(_fx.NestedFileId, CloudEntityCodes.CloudFile, "leaf.txt"));
                return list;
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

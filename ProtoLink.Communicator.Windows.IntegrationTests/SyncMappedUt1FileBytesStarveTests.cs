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
/// MSC3: disposable User_Test_1 Agents-shaped fixture files must upload while
/// Protolink.ru leftover FileBytes is unfinished. SRC1 nested-follow stays.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMappedUt1FileBytesStarveTests
{
    private static readonly Guid NameTypeId = CloudEntityCodes.NameTypeId;
    private const string Nested = "plru-nested";
    private const string StoredItem = Nested + "/leaf.txt";
    private const string NativeRel =
        "Agents/roles/tester/done/P1-leftover-native/live-verify/bin/release/native";
    private const string Ut1Nest = "at-msc3-agents-test";
    private const string Ut1Index = Ut1Nest + "/Agents/roles/analyst/todo/P0-msc3-test/index.html";
    private const string Ut1Inbox = Ut1Nest + "/Agents/inbox/todo/P0-msc3-test/index.html";

    [Fact]
    public async Task Reconcile_LargeMap_FileBytes_UploadsSiblingUt1FixtureWhileFileBytesUnfinished()
    {
        var plru = CreateLargeRoot();
        var ut1 = CreateSiblingUt1Root(plru.Store);
        try
        {
            new MappedSyncResumeCursorStore(plru.MetaDir).Save(new MappedSyncResumeCursor
            {
                MappingId = plru.Mapping.Id,
                Step = MappedSyncPipelineStep.FileBytes,
                RelativePath = Nested,
                Item = StoredItem,
                SettledFolders = new List<string> { "", Nested },
                Complete = false
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var handler = new StarveHandler { HangNativeAddFile = true, HangGetFile = true };
            handler.SeedLarge(plru);
            handler.SeedUt1(ut1);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var sawFileBytes = false;
            var siblingBound = false;
            var engine = new SyncEngine(plru.Store, new CloudApiService(http))
            {
                FileBytesEnabled = true,
                OnLiveStatus = status =>
                {
                    if (status.Step == MappedSyncPipelineStep.FileBytes
                        && string.Equals(status.FolderName, plru.Mapping.CloudFolderName, StringComparison.Ordinal))
                        sawFileBytes = true;

                    if (!sawFileBytes)
                        return;

                    siblingBound = RemoteIdOrEmpty(plru.Store, ut1.Mapping.Id, Ut1Index) != Guid.Empty
                        && RemoteIdOrEmpty(plru.Store, ut1.Mapping.Id, Ut1Inbox) != Guid.Empty;
                    if (siblingBound)
                        cts.Cancel();
                }
            };

            try
            {
                await engine.ReconcileAllAsync(new[] { ut1.Mapping, plru.Mapping }, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Sibling fixture must upload while leftover native FileBytes may still hang.
            }

            Assert.True(sawFileBytes, "FileBytes resume must start nested FileBytes before sibling first-upload");
            Assert.True(
                siblingBound,
                "disposable UT1 fixture files must upload with real RemoteIds while PLRU leftover FileBytes is unfinished");
            Assert.NotEqual(Guid.Empty, RemoteIdOrEmpty(plru.Store, ut1.Mapping.Id, Ut1Index));
            Assert.NotEqual(Guid.Empty, RemoteIdOrEmpty(plru.Store, ut1.Mapping.Id, Ut1Inbox));
            Assert.Null(plru.Store.GetLastSyncUtc(plru.Mapping.Id));
            var cursor = new MappedSyncResumeCursorStore(plru.MetaDir).TryGetUnsettled(plru.Mapping.Id);
            Assert.NotNull(cursor);
            Assert.False(cursor!.Complete);
            Assert.Equal(MappedSyncPipelineStep.FileBytes, cursor.Step);
        }
        finally
        {
            ut1.Cleanup();
            plru.Cleanup();
        }
    }

    [Fact]
    public async Task AutoPush_FileBytesUnfinished_UploadsSiblingUt1Fixture()
    {
        var plru = CreateLargeRoot();
        var ut1 = CreateSiblingUt1Root(plru.Store);
        try
        {
            new MappedSyncResumeCursorStore(plru.MetaDir).Save(new MappedSyncResumeCursor
            {
                MappingId = plru.Mapping.Id,
                Step = MappedSyncPipelineStep.FileBytes,
                RelativePath = Nested,
                Item = StoredItem,
                SettledFolders = new List<string> { "", Nested },
                Complete = false
            });

            var handler = new StarveHandler();
            handler.SeedLarge(plru);
            handler.SeedUt1(ut1);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(plru.Store, new CloudApiService(http))
            {
                FileBytesEnabled = true
            };

            await engine.PushLocalChangesAsync(new[] { ut1.Mapping, plru.Mapping });

            Assert.NotEqual(
                Guid.Empty,
                RemoteIdOrEmpty(plru.Store, ut1.Mapping.Id, Ut1Index));
            Assert.NotEqual(
                Guid.Empty,
                RemoteIdOrEmpty(plru.Store, ut1.Mapping.Id, Ut1Inbox));
        }
        finally
        {
            ut1.Cleanup();
            plru.Cleanup();
        }
    }

    [Fact]
    public void Source_FileBytesCatchUp_DoesNotStarveSiblingUt1FirstUpload()
    {
        var catchUp = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.FileBytesCatchUp.cs"));
        Assert.DoesNotContain("ShouldDeferSiblingWhileFileBytesUnfinished", catchUp);
        Assert.Contains("ApplyLocalUntilSettledAsync", catchUp);

        var engine = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.cs"));
        var autoPushAt = engine.IndexOf("private async Task<int> PushLocalChangesBatchedAsync", StringComparison.Ordinal);
        Assert.True(autoPushAt >= 0, "PushLocalChangesBatchedAsync must exist");
        var autoPushNext = engine.IndexOf("internal static TimeSpan RemoteDownloadBudget", autoPushAt, StringComparison.Ordinal);
        Assert.True(autoPushNext > autoPushAt);
        var autoPush = engine.Substring(autoPushAt, autoPushNext - autoPushAt);
        Assert.DoesNotContain("ShouldDeferSiblingWhileFileBytesUnfinished", autoPush);
        Assert.Contains("OrderMappingsUnfinishedFirst", autoPush);

        Assert.Contains("ShouldDeferSiblingWhileFileBytesUnfinished", engine);
    }

    private static LargeFx CreateLargeRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-ut1-starve-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-msc3-ut1-starve-meta-" + Guid.NewGuid().ToString("N"));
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
        store.Upsert(Folder(mappingId, cloudFolderId, nestedFolderId, Nested));
        store.Upsert(FileMeta(mappingId, nestedFolderId, nestedFileId, StoredItem, "leaf-plru"));
        store.Upsert(FileMeta(mappingId, nestedFolderId, laterFileId, Nested + "/later.txt", "later-plru"));

        var leftoverParent = cloudFolderId;
        foreach (var folder in new[]
                 {
                     "Agents",
                     "Agents/roles",
                     "Agents/roles/tester",
                     "Agents/roles/tester/done",
                     "Agents/roles/tester/done/P1-leftover-native"
                 })
        {
            var id = Guid.NewGuid();
            store.Upsert(Folder(mappingId, leftoverParent, id, folder));
            leftoverParent = id;
        }

        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            var id = Guid.NewGuid();
            File.WriteAllText(Path.Combine(root, name), "x");
            store.Upsert(FileMeta(mappingId, cloudFolderId, id, name, "x"));
        }

        return new LargeFx(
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
            nestedFileId,
            laterFileId);
    }

    private static Ut1Fx CreateSiblingUt1Root(JsonSyncMetadataStore store)
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-ut1-starve-sib-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        WriteRel(root, Ut1Index, "msc3-roles");
        WriteRel(root, Ut1Inbox, "msc3-inbox");

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var agentsId = Guid.NewGuid();
        var keepId = Guid.NewGuid();
        store.Upsert(Folder(mappingId, cloudFolderId, agentsId, "keep"));
        File.WriteAllText(Path.Combine(root, "keep.txt"), "keep-ut1");
        store.Upsert(FileMeta(mappingId, cloudFolderId, keepId, "keep.txt", "keep-ut1"));
        store.Upsert(FileMeta(mappingId, cloudFolderId, Guid.NewGuid(), "keep-b.txt", "keep-b"));
        File.WriteAllText(Path.Combine(root, "keep-b.txt"), "keep-b");
        store.Upsert(FileMeta(mappingId, cloudFolderId, Guid.NewGuid(), "keep-c.txt", "keep-c"));
        File.WriteAllText(Path.Combine(root, "keep-c.txt"), "keep-c");

        return new Ut1Fx(
            root,
            store,
            new SyncMappingInfo
            {
                Id = mappingId,
                CloudFolderId = cloudFolderId,
                LocalRootPath = root,
                CloudFolderName = "User_Test_1"
            },
            keepId);
    }

    private static void WriteRel(string root, string relative, string body)
    {
        var full = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, body);
    }

    private static SyncItemMeta Folder(string mappingId, Guid parent, Guid id, string path) => new()
    {
        MappingId = mappingId,
        RemoteId = id,
        ParentRemoteId = parent,
        RelativePath = path,
        IsFolder = true,
        SizeBytes = 0,
        RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
        SyncPhase = CloudItemSyncStatus.PhaseSynced
    };

    private static SyncItemMeta FileMeta(
        string mappingId, Guid parent, Guid id, string path, string body) => new()
    {
        MappingId = mappingId,
        RemoteId = id,
        ParentRemoteId = parent,
        RelativePath = path,
        IsFolder = false,
        SizeBytes = Encoding.UTF8.GetByteCount(body),
        ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes(body)),
        RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
        SyncPhase = CloudItemSyncStatus.PhaseSynced
    };

    private static Guid RemoteIdOrEmpty(JsonSyncMetadataStore store, string mappingId, string relativePath)
    {
        var want = SyncPathUtil.Normalize(relativePath);
        var row = store.GetAll(mappingId)
            .FirstOrDefault(m => SyncPathUtil.Normalize(m.RelativePath) == want);
        return row?.RemoteId ?? Guid.Empty;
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

    private sealed class LargeFx
    {
        public LargeFx(
            string root,
            string metaDir,
            JsonSyncMetadataStore store,
            SyncMappingInfo mapping,
            Guid nestedFolderId,
            Guid nestedFileId,
            Guid laterFileId)
        {
            Root = root;
            MetaDir = metaDir;
            Store = store;
            Mapping = mapping;
            NestedFolderId = nestedFolderId;
            NestedFileId = nestedFileId;
            LaterFileId = laterFileId;
        }

        public string Root { get; }
        public string MetaDir { get; }
        public JsonSyncMetadataStore Store { get; }
        public SyncMappingInfo Mapping { get; }
        public Guid NestedFolderId { get; }
        public Guid NestedFileId { get; }
        public Guid LaterFileId { get; }

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class Ut1Fx
    {
        public Ut1Fx(string root, JsonSyncMetadataStore store, SyncMappingInfo mapping, Guid keepId)
        {
            Root = root;
            Store = store;
            Mapping = mapping;
            KeepId = keepId;
        }

        public string Root { get; }
        public JsonSyncMetadataStore Store { get; }
        public SyncMappingInfo Mapping { get; }
        public Guid KeepId { get; }

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class StarveHandler : HttpMessageHandler
    {
        private readonly Dictionary<Guid, List<(Guid Id, Guid Type, string Code)>> _kids = new();
        private string _lastAddFileBody = "";

        public bool HangNativeAddFile { get; init; }
        public bool HangGetFile { get; init; }

        public void SeedLarge(LargeFx fx)
        {
            foreach (var row in fx.Store.GetAll(fx.Mapping.Id))
            {
                if (row.RemoteId == Guid.Empty)
                    continue;
                Seed(
                    row.ParentRemoteId,
                    row.RemoteId,
                    row.IsFolder ? CloudEntityCodes.TypeCloudFolderId : CloudEntityCodes.TypeCloudFileId,
                    SyncPathUtil.NameOf(row.RelativePath));
            }
        }

        public void SeedUt1(Ut1Fx fx)
        {
            Seed(fx.Mapping.CloudFolderId, fx.KeepId, CloudEntityCodes.TypeCloudFileId, "keep.txt");
            foreach (var row in fx.Store.GetAll(fx.Mapping.Id))
            {
                if (row.RemoteId == Guid.Empty)
                    continue;
                Seed(
                    row.ParentRemoteId,
                    row.RemoteId,
                    row.IsFolder ? CloudEntityCodes.TypeCloudFolderId : CloudEntityCodes.TypeCloudFileId,
                    SyncPathUtil.NameOf(row.RelativePath));
            }
        }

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
                await BufferAddFileContentAsync(request, cancellationToken).ConfigureAwait(false);
                if (HangNativeAddFile
                    && _lastAddFileBody.IndexOf("webview2loader.dll", StringComparison.OrdinalIgnoreCase) >= 0)
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                return Ok();
            }

            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                if (HangGetFile)
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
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
                RememberCreates(body);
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

        private void RememberCreates(string body)
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            if (!doc.RootElement.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Array)
                return;
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("tempId", out var t) && !item.TryGetProperty("TempId", out t))
                    continue;
                if (!t.TryGetGuid(out var id))
                    continue;
                var code = item.TryGetProperty("code", out var c) ? c.GetString()
                    : item.TryGetProperty("Code", out var c2) ? c2.GetString()
                    : "CloudFile";
                Guid parent = Guid.Empty;
                if (item.TryGetProperty("parentIds", out var p) || item.TryGetProperty("ParentIds", out p))
                {
                    if (p.ValueKind == JsonValueKind.Array && p.GetArrayLength() > 0)
                        parent = p[0].GetGuid();
                }

                var name = ReadName(item) ?? "unnamed";
                var type = string.Equals(code, CloudEntityCodes.CloudFolder, StringComparison.OrdinalIgnoreCase)
                    ? CloudEntityCodes.TypeCloudFolderId
                    : CloudEntityCodes.TypeCloudFileId;
                if (parent != Guid.Empty)
                    Seed(parent, id, type, name);
            }
        }

        private static string? ReadName(JsonElement item)
        {
            if (!item.TryGetProperty("values", out var values) && !item.TryGetProperty("Values", out values))
                return null;
            if (values.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var v in values.EnumerateArray())
            {
                if (v.TryGetProperty("value", out var val) || v.TryGetProperty("Value", out val))
                    return val.GetString();
            }

            return null;
        }

        private async Task BufferAddFileContentAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            _lastAddFileBody = "";
            if (request.Content == null)
                return;
            var contentType = request.Content.Headers.ContentType;
            var raw = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            _lastAddFileBody = Encoding.UTF8.GetString(raw);
            var restored = new ByteArrayContent(raw);
            if (contentType != null)
                restored.Headers.ContentType = contentType;
            request.Content = restored;
        }

        private void Seed(Guid parent, Guid id, Guid type, string code)
        {
            if (!_kids.TryGetValue(parent, out var list))
            {
                list = new List<(Guid, Guid, string)>();
                _kids[parent] = list;
            }

            if (list.Any(x => x.Id == id))
                return;
            list.Add((id, type, code));
        }

        private List<object> ListChildren(Guid? parentId)
        {
            var list = new List<object>();
            if (parentId is Guid pid && _kids.TryGetValue(pid, out var kids))
            {
                foreach (var kid in kids)
                    list.Add(EntityJson(kid.Id, kid.Type, kid.Code));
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

        private static object EntityJson(Guid id, Guid typeId, string name) => new
        {
            id,
            code = typeId == CloudEntityCodes.TypeCloudFolderId
                ? CloudEntityCodes.CloudFolder
                : CloudEntityCodes.CloudFile,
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
                    parents = new[] { NameTypeId }
                }
            }
        };
    }
}

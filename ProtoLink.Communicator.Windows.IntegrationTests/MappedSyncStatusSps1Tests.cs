using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>SPS1 AT-SPS1-1…5: nested mapped Sync status names the current relative subfolder.</summary>
[Trait("Category", "Offline")]
public class MappedSyncStatusSps1Tests
{
    private static readonly Guid NameTypeId = CloudEntityCodes.NameTypeId;

    [Fact]
    public void FormatStatus_NestedLocal_NamesRelativePath()
    {
        var live = new MappedSyncLiveStatus(
            "Protolink.ru",
            MappedSyncPipelineStep.LocalStore,
            null,
            MappedSyncByteDirection.None,
            "Agents/roles");
        var text = MappedSyncStatusFormat.FormatStatus(live);
        Assert.Equal("Syncing Protolink.ru · Agents/roles · local", text);
        Assert.StartsWith("Syncing", text);
        Assert.True(CloudBigFolderOpControl.IsCancellableBusyStatus(text));
    }

    [Fact]
    public void FormatStatus_NestedFileBytes_NamesParentAndFile()
    {
        var live = new MappedSyncLiveStatus(
            "User_Test_1",
            MappedSyncPipelineStep.FileBytes,
            "index.html",
            MappedSyncByteDirection.Download,
            "films");
        Assert.Equal(
            "Syncing User_Test_1 · films · file bytes · download · index.html",
            MappedSyncStatusFormat.FormatStatus(live));
    }

    [Fact]
    public void FormatStatus_RootLevel_KeepsLfb1StepAndFileChrome()
    {
        var rootStep = new MappedSyncLiveStatus(
            "User_Test_1",
            MappedSyncPipelineStep.CloudMeta,
            null,
            MappedSyncByteDirection.None);
        Assert.Equal("Syncing User_Test_1 · cloud meta", MappedSyncStatusFormat.FormatStatus(rootStep));

        var rootFile = new MappedSyncLiveStatus(
            "Notes",
            MappedSyncPipelineStep.FileBytes,
            "photo.jpg",
            MappedSyncByteDirection.Download);
        Assert.Equal(
            "Syncing Notes · file bytes · download · photo.jpg",
            MappedSyncStatusFormat.FormatStatus(rootFile));
    }

    [Fact]
    public void FormatLogLine_Nested_RecordsRelativePath()
    {
        var live = new MappedSyncLiveStatus(
            "Protolink.ru",
            MappedSyncPipelineStep.LocalStore,
            null,
            MappedSyncByteDirection.None,
            "Agents/roles");
        var line = MappedSyncStatusFormat.FormatLogLine(live, new DateTime(2026, 12, 31, 12, 0, 0));
        Assert.Contains("Protolink.ru · Agents/roles · local", line);
    }

    [Fact]
    public void SyncLog_NestedFolders_AppendDistinctLines()
    {
        var log = new MappedSyncLog(capacity: 8);
        var t = new DateTime(2026, 12, 31, 12, 1, 0);
        log.Append(new MappedSyncLiveStatus(
            "Root", MappedSyncPipelineStep.LocalStore, null, MappedSyncByteDirection.None, "a"), t);
        log.Append(new MappedSyncLiveStatus(
            "Root", MappedSyncPipelineStep.LocalStore, null, MappedSyncByteDirection.None, "b"), t.AddSeconds(1));
        var text = log.SnapshotText();
        Assert.Contains("Root · a · local", text);
        Assert.Contains("Root · b · local", text);
    }

    [Fact]
    public void LiveStatusStore_WritesSidecar_DoesNotTouchMetaJson()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pl-sps1-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var metaPath = Path.Combine(dir, "cloud-sync-metadata.json");
        File.WriteAllText(metaPath, "{\"keep\":true}");
        var metaWrite = File.GetLastWriteTimeUtc(metaPath);
        try
        {
            var store = new MappedSyncLiveStatusStore(dir);
            store.Write(new MappedSyncLiveStatus(
                "User_Test_1",
                MappedSyncPipelineStep.LocalStore,
                null,
                MappedSyncByteDirection.None,
                "films"));
            var sidecar = Path.Combine(dir, MappedSyncLiveStatusStore.FileName);
            Assert.True(File.Exists(sidecar));
            Assert.Equal(
                "Syncing User_Test_1 · films · local",
                store.ReadStatusText());
            Assert.Equal("{\"keep\":true}", File.ReadAllText(metaPath));
            Assert.Equal(metaWrite, File.GetLastWriteTimeUtc(metaPath));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task Reconcile_NestedWalk_EmitsRelativeFolderAndMoves()
    {
        var fx = CreateFixture("nested");
        try
        {
            fx.Mapping.CloudFolderName = "User_Test_1";
            Directory.CreateDirectory(fx.RemoteFolderPath);
            var handler = new CountingSyncHandler(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var live = new List<MappedSyncLiveStatus>();
            var engine = new SyncEngine(fx.Store, new CloudApiService(http))
            {
                OnLiveStatus = status => live.Add(status)
            };

            await engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.Contains(
                live,
                s => s.FolderName == "User_Test_1"
                     && s.Step == MappedSyncPipelineStep.LocalStore
                     && string.Equals(s.RelativePath, "films", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(
                live,
                s => s.Step == MappedSyncPipelineStep.CloudMeta
                     && string.Equals(s.RelativePath, "films", StringComparison.OrdinalIgnoreCase));
            var nestedLines = live
                .Select(MappedSyncStatusFormat.FormatStatus)
                .Where(t => t.Contains(" · films · ", StringComparison.Ordinal))
                .Distinct()
                .ToList();
            Assert.NotEmpty(nestedLines);
            Assert.Contains(nestedLines, t => t.StartsWith("Syncing User_Test_1 · films ·", StringComparison.Ordinal));

            var download = live.LastOrDefault(s =>
                s.Direction == MappedSyncByteDirection.Download
                && string.Equals(s.FileName, "index.html", StringComparison.OrdinalIgnoreCase));
            Assert.False(string.IsNullOrEmpty(download.FileName));
            Assert.Equal("films", download.RelativePath, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(
                "Syncing User_Test_1 · films · file bytes · download · index.html",
                MappedSyncStatusFormat.FormatStatus(download));

            var sidecar = new MappedSyncLiveStatusStore(fx.MetaDir);
            var painted = sidecar.ReadStatusText();
            Assert.False(string.IsNullOrWhiteSpace(painted));
            Assert.StartsWith("Syncing", painted);
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_MissingMappedPath_SoftFailsAndContinues()
    {
        var keep = CreateFixture("keep");
        var goneRoot = Path.Combine(Path.GetTempPath(), "pl-sps1-gone-" + Guid.NewGuid().ToString("N"));
        var goneMeta = Path.Combine(Path.GetTempPath(), "pl-sps1-gone-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(goneMeta);
        try
        {
            var gone = new SyncMappingInfo
            {
                Id = Guid.NewGuid().ToString("N"),
                CloudFolderId = Guid.NewGuid(),
                LocalRootPath = goneRoot,
                CloudFolderName = "GoneMap"
            };
            keep.Mapping.CloudFolderName = "User_Test_1";
            var handler = new CountingSyncHandler(keep);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(keep.Store, new CloudApiService(http));
            await engine.ReconcileAllAsync(new[] { gone, keep.Mapping });
            Assert.True(Directory.Exists(keep.RemoteFolderPath) || File.Exists(Path.Combine(keep.Root, "local.txt")));
        }
        finally
        {
            keep.Cleanup();
            try { Directory.Delete(goneMeta, recursive: true); } catch { /* ignore */ }
        }
    }

    private static Fixture CreateFixture(string tag)
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-sps1-" + tag + "-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-sps1-meta-" + tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        File.WriteAllText(Path.Combine(root, "local.txt"), "local-" + tag);

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var remoteFolderId = Guid.NewGuid();
        var remoteFileId = Guid.NewGuid();
        var localFileId = Guid.NewGuid();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = localFileId,
            ParentRemoteId = cloudFolderId,
            RelativePath = "local.txt",
            IsFolder = false,
            SizeBytes = ("local-" + tag).Length,
            ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("local-" + tag)),
            RemoteUpdateTime = DateTime.UtcNow.AddHours(-1)
        });

        return new Fixture(
            root,
            metaDir,
            store,
            new SyncMappingInfo
            {
                Id = mappingId,
                CloudFolderId = cloudFolderId,
                LocalRootPath = root
            },
            remoteFolderId,
            remoteFileId,
            localFileId,
            "cloud-" + tag);
    }

    private sealed class Fixture
    {
        public Fixture(
            string root,
            string metaDir,
            JsonSyncMetadataStore store,
            SyncMappingInfo mapping,
            Guid remoteFolderId,
            Guid remoteFileId,
            Guid localFileId,
            string remoteBody)
        {
            Root = root;
            MetaDir = metaDir;
            Store = store;
            Mapping = mapping;
            RemoteFolderId = remoteFolderId;
            RemoteFileId = remoteFileId;
            LocalFileId = localFileId;
            RemoteBody = remoteBody;
        }

        public string Root { get; }
        public string MetaDir { get; }
        public JsonSyncMetadataStore Store { get; }
        public SyncMappingInfo Mapping { get; }
        public Guid RemoteFolderId { get; }
        public Guid RemoteFileId { get; }
        public Guid LocalFileId { get; }
        public string RemoteBody { get; }
        public string RemoteFolderPath => Path.Combine(Root, "films");
        public string RemoteFilePath => Path.Combine(Root, "films", "index.html");

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class CountingSyncHandler : HttpMessageHandler
    {
        private readonly Fixture[] _roots;

        public CountingSyncHandler(params Fixture[] roots) => _roots = roots;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? "{}";
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(body) ? "{}" : body);
                Guid? parentId = null;
                if (doc.RootElement.TryGetProperty("parentIds", out var parents)
                    && parents.ValueKind == JsonValueKind.Array
                    && parents.GetArrayLength() > 0)
                    parentId = parents[0].GetGuid();
                return Task.FromResult(GetEntities(parentId));
            }

            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                var idText = path.Split('/').LastOrDefault() ?? "";
                if (Guid.TryParse(idText, out var id))
                {
                    var root = _roots.FirstOrDefault(r => r.RemoteFileId == id || r.LocalFileId == id);
                    if (root != null && id == root.RemoteFileId)
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(root.RemoteBody))
                        });
                    }
                    if (root != null && id == root.LocalFileId)
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(root.Root, "local.txt")))
                        });
                    }
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            if (OfflineAddEntitiesStub.IsAddEntitiesPath(path))
            {
                var body = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? "";
                return Task.FromResult(OfflineAddEntitiesStub.Respond(body));
            }

            if (path.Contains("AddFile", StringComparison.OrdinalIgnoreCase)
                || path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                });
            }

            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase))
            {
                var id = Guid.NewGuid();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"id\":\"{id}\"}}", Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
        }

        private HttpResponseMessage GetEntities(Guid? parentId)
        {
            var list = new List<object>();
            var root = parentId is Guid pid
                ? _roots.FirstOrDefault(r => r.Mapping.CloudFolderId == pid || r.RemoteFolderId == pid)
                : null;
            if (root != null && parentId == root.Mapping.CloudFolderId)
            {
                list.Add(EntityJson(root.LocalFileId, CloudEntityCodes.CloudFile, "local.txt"));
                list.Add(EntityJson(root.RemoteFolderId, CloudEntityCodes.CloudFolder, "films"));
            }
            else if (root != null && parentId == root.RemoteFolderId)
                list.Add(EntityJson(root.RemoteFileId, CloudEntityCodes.CloudFile, "index.html"));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
            };
        }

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

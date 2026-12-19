using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// MSC3: uploaded / already-listed mapped files must enter local meta with RemoteId so LastSync can stamp.
/// Live leftover: CloudFile listed, version=1, getFile 404 (blob missing), folder meta bound, file meta unset.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMappedFileMetaBindTests
{
    [Fact]
    public async Task Reconcile_BindsListedCloudFile_WhenGetFileNotFound_AndLocalBytesExist()
    {
        var fx = CreateWarmFolderFixture();
        File.WriteAllText(fx.LocalFile, fx.Body);
        var handler = new ListedFileNoBlobHandler(fx, blobPresent: false);
        using var http = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://sync-test.local/")
        };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.ReconcileAllAsync(new[] { fx.Mapping });
        Assert.True(handler.AddFileCount > 0, "Reconcile must AddFile when listed CloudFile has no blob");

        var want = SyncPathUtil.Normalize(fx.RelativeFile);
        var row = fx.Store.GetAll(fx.Mapping.Id)
            .FirstOrDefault(m => !m.IsFolder && SyncPathUtil.Normalize(m.RelativePath) == want);
        Assert.NotNull(row);
        Assert.Equal(fx.FileId, row!.RemoteId);

        try { Directory.Delete(fx.Root, recursive: true); } catch { /* ignore */ }
        try { Directory.Delete(fx.MetaDir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task PushLocal_AdoptsListedCloudFileWithoutBlob_WritesMetaAndUploads()
    {
        var fx = CreateWarmFolderFixture();
        File.WriteAllText(fx.LocalFile, fx.Body);
        var handler = new ListedFileNoBlobHandler(fx, blobPresent: false);
        using var http = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://sync-test.local/")
        };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        var applied = await engine.PushLocalChangesAsync(new[] { fx.Mapping });
        Assert.True(applied > 0);
        Assert.True(handler.AddFileCount > 0, "missing Cloud blob must AddFile on adopt");

        var want = SyncPathUtil.Normalize(fx.RelativeFile);
        var row = fx.Store.GetAll(fx.Mapping.Id)
            .FirstOrDefault(m => !m.IsFolder && SyncPathUtil.Normalize(m.RelativePath) == want);
        Assert.NotNull(row);
        Assert.Equal(fx.FileId, row!.RemoteId);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.MetaDir, "cloud-sync-metadata.json")));
        Assert.True(doc.RootElement.GetProperty("LastSync").TryGetProperty(fx.Mapping.Id, out _));

        try { Directory.Delete(fx.Root, recursive: true); } catch { /* ignore */ }
        try { Directory.Delete(fx.MetaDir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task Reconcile_StampsLastSync_AfterBindingUploadedMappedFile()
    {
        var fx = CreateWarmFolderFixture();
        File.WriteAllText(fx.LocalFile, fx.Body);
        using var http = new HttpClient(new ListedFileNoBlobHandler(fx, blobPresent: true))
        {
            BaseAddress = new Uri("http://sync-test.local/")
        };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.ReconcileAllAsync(new[] { fx.Mapping });

        Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m =>
            !m.IsFolder && m.RemoteId == fx.FileId);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.MetaDir, "cloud-sync-metadata.json")));
        Assert.True(doc.RootElement.GetProperty("LastSync").TryGetProperty(fx.Mapping.Id, out _));

        try { Directory.Delete(fx.Root, recursive: true); } catch { /* ignore */ }
        try { Directory.Delete(fx.MetaDir, recursive: true); } catch { /* ignore */ }
    }

    private static Fixture CreateWarmFolderFixture()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-filemeta-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-msc3-filemeta-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        var folder = Path.Combine(root, "Agents", "docs");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(root, "keep.txt"), "keep-warm");

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var agentsId = Guid.NewGuid();
        var docsId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var keepId = Guid.NewGuid();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(Folder(mappingId, cloudFolderId, agentsId, "Agents"));
        store.Upsert(Folder(mappingId, agentsId, docsId, "Agents/docs"));
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = keepId,
            ParentRemoteId = cloudFolderId,
            RelativePath = "keep.txt",
            IsFolder = false,
            SizeBytes = Encoding.UTF8.GetByteCount("keep-warm"),
            ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("keep-warm"))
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
            Path.Combine(folder, "msc3-file-meta-test.txt"),
            "Agents/docs/msc3-file-meta-test.txt",
            "msc3-file-meta-body",
            cloudFolderId,
            agentsId,
            docsId,
            fileId,
            keepId);
    }

    private static SyncItemMeta Folder(string mappingId, Guid parent, Guid id, string path) => new()
    {
        MappingId = mappingId,
        RemoteId = id,
        ParentRemoteId = parent,
        RelativePath = path,
        IsFolder = true,
        SizeBytes = 0
    };

    private sealed record Fixture(
        string Root,
        string MetaDir,
        JsonSyncMetadataStore Store,
        SyncMappingInfo Mapping,
        string LocalFile,
        string RelativeFile,
        string Body,
        Guid CloudFolderId,
        Guid AgentsId,
        Guid DocsId,
        Guid FileId,
        Guid KeepId);

    private sealed class ListedFileNoBlobHandler : HttpMessageHandler
    {
        private readonly Fixture _fx;
        private bool _blobPresent;
        public int AddFileCount { get; private set; }

        public ListedFileNoBlobHandler(Fixture fx, bool blobPresent)
        {
            _fx = fx;
            _blobPresent = blobPresent;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
                return GetEntities(request);
            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                var idText = path.Split('/').LastOrDefault() ?? "";
                if (!Guid.TryParse(idText, out var id))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (id == _fx.KeepId)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(Encoding.UTF8.GetBytes("keep-warm"))
                    };
                }
                if (id == _fx.FileId && _blobPresent)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(Encoding.UTF8.GetBytes(_fx.Body))
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                AddFileCount++;
                _blobPresent = true;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                };
            }
            if (OfflineAddEntitiesStub.IsAddEntitiesPath(path))
            {
                var body = request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                return OfflineAddEntitiesStub.Respond(body);
            }
            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"id\":\"{Guid.NewGuid()}\"}}", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        }

        private HttpResponseMessage GetEntities(HttpRequestMessage request)
        {
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "{}";
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            Guid? parentId = null;
            if (doc.RootElement.TryGetProperty("parentIds", out var parents)
                && parents.ValueKind == JsonValueKind.Array
                && parents.GetArrayLength() > 0)
                parentId = parents[0].GetGuid();

            var list = new List<object>();
            if (parentId == _fx.CloudFolderId)
            {
                list.Add(Entity(_fx.AgentsId, CloudEntityCodes.TypeCloudFolderId, "Agents"));
                list.Add(Entity(_fx.KeepId, CloudEntityCodes.TypeCloudFileId, "keep.txt"));
            }
            else if (parentId == _fx.AgentsId)
                list.Add(Entity(_fx.DocsId, CloudEntityCodes.TypeCloudFolderId, "docs"));
            else if (parentId == _fx.DocsId)
                list.Add(Entity(_fx.FileId, CloudEntityCodes.TypeCloudFileId, "msc3-file-meta-test.txt"));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
            };
        }

        private static object Entity(Guid id, Guid typeId, string name) => new
        {
            id,
            code = name,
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

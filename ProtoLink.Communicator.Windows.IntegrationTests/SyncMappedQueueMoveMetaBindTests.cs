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
/// MSC3 live PLRU: AgentTeam queue moves must reparent the existing Cloud folder and
/// rewrite local meta. Same-size task folders must not fall through to create+unset.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMappedQueueMoveMetaBindTests
{
    [Fact]
    public async Task PushLocal_QueueMove_SameSizeTaskFolders_ReparentsAndBindsMeta()
    {
        var fx = CreateFixture();
        var dest = Path.Combine(fx.Root, "Agents", "roles", "frontend-developer", "progress", "P1-move-test");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        Directory.Move(fx.TodoTaskDir, dest);

        var handler = new QueueMoveHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        var applied = await engine.PushLocalChangesAsync(new[] { fx.Mapping });
        Assert.True(applied > 0, "queue move must apply rename");
        Assert.True(handler.RemoveParentCount > 0, "queue move must RemoveParent from todo");
        Assert.True(handler.AddParentCount > 0, "queue move must AddParent onto progress");
        Assert.Equal(0, handler.AddEntityCount);

        var folderWant = SyncPathUtil.Normalize("Agents/roles/frontend-developer/progress/P1-move-test");
        var fileWant = folderWant + "/index.html";
        var folder = fx.Store.GetAll(fx.Mapping.Id)
            .FirstOrDefault(m => m.IsFolder && SyncPathUtil.Normalize(m.RelativePath) == folderWant);
        var file = fx.Store.GetAll(fx.Mapping.Id)
            .FirstOrDefault(m => !m.IsFolder && SyncPathUtil.Normalize(m.RelativePath) == fileWant);
        Assert.NotNull(folder);
        Assert.Equal(fx.MovedFolderId, folder!.RemoteId);
        Assert.NotNull(file);
        Assert.Equal(fx.MovedFileId, file!.RemoteId);
        Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m =>
            SyncPathUtil.Normalize(m.RelativePath)
                .StartsWith("agents/roles/frontend-developer/todo/p1-move-test", StringComparison.Ordinal));

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.MetaDir, "cloud-sync-metadata.json")));
        Assert.True(doc.RootElement.GetProperty("LastSync").TryGetProperty(fx.Mapping.Id, out _));

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_QueueMove_DoesNotRematerializeOldQueuePath()
    {
        var fx = CreateFixture();
        var dest = Path.Combine(fx.Root, "Agents", "roles", "frontend-developer", "progress", "P1-move-test");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        Directory.Move(fx.TodoTaskDir, dest);

        var handler = new QueueMoveHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.ReconcileAllAsync(new[] { fx.Mapping });
        Assert.False(Directory.Exists(fx.TodoTaskDir), "ordinary Sync must not rematerialize the old todo path");
        Assert.True(Directory.Exists(dest));

        var folderWant = SyncPathUtil.Normalize("Agents/roles/frontend-developer/progress/P1-move-test");
        Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m =>
            m.IsFolder
            && SyncPathUtil.Normalize(m.RelativePath) == folderWant
            && m.RemoteId == fx.MovedFolderId);

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    private static Fixture CreateFixture()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-queue-move-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-msc3-queue-move-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);

        var todoTask = Path.Combine(root, "Agents", "roles", "frontend-developer", "todo", "P1-move-test");
        var otherTask = Path.Combine(root, "Agents", "roles", "frontend-developer", "todo", "P1-other-test");
        Directory.CreateDirectory(todoTask);
        Directory.CreateDirectory(otherTask);
        Directory.CreateDirectory(Path.Combine(root, "Agents", "roles", "frontend-developer", "progress"));
        File.WriteAllText(Path.Combine(todoTask, "index.html"), "move-body-12");
        File.WriteAllText(Path.Combine(otherTask, "index.html"), "other-body1");
        File.WriteAllText(Path.Combine(root, "keep.txt"), "keep-warm");

        var mappingId = Guid.NewGuid().ToString("N");
        var ids = new QueueIds();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(Folder(mappingId, ids.CloudFolderId, ids.AgentsId, "Agents"));
        store.Upsert(Folder(mappingId, ids.AgentsId, ids.RolesId, "Agents/roles"));
        store.Upsert(Folder(mappingId, ids.RolesId, ids.RoleId, "Agents/roles/frontend-developer"));
        store.Upsert(Folder(mappingId, ids.RoleId, ids.TodoId, "Agents/roles/frontend-developer/todo"));
        store.Upsert(Folder(mappingId, ids.RoleId, ids.ProgressId, "Agents/roles/frontend-developer/progress"));
        store.Upsert(Folder(mappingId, ids.TodoId, ids.MovedFolderId, "Agents/roles/frontend-developer/todo/P1-move-test"));
        store.Upsert(Folder(mappingId, ids.TodoId, ids.OtherFolderId, "Agents/roles/frontend-developer/todo/P1-other-test"));
        store.Upsert(FileMeta(mappingId, ids.MovedFolderId, ids.MovedFileId,
            "Agents/roles/frontend-developer/todo/P1-move-test/index.html", "move-body-12"));
        store.Upsert(FileMeta(mappingId, ids.OtherFolderId, ids.OtherFileId,
            "Agents/roles/frontend-developer/todo/P1-other-test/index.html", "other-body1"));
        store.Upsert(FileMeta(mappingId, ids.CloudFolderId, ids.KeepId, "keep.txt", "keep-warm"));

        return new Fixture(
            root,
            metaDir,
            store,
            new SyncMappingInfo
            {
                Id = mappingId,
                CloudFolderId = ids.CloudFolderId,
                LocalRootPath = root
            },
            todoTask,
            ids);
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

    private static SyncItemMeta FileMeta(string mappingId, Guid parent, Guid id, string path, string body) => new()
    {
        MappingId = mappingId,
        RemoteId = id,
        ParentRemoteId = parent,
        RelativePath = path,
        IsFolder = false,
        SizeBytes = Encoding.UTF8.GetByteCount(body),
        ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes(body))
    };

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { /* ignore */ }
    }

    private sealed record QueueIds
    {
        public Guid CloudFolderId { get; } = Guid.NewGuid();
        public Guid AgentsId { get; } = Guid.NewGuid();
        public Guid RolesId { get; } = Guid.NewGuid();
        public Guid RoleId { get; } = Guid.NewGuid();
        public Guid TodoId { get; } = Guid.NewGuid();
        public Guid ProgressId { get; } = Guid.NewGuid();
        public Guid MovedFolderId { get; } = Guid.NewGuid();
        public Guid OtherFolderId { get; } = Guid.NewGuid();
        public Guid MovedFileId { get; } = Guid.NewGuid();
        public Guid OtherFileId { get; } = Guid.NewGuid();
        public Guid KeepId { get; } = Guid.NewGuid();
    }

    private sealed record Fixture(
        string Root,
        string MetaDir,
        JsonSyncMetadataStore Store,
        SyncMappingInfo Mapping,
        string TodoTaskDir,
        QueueIds Ids)
    {
        public Guid MovedFolderId => Ids.MovedFolderId;
        public Guid MovedFileId => Ids.MovedFileId;
    }

    private sealed class QueueMoveHandler : HttpMessageHandler
    {
        private readonly Fixture _fx;
        public int RemoveParentCount { get; private set; }
        public int AddParentCount { get; private set; }
        public int AddEntityCount { get; private set; }

        public QueueMoveHandler(Fixture fx) => _fx = fx;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
                return await GetEntitiesAsync(request, cancellationToken).ConfigureAwait(false);
            if (path.Contains("RemoveParent", StringComparison.OrdinalIgnoreCase))
            {
                RemoveParentCount++;
                return Ok();
            }
            if (path.Contains("AddParent", StringComparison.OrdinalIgnoreCase))
            {
                AddParentCount++;
                return Ok();
            }
            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                var idText = path.Split('/').LastOrDefault() ?? "";
                if (!Guid.TryParse(idText, out var id))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                var ids = _fx.Ids;
                var body = id == ids.MovedFileId ? "move-body-12"
                    : id == ids.OtherFileId ? "other-body1"
                    : id == ids.KeepId ? "keep-warm"
                    : null;
                if (body == null)
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body))
                };
            }
            if (OfflineAddEntitiesStub.IsAddEntitiesPath(path))
            {
                AddEntityCount++;
                var body = request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                return OfflineAddEntitiesStub.Respond(body);
            }
            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase))
            {
                AddEntityCount++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"id\":\"{Guid.NewGuid()}\"}}", Encoding.UTF8, "application/json")
                };
            }
            return Ok();
        }

        private async Task<HttpResponseMessage> GetEntitiesAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content == null
                ? "{}"
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            Guid? parentId = null;
            if (doc.RootElement.TryGetProperty("parentIds", out var parents)
                && parents.ValueKind == JsonValueKind.Array
                && parents.GetArrayLength() > 0)
                parentId = parents[0].GetGuid();
            if (doc.RootElement.TryGetProperty("ids", out var idsEl)
                && idsEl.ValueKind == JsonValueKind.Array
                && idsEl.GetArrayLength() > 0)
            {
                var listById = new List<object>();
                foreach (var idEl in idsEl.EnumerateArray())
                {
                    var id = idEl.GetGuid();
                    listById.Add(Entity(id, TypeFor(id), CodeFor(id)));
                }
                return Json(listById);
            }

            var ids = _fx.Ids;
            var list = new List<object>();
            if (parentId == ids.CloudFolderId)
            {
                list.Add(Entity(ids.AgentsId, CloudEntityCodes.TypeCloudFolderId, "Agents"));
                list.Add(Entity(ids.KeepId, CloudEntityCodes.TypeCloudFileId, "keep.txt"));
            }
            else if (parentId == ids.AgentsId)
                list.Add(Entity(ids.RolesId, CloudEntityCodes.TypeCloudFolderId, "roles"));
            else if (parentId == ids.RolesId)
                list.Add(Entity(ids.RoleId, CloudEntityCodes.TypeCloudFolderId, "frontend-developer"));
            else if (parentId == ids.RoleId)
            {
                list.Add(Entity(ids.TodoId, CloudEntityCodes.TypeCloudFolderId, "todo"));
                list.Add(Entity(ids.ProgressId, CloudEntityCodes.TypeCloudFolderId, "progress"));
            }
            else if (parentId == ids.TodoId)
            {
                // Cloud still lists the moved folder under todo until rename applies.
                list.Add(Entity(ids.MovedFolderId, CloudEntityCodes.TypeCloudFolderId, "P1-move-test"));
                list.Add(Entity(ids.OtherFolderId, CloudEntityCodes.TypeCloudFolderId, "P1-other-test"));
            }
            else if (parentId == ids.MovedFolderId)
                list.Add(Entity(ids.MovedFileId, CloudEntityCodes.TypeCloudFileId, "index.html"));
            else if (parentId == ids.OtherFolderId)
                list.Add(Entity(ids.OtherFileId, CloudEntityCodes.TypeCloudFileId, "index.html"));

            return Json(list);
        }

        private Guid TypeFor(Guid id)
        {
            var ids = _fx.Ids;
            if (id == ids.MovedFileId || id == ids.OtherFileId || id == ids.KeepId)
                return CloudEntityCodes.TypeCloudFileId;
            return CloudEntityCodes.TypeCloudFolderId;
        }

        private string CodeFor(Guid id)
        {
            var ids = _fx.Ids;
            if (id == ids.AgentsId) return "Agents";
            if (id == ids.RolesId) return "roles";
            if (id == ids.RoleId) return "frontend-developer";
            if (id == ids.TodoId) return "todo";
            if (id == ids.ProgressId) return "progress";
            if (id == ids.MovedFolderId) return "P1-move-test";
            if (id == ids.OtherFolderId) return "P1-other-test";
            if (id == ids.MovedFileId || id == ids.OtherFileId) return "index.html";
            if (id == ids.KeepId) return "keep.txt";
            return "CloudFolder";
        }

        private static object Entity(Guid id, Guid typeId, string code) => new
        {
            id,
            code,
            typeEntityId = typeId,
            version = 1,
            creationTime = DateTime.UtcNow,
            updateTime = DateTime.UtcNow
        };

        private static HttpResponseMessage Json(object list) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
        };

        private static HttpResponseMessage Ok() => new(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
    }
}

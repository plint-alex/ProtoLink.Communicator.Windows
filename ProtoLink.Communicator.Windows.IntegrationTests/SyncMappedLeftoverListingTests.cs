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
/// MSC3 live PLRU leftover: sibling match must values-light list huge Agents parents,
/// then AddFile + bind listed CloudFiles whose getFile is 404.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMappedLeftoverListingTests
{
    [Fact]
    public async Task PushLocal_LeftoverListedFileNoBlob_ValuesLightList_BindsMeta()
    {
        var fx = CreateFixture();
        File.WriteAllText(fx.LocalFile, fx.Body);
        var handler = new ValuesLightListedFileHandler(fx, includeValuesInCodeListing: false);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        var applied = await engine.PushLocalChangesAsync(new[] { fx.Mapping });
        Assert.True(applied > 0);
        Assert.True(handler.AddFileCount > 0, "listed leftover CloudFile with getFile 404 must AddFile");
        Assert.True(handler.SawValuesLightList, "sibling match must list IncludeValues=false when Code is the display name");
        // AutoPush walk IncludeValues-relists a folder when the leftover CloudFile is not yet in meta.

        var want = SyncPathUtil.Normalize(fx.RelativeFile);
        var row = fx.Store.GetAll(fx.Mapping.Id)
            .FirstOrDefault(m => !m.IsFolder && SyncPathUtil.Normalize(m.RelativePath) == want);
        Assert.NotNull(row);
        Assert.Equal(fx.FileId, row!.RemoteId);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.MetaDir, "cloud-sync-metadata.json")));
        Assert.True(doc.RootElement.GetProperty("LastSync").TryGetProperty(fx.Mapping.Id, out _));

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task PushLocal_SiblingMatch_RelistsIncludeValues_WhenCodeIsSynthetic()
    {
        var fx = CreateFixture();
        File.WriteAllText(fx.LocalFile, fx.Body);
        var handler = new ValuesLightListedFileHandler(fx, includeValuesInCodeListing: true);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        var applied = await engine.PushLocalChangesAsync(new[] { fx.Mapping });
        Assert.True(applied > 0);
        Assert.True(handler.SawIncludeValuesList, "synthetic CloudFile Code must IncludeValues re-list before match-before-create");

        var want = SyncPathUtil.Normalize(fx.RelativeFile);
        Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m =>
            !m.IsFolder && SyncPathUtil.Normalize(m.RelativePath) == want && m.RemoteId == fx.FileId);

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    private static Fixture CreateFixture()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-left-list-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-msc3-left-list-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        var folder = Path.Combine(root, "Agents", "docs", "process", "ceremonies", "standup-left");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(root, "keep.txt"), "keep-warm");

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var agentsId = Guid.NewGuid();
        var docsId = Guid.NewGuid();
        var processId = Guid.NewGuid();
        var ceremoniesId = Guid.NewGuid();
        var standupId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var keepId = Guid.NewGuid();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(Folder(mappingId, cloudFolderId, agentsId, "Agents"));
        store.Upsert(Folder(mappingId, agentsId, docsId, "Agents/docs"));
        store.Upsert(Folder(mappingId, docsId, processId, "Agents/docs/process"));
        store.Upsert(Folder(mappingId, processId, ceremoniesId, "Agents/docs/process/ceremonies"));
        store.Upsert(Folder(mappingId, ceremoniesId, standupId, "Agents/docs/process/ceremonies/standup-left"));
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
            Path.Combine(folder, "index.html"),
            "Agents/docs/process/ceremonies/standup-left/index.html",
            "standup-left-body",
            cloudFolderId,
            agentsId,
            docsId,
            processId,
            ceremoniesId,
            standupId,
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

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { /* ignore */ }
    }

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
        Guid ProcessId,
        Guid CeremoniesId,
        Guid StandupId,
        Guid FileId,
        Guid KeepId);

    private sealed class ValuesLightListedFileHandler : HttpMessageHandler
    {
        private readonly Fixture _fx;
        private readonly bool _syntheticWithoutValues;
        private bool _blobPresent;
        public int AddFileCount { get; private set; }
        public bool SawValuesLightList { get; private set; }
        public bool SawIncludeValuesList { get; private set; }

        public ValuesLightListedFileHandler(Fixture fx, bool includeValuesInCodeListing)
        {
            _fx = fx;
            _syntheticWithoutValues = includeValuesInCodeListing;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
                return await GetEntitiesAsync(request, cancellationToken).ConfigureAwait(false);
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

        private async Task<HttpResponseMessage> GetEntitiesAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content == null
                ? "{}"
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            var includeValues = doc.RootElement.TryGetProperty("includeValues", out var iv)
                && iv.ValueKind == JsonValueKind.True;
            if (includeValues) SawIncludeValuesList = true;
            else SawValuesLightList = true;

            Guid? parentId = null;
            if (doc.RootElement.TryGetProperty("parentIds", out var parents)
                && parents.ValueKind == JsonValueKind.Array
                && parents.GetArrayLength() > 0)
                parentId = parents[0].GetGuid();

            var withValues = includeValues || !_syntheticWithoutValues;
            var list = new List<object>();
            if (doc.RootElement.TryGetProperty("ids", out var ids)
                && ids.ValueKind == JsonValueKind.Array)
            {
                foreach (var idEl in ids.EnumerateArray())
                    AddById(list, idEl.GetGuid(), withValues);
            }
            else if (parentId == _fx.CloudFolderId)
            {
                list.Add(Entity(_fx.AgentsId, CloudEntityCodes.TypeCloudFolderId, "Agents", withValues));
                list.Add(Entity(_fx.KeepId, CloudEntityCodes.TypeCloudFileId, "keep.txt", withValues));
            }
            else if (parentId == _fx.AgentsId)
                list.Add(Entity(_fx.DocsId, CloudEntityCodes.TypeCloudFolderId, "docs", withValues));
            else if (parentId == _fx.DocsId)
                list.Add(Entity(_fx.ProcessId, CloudEntityCodes.TypeCloudFolderId, "process", withValues));
            else if (parentId == _fx.ProcessId)
                list.Add(Entity(_fx.CeremoniesId, CloudEntityCodes.TypeCloudFolderId, "ceremonies", withValues));
            else if (parentId == _fx.CeremoniesId)
                list.Add(Entity(_fx.StandupId, CloudEntityCodes.TypeCloudFolderId, "standup-left", withValues));
            else if (parentId == _fx.StandupId)
            {
                var fileCode = _syntheticWithoutValues && !includeValues
                    ? "CloudFile"
                    : "index.html";
                list.Add(Entity(_fx.FileId, CloudEntityCodes.TypeCloudFileId, fileCode, withValues, displayName: "index.html"));
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
            };
        }

        private void AddById(List<object> list, Guid id, bool withValues)
        {
            if (id == _fx.CloudFolderId)
                list.Add(Entity(id, CloudEntityCodes.TypeCloudFolderId, "User_Test_1", withValues));
            else if (id == _fx.AgentsId)
                list.Add(Entity(id, CloudEntityCodes.TypeCloudFolderId, "Agents", withValues));
            else if (id == _fx.DocsId)
                list.Add(Entity(id, CloudEntityCodes.TypeCloudFolderId, "docs", withValues));
            else if (id == _fx.ProcessId)
                list.Add(Entity(id, CloudEntityCodes.TypeCloudFolderId, "process", withValues));
            else if (id == _fx.CeremoniesId)
                list.Add(Entity(id, CloudEntityCodes.TypeCloudFolderId, "ceremonies", withValues));
            else if (id == _fx.StandupId)
                list.Add(Entity(id, CloudEntityCodes.TypeCloudFolderId, "standup-left", withValues));
            else if (id == _fx.KeepId)
                list.Add(Entity(id, CloudEntityCodes.TypeCloudFileId, "keep.txt", withValues));
            else if (id == _fx.FileId)
                list.Add(Entity(id, CloudEntityCodes.TypeCloudFileId, "index.html", withValues, displayName: "index.html"));
        }

        private static object Entity(
            Guid id,
            Guid typeId,
            string code,
            bool withValues,
            string? displayName = null)
        {
            var name = displayName ?? code;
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

using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>SLK1: still-locked mapped upload defers, siblings proceed, LastSync stays unset.</summary>
[Trait("Category", "Offline")]
public class SyncEngineSlk1Tests
{
    [Fact]
    public async Task PushLocalChanges_StillLockedFile_DefersAndUploadsSibling_LastSyncUnset()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-slk1-push-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-slk1-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        var keepPath = Path.Combine(root, "keep.html");
        var lockedPath = Path.Combine(root, "locked.html");
        File.WriteAllText(keepPath, "keep-v2-longer");
        File.WriteAllText(lockedPath, "locked-v2-longer");

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var keepRemote = Guid.NewGuid();
        var lockedRemote = Guid.NewGuid();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(Meta(mappingId, keepRemote, cloudFolderId, "keep.html", "aa"));
        store.Upsert(Meta(mappingId, lockedRemote, cloudFolderId, "locked.html", "bb"));

        var uploads = new List<Guid>();
        using var hold = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var http = new HttpClient(new RecordingHandler(uploads, keepRemote, lockedRemote))
        {
            BaseAddress = new Uri("http://sync-test.local/")
        };
        var notes = new List<string>();
        var live = new List<MappedSyncLiveStatus>();
        var engine = new SyncEngine(store, new CloudApiService(http))
        {
            OnLiveStatus = status => live.Add(status),
            OnLockedDeferred = notes.Add
        };
        var mapping = new SyncMappingInfo
        {
            Id = mappingId,
            CloudFolderId = cloudFolderId,
            LocalRootPath = root,
            CloudFolderName = "User_Test_1"
        };

        var applied = await engine.PushLocalChangesAsync(new[] { mapping });

        Assert.Contains(keepRemote, uploads);
        Assert.DoesNotContain(lockedRemote, uploads);
        Assert.True(applied >= 1);
        Assert.Null(store.GetLastSyncUtc(mappingId));
        Assert.Contains(notes, n => n.Contains("locked.html", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            live,
            s => !string.IsNullOrWhiteSpace(s.LockedFileName)
                 && s.LockedFileName!.Contains("locked.html", StringComparison.OrdinalIgnoreCase));

        hold.Dispose();
        uploads.Clear();
        var appliedLater = await engine.PushLocalChangesAsync(new[] { mapping });
        Assert.Contains(lockedRemote, uploads);
        Assert.True(appliedLater >= 1);

        try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        try { Directory.Delete(metaDir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task ReconcileAll_ExclusiveLockOnCompareHash_SleepsThenDefers_SiblingUploads()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-slk1-cmp-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-slk1-cmp-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        var keepPath = Path.Combine(root, "keep.bin");
        var lockedPath = Path.Combine(root, "locked.bin");
        var keepOld = Encoding.UTF8.GetBytes("keep-v1-bytes-180");
        var keepNew = Encoding.UTF8.GetBytes("keep-v2-bytes-240-changed-size!!");
        var lockedOld = Encoding.UTF8.GetBytes("locked-v1-bytes-180");
        var lockedNew = Encoding.UTF8.GetBytes("locked-v2-bytes-240-changed-size!!");
        File.WriteAllBytes(keepPath, keepNew);
        File.WriteAllBytes(lockedPath, lockedNew);

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var keepRemote = Guid.NewGuid();
        var lockedRemote = Guid.NewGuid();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(Meta(mappingId, keepRemote, cloudFolderId, "keep.bin", ContentHashUtil.Sha256Hex(keepOld), keepOld.Length));
        store.Upsert(Meta(
            mappingId,
            lockedRemote,
            cloudFolderId,
            "locked.bin",
            ContentHashUtil.Sha256Hex(lockedOld),
            lockedOld.Length));

        using var hold = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var uploads = new List<Guid>();
        using var http = new HttpClient(new CompareLockHandler(
            uploads, cloudFolderId, keepRemote, lockedRemote, keepOld, lockedOld))
        {
            BaseAddress = new Uri("http://sync-test.local/")
        };
        var notes = new List<string>();
        var live = new List<MappedSyncLiveStatus>();
        var engine = new SyncEngine(store, new CloudApiService(http))
        {
            OnLiveStatus = status => live.Add(status),
            OnLockedDeferred = notes.Add
        };
        var mapping = new SyncMappingInfo
        {
            Id = mappingId,
            CloudFolderId = cloudFolderId,
            LocalRootPath = root,
            CloudFolderName = "User_Test_1"
        };

        var sw = Stopwatch.StartNew();
        await engine.ReconcileAllAsync(new[] { mapping });
        sw.Stop();

        Assert.True(
            sw.ElapsedMilliseconds >= 1600,
            "exclusive lock on mapped upload compare/hash must sleep 250+500+1000 ms before defer");
        Assert.Contains(keepRemote, uploads);
        Assert.DoesNotContain(lockedRemote, uploads);
        Assert.Null(store.GetLastSyncUtc(mappingId));
        Assert.Contains(notes, n => n.Contains("locked.bin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            live,
            s => !string.IsNullOrWhiteSpace(s.LockedFileName)
                 && s.LockedFileName!.Contains("locked.bin", StringComparison.OrdinalIgnoreCase));

        hold.Dispose();
        uploads.Clear();
        await engine.ReconcileAllAsync(new[] { mapping });
        Assert.Contains(lockedRemote, uploads);

        try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        try { Directory.Delete(metaDir, recursive: true); } catch { /* ignore */ }
    }

    private static SyncItemMeta Meta(
        string mappingId,
        Guid remoteId,
        Guid parent,
        string relative,
        string hash,
        long sizeBytes = 1) =>
        new()
        {
            MappingId = mappingId,
            RemoteId = remoteId,
            ParentRemoteId = parent,
            RelativePath = relative,
            IsFolder = false,
            SizeBytes = sizeBytes,
            ContentHash = hash
        };

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly List<Guid> _uploads;
        private readonly HashSet<Guid> _visible;

        public RecordingHandler(List<Guid> uploads, params Guid[] visible)
        {
            _uploads = uploads;
            _visible = visible.ToHashSet();
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                var match = System.Text.RegularExpressions.Regex.Match(
                    body,
                    @"name=EntityId\s+([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (match.Success && Guid.TryParse(match.Groups[1].Value, out var id))
                    _uploads.Add(id);
                return Ok("{}");
            }

            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content == null
                    ? "{}"
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                var list = new List<object>();
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(
                        string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    if (doc.RootElement.TryGetProperty("ids", out var ids)
                        && ids.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        foreach (var idEl in ids.EnumerateArray())
                        {
                            var id = idEl.GetGuid();
                            if (_visible.Contains(id))
                                list.Add(new { id, hidden = false, code = "CloudFile" });
                        }
                    }
                }
                catch (System.Text.Json.JsonException)
                {
                }

                return Ok(System.Text.Json.JsonSerializer.Serialize(list));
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
                var id = Guid.NewGuid();
                return Ok($"{{\"id\":\"{id}\"}}");
            }

            return Ok("{}");
        }

        private static HttpResponseMessage Ok(string json) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
    }

    private sealed class CompareLockHandler : HttpMessageHandler
    {
        private static readonly Guid NameTypeId = CloudEntityCodes.NameTypeId;
        private readonly List<Guid> _uploads;
        private readonly Guid _rootFolderId;
        private readonly Guid _keepRemote;
        private readonly Guid _lockedRemote;
        private readonly byte[] _keepBytes;
        private readonly byte[] _lockedOld;

        public CompareLockHandler(
            List<Guid> uploads,
            Guid rootFolderId,
            Guid keepRemote,
            Guid lockedRemote,
            byte[] keepBytes,
            byte[] lockedOld)
        {
            _uploads = uploads;
            _rootFolderId = rootFolderId;
            _keepRemote = keepRemote;
            _lockedRemote = lockedRemote;
            _keepBytes = keepBytes;
            _lockedOld = lockedOld;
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
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                Guid? parentId = null;
                if (doc.RootElement.TryGetProperty("parentIds", out var parents)
                    && parents.ValueKind == JsonValueKind.Array
                    && parents.GetArrayLength() > 0)
                    parentId = parents[0].GetGuid();

                var list = new List<object>();
                if (parentId == _rootFolderId)
                {
                    list.Add(EntityJson(_keepRemote, "keep.bin"));
                    list.Add(EntityJson(_lockedRemote, "locked.bin"));
                }
                else if (doc.RootElement.TryGetProperty("ids", out var ids)
                         && ids.ValueKind == JsonValueKind.Array)
                {
                    foreach (var idEl in ids.EnumerateArray())
                    {
                        var id = idEl.GetGuid();
                        if (id == _keepRemote || id == _lockedRemote)
                            list.Add(new { id, hidden = false, code = "CloudFile" });
                    }
                }

                return Ok(JsonSerializer.Serialize(list));
            }

            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                var idText = path.Split('/').LastOrDefault() ?? "";
                if (Guid.TryParse(idText, out var id))
                {
                    if (id == _keepRemote)
                        return Bytes(_keepBytes);
                    if (id == _lockedRemote)
                        return Bytes(_lockedOld);
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                var match = System.Text.RegularExpressions.Regex.Match(
                    body,
                    @"name=EntityId\s+([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (match.Success && Guid.TryParse(match.Groups[1].Value, out var id))
                    _uploads.Add(id);
                return Ok("{}");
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
                var id = Guid.NewGuid();
                return Ok($"{{\"id\":\"{id}\"}}");
            }

            return Ok("{}");
        }

        private static object EntityJson(Guid id, string name) => new
        {
            id,
            code = CloudEntityCodes.CloudFile,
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

        private static HttpResponseMessage Bytes(byte[] bytes) =>
            new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

        private static HttpResponseMessage Ok(string json) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
    }
}

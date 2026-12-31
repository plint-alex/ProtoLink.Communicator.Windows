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
/// SRC1: a large-map pass that materializes a small sibling must keep the large-map
/// resume cursor on that large root’s own relative paths.
/// </summary>
[Trait("Category", "Offline")]
public class MappedSyncResumeSrc1SiblingCursorTests
{
    private static readonly Guid NameTypeId = CloudEntityCodes.NameTypeId;
    private const string LargeNested = "plru-nested";
    private const string SmallNested = "ut1-nested";

    [Fact]
    public async Task Reconcile_LargeMapMaterializesSmallSibling_DoesNotPersistSiblingPathsOnLargeCursor()
    {
        var large = CreateRoot("plru-large", LargeNested, bulkBound: 501);
        var small = CreateRoot("ut1-small", SmallNested, bulkBound: 0);
        try
        {
            foreach (var row in small.Store.GetAll(small.Mapping.Id))
                large.Store.Upsert(row);

            using var cts = new CancellationTokenSource();
            var handler = new SiblingCursorHandler(large, small)
            {
                CancelWhenListingFolderId = large.NestedFolderId,
                CancelCts = cts
            };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(large.Store, new CloudApiService(http)) { FileBytesEnabled = false };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => engine.ReconcileAllAsync(new[] { large.Mapping, small.Mapping }, cts.Token));

            var cursor = new MappedSyncResumeCursorStore(large.MetaDir).TryGetUnsettled(large.Mapping.Id);
            Assert.NotNull(cursor);
            Assert.False(cursor!.Complete);
            Assert.Equal(large.Mapping.Id, cursor.MappingId);
            Assert.DoesNotContain(SmallNested, cursor.SettledFolders);
            Assert.DoesNotContain(SmallNested, cursor.RelativePath);
            Assert.DoesNotContain(SmallNested + "/", cursor.RelativePath);
            Assert.True(
                string.IsNullOrEmpty(cursor.RelativePath)
                || cursor.RelativePath.StartsWith(LargeNested, StringComparison.Ordinal)
                || cursor.SettledFolders.Any(p =>
                    p.StartsWith(LargeNested, StringComparison.Ordinal) || p.StartsWith("bulk-", StringComparison.Ordinal)),
                "unfinished large-map cursor must name large-map relative paths");
            Assert.DoesNotContain(
                cursor.SettledFolders,
                p => p.Equals(SmallNested, StringComparison.Ordinal)
                     || p.StartsWith(SmallNested + "/", StringComparison.Ordinal));
            Assert.Null(large.Store.GetLastSyncUtc(large.Mapping.Id));
            Assert.True(
                handler.CountParent(large.Mapping.CloudFolderId) >= 1,
                "large-map root listing must run; sibling settle of \"\" must not skip it");

            handler.CancelWhenListingFolderId = null;
            handler.CancelCts = null;
            var resume = new SyncEngine(new JsonSyncMetadataStore(large.MetaDir), new CloudApiService(http))
            {
                FileBytesEnabled = false
            };
            await resume.ReconcileAllAsync(new[] { large.Mapping, small.Mapping });

            var after = new MappedSyncResumeCursorStore(large.MetaDir).TryGetUnsettled(large.Mapping.Id);
            if (after != null)
            {
                Assert.DoesNotContain(SmallNested, after.SettledFolders);
                Assert.DoesNotContain(SmallNested, after.RelativePath);
            }
        }
        finally
        {
            large.Cleanup();
            small.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_LeftoverSiblingCursor_DropsSiblingPathsAndFollowsLargeMapCloudMetaWalk()
    {
        var large = CreateRoot("plru-left", LargeNested, bulkBound: 501);
        var small = CreateRoot("ut1-left", SmallNested, bulkBound: 0);
        try
        {
            foreach (var row in small.Store.GetAll(small.Mapping.Id))
                large.Store.Upsert(row);

            new MappedSyncResumeCursorStore(large.MetaDir).Save(new MappedSyncResumeCursor
            {
                MappingId = large.Mapping.Id,
                Step = MappedSyncPipelineStep.CloudMeta,
                RelativePath = SmallNested,
                SettledFolders = new List<string> { "", SmallNested },
                Complete = false
            });

            using var cts = new CancellationTokenSource();
            var handler = new SiblingCursorHandler(large, small)
            {
                CancelWhenListingFolderId = large.NestedFolderId,
                CancelCts = cts
            };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var sawLargeCloudMeta = false;
            var leftoverOnCursorDuringWalk = false;
            var cursorFollowedWalk = false;
            var engine = new SyncEngine(large.Store, new CloudApiService(http))
            {
                FileBytesEnabled = false,
                OnLiveStatus = status =>
                {
                    if (!string.Equals(status.FolderName, large.Mapping.CloudFolderName, StringComparison.Ordinal))
                        return;
                    if (status.Step != MappedSyncPipelineStep.CloudMeta)
                        return;
                    var rel = status.RelativePath ?? "";
                    if (rel.IndexOf(LargeNested, StringComparison.Ordinal) < 0)
                        return;
                    sawLargeCloudMeta = true;
                    var live = new MappedSyncResumeCursorStore(large.MetaDir).TryGetUnsettled(large.Mapping.Id);
                    if (live == null)
                        return;
                    if (live.SettledFolders.Contains(SmallNested, StringComparer.Ordinal)
                        || (live.RelativePath ?? "").IndexOf(SmallNested, StringComparison.Ordinal) >= 0)
                        leftoverOnCursorDuringWalk = true;
                    if ((live.RelativePath ?? "").IndexOf(LargeNested, StringComparison.Ordinal) >= 0)
                        cursorFollowedWalk = true;
                    else
                        cursorFollowedWalk = false;
                }
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => engine.ReconcileAllAsync(new[] { large.Mapping, small.Mapping }, cts.Token));

            var cursor = new MappedSyncResumeCursorStore(large.MetaDir).TryGetUnsettled(large.Mapping.Id);
            Assert.NotNull(cursor);
            Assert.False(cursor!.Complete);
            Assert.Equal(large.Mapping.Id, cursor.MappingId);
            Assert.DoesNotContain(SmallNested, cursor.SettledFolders);
            Assert.DoesNotContain(SmallNested, cursor.RelativePath);
            Assert.True(sawLargeCloudMeta, "large-map CloudMeta status must name this root’s nested folder");
            Assert.False(leftoverOnCursorDuringWalk, "leftover sibling paths must leave the large-map cursor before CloudMeta walk");
            Assert.True(
                cursorFollowedWalk,
                "while large-map CloudMeta status names a nested folder, that cursor relativePath must already name that folder");
            Assert.Null(large.Store.GetLastSyncUtc(large.Mapping.Id));
        }
        finally
        {
            large.Cleanup();
            small.Cleanup();
        }
    }

    [Fact]
    public void Source_WalkRemoteCursorWritesCheckMappingId()
    {
        var resume = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.Resume.cs"));
        Assert.Contains("ActiveCursorOwns", resume);
        Assert.Contains("RepairCursorForMapping", resume);
        Assert.Contains("PersistCloudMetaWalkCursor", resume);

        var engine = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.cs"));
        Assert.Contains("PersistCloudMetaWalkCursor(mappingId", engine);
        Assert.Contains("MarkWalkFolderSettled(mappingId", engine);
        Assert.Contains("NotifyRootPipelineStepAsync(mapping, MappedSyncPipelineStep.LocalStore)", engine);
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

    private static RootFx CreateRoot(string tag, string nestedName, int bulkBound)
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-src1-sib-" + tag + "-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-src1-sib-meta-" + tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        Directory.CreateDirectory(Path.Combine(root, nestedName));
        File.WriteAllText(Path.Combine(root, nestedName, "leaf.txt"), "leaf-" + tag);

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var nestedFolderId = Guid.NewGuid();
        var nestedFileId = Guid.NewGuid();
        var bulk = new List<(Guid Id, string Name)>();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = nestedFolderId,
            ParentRemoteId = cloudFolderId,
            RelativePath = nestedName,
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
            RelativePath = nestedName + "/leaf.txt",
            IsFolder = false,
            SizeBytes = ("leaf-" + tag).Length,
            ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("leaf-" + tag)),
            RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
            SyncPhase = CloudItemSyncStatus.PhaseSynced
        });

        for (var i = 0; i < bulkBound; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            var id = Guid.NewGuid();
            bulk.Add((id, name));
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
                CloudFolderName = tag
            },
            nestedFolderId,
            nestedFileId,
            nestedName,
            "leaf-" + tag,
            bulk);
    }

    private sealed class RootFx
    {
        public RootFx(
            string root,
            string metaDir,
            JsonSyncMetadataStore store,
            SyncMappingInfo mapping,
            Guid nestedFolderId,
            Guid nestedFileId,
            string nestedName,
            string leafBody,
            IReadOnlyList<(Guid Id, string Name)> bulk)
        {
            Root = root;
            MetaDir = metaDir;
            Store = store;
            Mapping = mapping;
            NestedFolderId = nestedFolderId;
            NestedFileId = nestedFileId;
            NestedName = nestedName;
            LeafBody = leafBody;
            Bulk = bulk;
        }

        public string Root { get; }
        public string MetaDir { get; }
        public JsonSyncMetadataStore Store { get; }
        public SyncMappingInfo Mapping { get; }
        public Guid NestedFolderId { get; }
        public Guid NestedFileId { get; }
        public string NestedName { get; }
        public string LeafBody { get; }
        public IReadOnlyList<(Guid Id, string Name)> Bulk { get; }

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class SiblingCursorHandler : HttpMessageHandler
    {
        private readonly RootFx[] _roots;
        private readonly Dictionary<Guid, int> _parentCounts = new();

        public SiblingCursorHandler(params RootFx[] roots) => _roots = roots;

        public Guid? CancelWhenListingFolderId { get; set; }
        public CancellationTokenSource? CancelCts { get; set; }

        public int CountParent(Guid parentId)
        {
            lock (_parentCounts)
                return _parentCounts.TryGetValue(parentId, out var n) ? n : 0;
        }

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

                if (parentId is Guid pid)
                {
                    lock (_parentCounts)
                    {
                        _parentCounts.TryGetValue(pid, out var n);
                        _parentCounts[pid] = n + 1;
                    }

                    if (CancelWhenListingFolderId is Guid cancelId && cancelId == pid)
                    {
                        CancelCts?.Cancel();
                        cancellationToken.ThrowIfCancellationRequested();
                        throw new OperationCanceledException();
                    }
                }

                var skip = doc.RootElement.TryGetProperty("skip", out var skipEl) && skipEl.TryGetInt32(out var s)
                    ? s
                    : 0;
                var take = doc.RootElement.TryGetProperty("take", out var takeEl) && takeEl.TryGetInt32(out var t)
                    ? t
                    : int.MaxValue;

                if (parentId == null
                    && doc.RootElement.TryGetProperty("ids", out var ids)
                    && ids.ValueKind == JsonValueKind.Array)
                    return Task.FromResult(GetEntitiesByIds(ids, skip, take));

                return Task.FromResult(Page(GetEntitiesList(parentId), skip, take));
            }

            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                var idText = path.Split('/').LastOrDefault() ?? "";
                if (Guid.TryParse(idText, out var id))
                {
                    var root = _roots.FirstOrDefault(r => r.NestedFileId == id);
                    if (root != null)
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(root.LeafBody))
                        });
                    }
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("x"))
                });
            }

            if (OfflineAddEntitiesStub.IsAddEntitiesPath(path))
            {
                var body = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? "";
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

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
        }

        private HttpResponseMessage GetEntitiesByIds(JsonElement ids, int skip, int take)
        {
            var list = new List<object>();
            foreach (var el in ids.EnumerateArray())
            {
                if (!el.TryGetGuid(out var id))
                    continue;
                var root = _roots.FirstOrDefault(r =>
                    r.NestedFolderId == id
                    || r.NestedFileId == id
                    || r.Bulk.Any(b => b.Id == id));
                if (root == null)
                    continue;
                if (id == root.NestedFolderId)
                    list.Add(EntityJson(id, CloudEntityCodes.CloudFolder, root.NestedName));
                else if (id == root.NestedFileId)
                    list.Add(EntityJson(id, CloudEntityCodes.CloudFile, "leaf.txt"));
                else
                {
                    var bulk = root.Bulk.First(b => b.Id == id);
                    list.Add(EntityJson(id, CloudEntityCodes.CloudFile, bulk.Name));
                }
            }

            return Page(list, skip, take);
        }

        private List<object> GetEntitiesList(Guid? parentId)
        {
            var list = new List<object>();
            var root = parentId is Guid pid
                ? _roots.FirstOrDefault(r => r.Mapping.CloudFolderId == pid || r.NestedFolderId == pid)
                : null;
            if (root != null && parentId == root.Mapping.CloudFolderId)
                list.Add(EntityJson(root.NestedFolderId, CloudEntityCodes.CloudFolder, root.NestedName));
            else if (root != null && parentId == root.NestedFolderId)
                list.Add(EntityJson(root.NestedFileId, CloudEntityCodes.CloudFile, "leaf.txt"));
            return list;
        }

        private static HttpResponseMessage Page(List<object> list, int skip, int take)
        {
            IEnumerable<object> page = list.Skip(Math.Max(0, skip));
            if (take > 0 && take < int.MaxValue)
                page = page.Take(take);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(page.ToList()), Encoding.UTF8, "application/json")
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

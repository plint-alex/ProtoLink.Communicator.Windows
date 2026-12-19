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
/// MSC3: AutoPush under a mapped folder uploads Agents queue paths and still stamps LastSync.
/// </summary>
[Trait("Category", "Offline")]
public class SyncAutopushAgentsChurnTests
{
    [Fact]
    public void ShouldSkipLocalPush_IsFalse_ForMappedAgentsPaths()
    {
        Assert.False(AgentsRoleQueuePaths.ShouldSkipLocalPush(
            "Protolink.ru/Agents/roles/frontend-developer/todo/P0-x/index.html"));
        Assert.False(AgentsRoleQueuePaths.ShouldSkipLocalPush("Protolink.ru/Agents"));
        Assert.False(AgentsRoleQueuePaths.ShouldSkipLocalPush(
            "Protolink.ru/Agents/inbox/todo/ask/index.html"));
        Assert.False(AgentsRoleQueuePaths.ShouldSkipLocalPush("notes/keep.txt"));
        Assert.False(AgentsRoleQueuePaths.ShouldSkipLocalPush(
            "Protolink.ru/Agents/docs/ops/index.html"));
        Assert.True(AgentsRoleQueuePaths.IsForcePruneProtected(
            "Protolink.ru/Agents/roles/frontend-developer/todo/P0-x/index.html"));
        Assert.True(AgentsRoleQueuePaths.IsUnderAgentsTree("Protolink.ru/Agents"));
    }

    [Fact]
    public async Task PushLocal_AgentsQueueChurn_Uploads_AndStampsLastSync()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-agents-churn-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-agents-churn-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);

        var keepDir = Path.Combine(root, "notes");
        Directory.CreateDirectory(keepDir);
        var keepFile = Path.Combine(keepDir, "keep.txt");
        File.WriteAllText(keepFile, "stable-keep");

        var agentsTask = Path.Combine(
            root, "Protolink.ru", "Agents", "roles", "frontend-developer", "todo",
            "P0-churn-task", "index.html");
        Directory.CreateDirectory(Path.GetDirectoryName(agentsTask)!);
        File.WriteAllText(agentsTask, "agents-v1");

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var keepRemote = Guid.NewGuid();
        var store = new JsonSyncMetadataStore(metaDir);
        // Warm meta (non-empty, has a file) so push does not upgrade to full reconcile.
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = Guid.NewGuid(),
            ParentRemoteId = cloudFolderId,
            RelativePath = "notes",
            IsFolder = true,
            SizeBytes = 0
        });
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = keepRemote,
            ParentRemoteId = cloudFolderId,
            RelativePath = "notes/keep.txt",
            IsFolder = false,
            SizeBytes = Encoding.UTF8.GetByteCount("stable-keep"),
            ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("stable-keep"))
        });

        var creates = new List<string>();
        using var http = new HttpClient(new CaptureCreateHandler(creates))
        {
            BaseAddress = new Uri("http://sync-test.local/")
        };
        var engine = new SyncEngine(store, new CloudApiService(http));
        var mapping = new SyncMappingInfo
        {
            Id = mappingId,
            CloudFolderId = cloudFolderId,
            LocalRootPath = root
        };

        File.WriteAllText(agentsTask, "agents-v2");
        var applied = await engine.PushLocalChangesAsync(new[] { mapping });
        Assert.True(applied > 0, "MSC3 AutoPush must upload mapped Agents queue paths");
        Assert.Contains(store.GetAll(mappingId), m =>
            m.RelativePath.Replace('\\', '/').Contains("P0-churn-task", StringComparison.OrdinalIgnoreCase));

        // Subsequent churn still stamps LastSync (budget class stays in the cancel test).
        for (var i = 0; i < 2; i++)
        {
            File.WriteAllText(agentsTask, "agents-v" + (i + 3));
            await engine.PushLocalChangesAsync(new[] { mapping });
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(metaDir, "cloud-sync-metadata.json")));
        Assert.True(doc.RootElement.GetProperty("LastSync").TryGetProperty(mappingId, out _));

        var snap = SyncEngine.SnapshotFs(root, computeContentHashes: true);
        Assert.Contains(snap, e => !e.IsFolder && e.RelativePath.Replace('\\', '/') == "notes/keep.txt");
        Assert.Contains(snap, e => e.RelativePath.Contains("P0-churn-task", StringComparison.OrdinalIgnoreCase));

        try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        try { Directory.Delete(metaDir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task PushLocal_BudgetCancel_DoesNotStampLastSync_WhenUnsetRemain()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-push-budget-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-push-budget-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        File.WriteAllText(Path.Combine(root, "dirty.txt"), "dirty-v2-longer");
        File.WriteAllText(Path.Combine(root, "unset-msc3-test.txt"), "unset-local-only");

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var dirtyRemote = Guid.NewGuid();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = dirtyRemote,
            ParentRemoteId = cloudFolderId,
            RelativePath = "dirty.txt",
            IsFolder = false,
            SizeBytes = 1,
            ContentHash = "aa"
        });

        using var http = new HttpClient(new HangAddFileHandler())
        {
            BaseAddress = new Uri("http://sync-test.local/")
        };
        var engine = new SyncEngine(store, new CloudApiService(http));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.PushLocalChangesAsync(
                new[]
                {
                    new SyncMappingInfo
                    {
                        Id = mappingId,
                        CloudFolderId = cloudFolderId,
                        LocalRootPath = root
                    }
                },
                cts.Token));

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(metaDir, "cloud-sync-metadata.json")));
        var lastSync = doc.RootElement.GetProperty("LastSync");
        Assert.False(
            lastSync.TryGetProperty(mappingId, out _),
            "Budget cancel must not stamp LastSync while mapped files stay unset");

        try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        try { Directory.Delete(metaDir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task PushLocal_LockedFile_DoesNotAbortSiblingUpload()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-push-lock-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-push-lock-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        var lockedPath = Path.Combine(root, "locked-msc3-test.bin");
        var siblingPath = Path.Combine(root, "sibling-msc3-test.txt");
        File.WriteAllBytes(lockedPath, new byte[] { 1, 2, 3, 4 });
        File.WriteAllText(siblingPath, "sibling-ok");

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = Guid.NewGuid(),
            ParentRemoteId = cloudFolderId,
            RelativePath = "keep-folder",
            IsFolder = true,
            SizeBytes = 0
        });
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = Guid.NewGuid(),
            ParentRemoteId = cloudFolderId,
            RelativePath = "keep-folder/keep.txt",
            IsFolder = false,
            SizeBytes = 1,
            ContentHash = "aa"
        });
        Directory.CreateDirectory(Path.Combine(root, "keep-folder"));
        File.WriteAllText(Path.Combine(root, "keep-folder", "keep.txt"), "k");

        var creates = new List<string>();
        using var http = new HttpClient(new CaptureCreateHandler(creates))
        {
            BaseAddress = new Uri("http://sync-test.local/")
        };
        var engine = new SyncEngine(store, new CloudApiService(http));
        var mapping = new SyncMappingInfo
        {
            Id = mappingId,
            CloudFolderId = cloudFolderId,
            LocalRootPath = root
        };

        using (new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var applied = await engine.PushLocalChangesAsync(new[] { mapping });
            Assert.True(applied > 0, "Locked leftover file must not abort sibling AutoPush uploads");
            Assert.Contains(store.GetAll(mappingId), m =>
                m.RelativePath.Replace('\\', '/').Equals("sibling-msc3-test.txt", StringComparison.OrdinalIgnoreCase));
        }

        try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        try { Directory.Delete(metaDir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task SynchronizeAll_UploadsUnsetAgentsLeftover_BeforeReconcileWalk()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-syncall-left-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-syncall-left-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        var keepDir = Path.Combine(root, "notes");
        Directory.CreateDirectory(keepDir);
        File.WriteAllText(Path.Combine(keepDir, "keep.txt"), "stable-keep");
        var leftover = Path.Combine(
            root, "Agents", "roles", "frontend-developer", "progress",
            "P1-msc3-leftover-test", "index.html");
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        File.WriteAllText(leftover, "leftover-v1");

        var cloudFolderId = Guid.NewGuid();
        var mappingId = cloudFolderId.ToString("N");
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = Guid.NewGuid(),
            ParentRemoteId = cloudFolderId,
            RelativePath = "notes",
            IsFolder = true,
            SizeBytes = 0
        });
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = Guid.NewGuid(),
            ParentRemoteId = cloudFolderId,
            RelativePath = "notes/keep.txt",
            IsFolder = false,
            SizeBytes = Encoding.UTF8.GetByteCount("stable-keep"),
            ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("stable-keep"))
        });

        var creates = new List<string>();
        using var http = new HttpClient(new CaptureCreateHandler(creates))
        {
            BaseAddress = new Uri("http://sync-test.local/")
        };
        var sync = new CloudFolderSynchronizer(new CloudApiService(http), store);
        var mapping = new CloudSyncMapping
        {
            CloudFolderId = cloudFolderId,
            LocalPath = root,
            CloudFolderName = "plru-leftover-test"
        };

        var ok = await sync.SynchronizeAllAsync(
            new[] { mapping },
            _ => { },
            null);
        Assert.True(ok);
        Assert.Contains(store.GetAll(mappingId), m =>
            m.RelativePath.Replace('\\', '/').Contains("P1-msc3-leftover-test", StringComparison.OrdinalIgnoreCase));

        try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        try { Directory.Delete(metaDir, recursive: true); } catch { /* ignore */ }
    }

    private sealed class CaptureCreateHandler : HttpMessageHandler
    {
        private readonly List<string> _names;

        public CaptureCreateHandler(List<string> names) => _names = names;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("AddEntities", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                _names.Add(body);
                var ids = new List<string>();
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (doc.RootElement.TryGetProperty("items", out var items)
                    && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        if (item.TryGetProperty("tempId", out var t) && t.TryGetGuid(out var g))
                            ids.Add(g.ToString());
                        else
                            ids.Add(Guid.NewGuid().ToString());
                    }
                }

                if (ids.Count == 0)
                    ids.Add(Guid.NewGuid().ToString());
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"ids\":[" + string.Join(",", ids.Select(id => $"\"{id}\"")) + "]}",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase)
                || path.Contains("addValue", StringComparison.OrdinalIgnoreCase)
                || path.Contains("AddValue", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                _names.Add(body);
                var id = Guid.NewGuid();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"id\":\"{id}\"}}", Encoding.UTF8, "application/json")
                };
            }

            if (path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                };
            }

            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content == null
                    ? "{}"
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                // AT-MHC AutoPush by-id confirm: echo requested ids so a listing-miss fake
                // does not prune warm keep files as hidden.
                if (doc.RootElement.TryGetProperty("ids", out var ids)
                    && ids.ValueKind == JsonValueKind.Array
                    && ids.GetArrayLength() > 0)
                {
                    var list = new List<object>();
                    foreach (var idEl in ids.EnumerateArray())
                    {
                        if (!idEl.TryGetGuid(out var id)) continue;
                        list.Add(new
                        {
                            id,
                            code = "keep.txt",
                            typeEntityId = CloudEntityCodes.TypeCloudFileId,
                            version = 1
                        });
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[]", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class HangAddFileHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        }
    }
}

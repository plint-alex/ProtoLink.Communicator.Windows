using System.Collections.ObjectModel;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Notes map Soft Ready RemoteId collapse (tip 1.1.26): same-named Agents role
/// <c>instructions</c> leaves must not share one RemoteId; Soft Ready/MergeListing must not throw.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMetaRemoteIdCollapseTests
{
    [Fact]
    public void WouldCollapse_SameRemoteId_DifferentPaths_True()
    {
        var id = Guid.Parse("45103757-b713-4304-a6d7-b81339f96869");
        var mapping = "756506b1fe6541218bc4448acc5c3b16";
        var existing = new[]
        {
            new SyncItemMeta
            {
                MappingId = mapping,
                RemoteId = id,
                RelativePath = "protolink.ru/agents/roles/frontend-developer/instructions",
                IsFolder = true
            }
        };
        Assert.True(SyncMetaRemoteIdUniqueness.WouldCollapse(
            existing,
            mapping,
            "protolink.ru/agents/roles/owner/instructions",
            id));
        Assert.False(SyncMetaRemoteIdUniqueness.WouldCollapse(
            existing,
            mapping,
            "protolink.ru/agents/roles/frontend-developer/instructions",
            id));
    }

    [Fact]
    public void HasCollapsedRemoteIds_DetectsDuplicateRemoteId()
    {
        var id = Guid.NewGuid();
        var items = new[]
        {
            new SyncItemMeta { RemoteId = id, RelativePath = "a/instructions", IsFolder = true },
            new SyncItemMeta { RemoteId = id, RelativePath = "b/instructions", IsFolder = true }
        };
        Assert.True(SyncMetaRemoteIdUniqueness.HasCollapsedRemoteIds(items));
        Assert.False(SyncMetaRemoteIdUniqueness.HasCollapsedRemoteIds(new[]
        {
            new SyncItemMeta { RemoteId = Guid.NewGuid(), RelativePath = "a/instructions", IsFolder = true },
            new SyncItemMeta { RemoteId = Guid.NewGuid(), RelativePath = "b/instructions", IsFolder = true }
        }));
    }

    [Fact]
    public void ConflictingRows_ListsGhostPeersForMsr1Release()
    {
        var id = Guid.Parse("45103757-b713-4304-a6d7-b81339f96869");
        var mapping = "map-msr1";
        var existing = new[]
        {
            new SyncItemMeta
            {
                MappingId = mapping,
                RemoteId = id,
                RelativePath = "old/ghost.txt",
                IsFolder = false
            },
            new SyncItemMeta
            {
                MappingId = mapping,
                RemoteId = Guid.NewGuid(),
                RelativePath = "other.txt",
                IsFolder = false
            }
        };
        var peers = SyncMetaRemoteIdUniqueness.ConflictingRows(
            existing, mapping, "new/path.txt", id);
        Assert.Single(peers);
        Assert.Equal("old/ghost.txt", peers[0].RelativePath);
        Assert.Empty(SyncMetaRemoteIdUniqueness.ConflictingRows(
            existing, mapping, "old/ghost.txt", id));
    }

    [Fact]
    public void ResolveCreateParentId_MissingParent_ReturnsNull_TopLevelUsesRoot()
    {
        var root = Guid.Parse("756506b1-fe65-4121-8bc4-448acc5c3b16");
        Assert.Equal(root, SyncMetaRemoteIdUniqueness.ResolveCreateParentId(root, "", null));
        Assert.Null(SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
            root, "protolink.ru/agents/roles/frontend-developer", null));
        var parent = Guid.NewGuid();
        Assert.Equal(parent, SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
            root, "protolink.ru/agents/roles/frontend-developer", parent));
    }

    /// <summary>
    /// Flatten-to-root regression: nested rename/create must never fall back to map root
    /// when parent meta is missing (?? CloudFolderId hoist class).
    /// </summary>
    [Fact]
    public void ResolveCreateParentId_NestedMissing_DoesNotHoistToMapRoot()
    {
        var root = Guid.Parse("756506b1-fe65-4121-8bc4-448acc5c3b16");
        Assert.Null(SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
            root, "child/nested", null));
        // Empty Guid pending must not count as resolved parent (would hoist to root if coerced).
        Assert.Null(SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
            root, "child/nested", Guid.Empty));
        Assert.Null(SyncMetaRemoteIdUniqueness.ResolveCreateParentId(
            root, "child", Guid.Empty));
    }

    [Fact]
    public void BuildSoftReadyRows_DuplicateRemoteId_RefusesPaint()
    {
        var parent = Guid.Parse("756506b1-fe65-4121-8bc4-448acc5c3b16");
        var phantom = Guid.Parse("45103757-b713-4304-a6d7-b81339f96869");
        var kids = new[]
        {
            new SyncItemMeta
            {
                RemoteId = phantom,
                ParentRemoteId = parent,
                RelativePath = "protolink.ru/agents/roles/frontend-developer/instructions",
                IsFolder = true
            },
            new SyncItemMeta
            {
                RemoteId = phantom,
                ParentRemoteId = parent,
                RelativePath = "protolink.ru/agents/roles/owner/instructions",
                IsFolder = true
            }
        };
        Assert.Empty(CloudInteractiveListing.BuildSoftReadyRows(parent, kids, maxRows: 80));
    }

    [Fact]
    public void DedupeByIdKeepOrder_KeepsFirst_NoThrowOnMergeShape()
    {
        var id = Guid.Parse("45103757-b713-4304-a6d7-b81339f96869");
        var fresh = new List<CloudItemViewModel>
        {
            new() { Id = id, Name = "instructions-a", IsFolder = true },
            new() { Id = id, Name = "instructions-b", IsFolder = true },
            new() { Id = Guid.NewGuid(), Name = "other", IsFolder = true }
        };
        var deduped = CloudInteractiveListing.DedupeByIdKeepOrder(fresh, x => x.Id);
        Assert.Equal(2, deduped.Count);
        Assert.Equal("instructions-a", deduped[0].Name);

        // Simulate MergeListing insert loop with duplicates — must not throw after dedupe.
        var items = new ObservableCollection<CloudItemViewModel>();
        foreach (var want in deduped)
        {
            var currentIndex = -1;
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i].Id == want.Id)
                {
                    currentIndex = i;
                    break;
                }
            }

            if (currentIndex < 0)
                items.Insert(items.Count, want);
        }

        Assert.Equal(2, items.Count);
    }

    [Fact]
    public void AgentsRoleQueuePaths_UploadsRoleInstructions_NotOnlyQueues()
    {
        Assert.False(AgentsRoleQueuePaths.ShouldSkipLocalPush(
            "Protolink.ru/Agents/roles/frontend-developer/instructions"));
        Assert.False(AgentsRoleQueuePaths.ShouldSkipLocalPush(
            "Protolink.ru/Agents/roles/owner/instructions/index.html"));
        Assert.False(AgentsRoleQueuePaths.ShouldSkipLocalPush(
            "Protolink.ru/Agents/roles/_shared/agent-bootstrap/index.html"));
        Assert.False(AgentsRoleQueuePaths.ShouldSkipLocalPush(
            "Protolink.ru/Agents/docs/ops/index.html"));
        Assert.True(AgentsRoleQueuePaths.IsForcePruneProtected(
            "Protolink.ru/Agents/roles/frontend-developer/instructions/index.html"));
    }

    [Fact]
    public async Task PushLocal_OrphanRoleInstructions_DoNotCollapseRemoteIds()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-remoteid-collapse-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-remoteid-collapse-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);

        // Same leaf name under different role parents (live MyNotesFolder collapse signature).
        foreach (var role in new[] { "frontend-developer", "owner" })
        {
            var dir = Path.Combine(root, "Protolink.ru", "Agents", "roles", role, "instructions");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "index.html"), "role-instructions-" + role);
        }

        // Stable non-Agents file so push has something honest to do if warm.
        var keepDir = Path.Combine(root, "notes");
        Directory.CreateDirectory(keepDir);
        File.WriteAllText(Path.Combine(keepDir, "keep.txt"), "keep");

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var keepRemote = Guid.NewGuid();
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
            RemoteId = keepRemote,
            ParentRemoteId = cloudFolderId,
            RelativePath = "notes/keep.txt",
            IsFolder = false,
            SizeBytes = 4,
            ContentHash = ContentHashUtil.Sha256Hex(System.Text.Encoding.UTF8.GetBytes("keep"))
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

        await engine.PushLocalChangesAsync(new[] { mapping });

        var meta = store.GetAll(mappingId);
        Assert.False(SyncMetaRemoteIdUniqueness.HasCollapsedRemoteIds(meta));
        Assert.Contains(meta, m => m.RelativePath.Replace('\\', '/').Contains(
            "frontend-developer/instructions", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(meta, m => m.RelativePath.Replace('\\', '/').Contains(
            "owner/instructions", StringComparison.OrdinalIgnoreCase));

        try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        try { Directory.Delete(metaDir, recursive: true); } catch { /* ignore */ }
    }

    private sealed class CaptureCreateHandler : HttpMessageHandler
    {
        private readonly List<string> _creates;

        public CaptureCreateHandler(List<string> creates) => _creates = creates;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("AddEntities", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                _creates.Add(body);
                var ids = EchoTempIds(body);
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"ids\":[" + string.Join(",", ids.Select(id => $"\"{id}\"")) + "]}",
                        System.Text.Encoding.UTF8,
                        "application/json")
                };
            }

            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                _creates.Add(body);
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $"{{\"id\":\"{Guid.NewGuid()}\"}}",
                        System.Text.Encoding.UTF8,
                        "application/json")
                };
            }

            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
            };
        }

        private static List<Guid> EchoTempIds(string body)
        {
            var ids = new List<Guid>();
            using var doc = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            if (doc.RootElement.TryGetProperty("items", out var items)
                && items.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (item.TryGetProperty("tempId", out var t) && t.TryGetGuid(out var g))
                        ids.Add(g);
                    else if (item.TryGetProperty("TempId", out var t2) && t2.TryGetGuid(out var g2))
                        ids.Add(g2);
                    else
                        ids.Add(Guid.NewGuid());
                }
            }

            if (ids.Count == 0)
                ids.Add(Guid.NewGuid());
            return ids;
        }
    }
}

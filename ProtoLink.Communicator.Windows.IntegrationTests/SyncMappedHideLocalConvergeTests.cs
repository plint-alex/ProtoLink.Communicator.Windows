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
/// AT-MHC: mapped CloudFile hide omits the child from parent GetEntities.
/// Ordinary full Sync must prune local + meta; AutoPush must not resurrect.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMappedHideLocalConvergeTests
{
    private static readonly Guid NameTypeId = CloudEntityCodes.NameTypeId;

    public SyncMappedHideLocalConvergeTests() => DeletedLocalMirrorTombstones.ClearForTests();

    [Fact]
    public void RemoteRemoved_WhenMetaRemoteIdAbsentFromParentWalkAfterHide()
    {
        var hiddenId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var meta = new SyncItemMeta
        {
            MappingId = "m",
            RemoteId = hiddenId,
            ParentRemoteId = parentId,
            RelativePath = "at_fic1_leaf_files_only_test/readme_test.txt",
            SizeBytes = 17
        };
        var changes = new RemoteChangeClassifier().Classify(
            new[] { meta },
            Array.Empty<RemoteLocated>(),
            new HashSet<Guid> { hiddenId },
            new HashSet<string>());
        Assert.Single(changes.OfType<RemoteChange.Removed>());
    }

    [Fact]
    public async Task Reconcile_HiddenCloudFileOmittedFromParentWalk_PrunesLocalAndMeta()
    {
        var fx = HideFixture.Create(writeHiddenLocal: true, writeMissingSiblingLocal: false);
        try
        {
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.False(File.Exists(fx.HiddenFullPath), "AT-MHC-1: local hidden file must leave disk");
            Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.HiddenFileId);
            Assert.True(Directory.Exists(fx.ParentFullPath), "AT-MHC-3: parent folder stays");
            Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.ParentFolderId && m.IsFolder);
            Assert.True(File.Exists(fx.KeepFullPath));
            Assert.Equal(0, fx.Handler.AddEntityCalls);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_MissingLocalPathDuringHidePrune_SoftFailsAndContinues()
    {
        var fx = HideFixture.Create(writeHiddenLocal: false, writeMissingSiblingLocal: false);
        try
        {
            var missingSiblingId = Guid.NewGuid();
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = missingSiblingId,
                ParentRemoteId = fx.ParentFolderId,
                RelativePath = "at_fic1_leaf_files_only_test/gone_sibling.txt",
                IsFolder = false,
                SizeBytes = 4,
                ContentHash = "abcd",
                RemoteUpdateTime = DateTime.UtcNow.AddHours(-1)
            });

            var ex = await Record.ExceptionAsync(() => fx.Engine.ReconcileAllAsync(new[] { fx.Mapping }));
            Assert.Null(ex);
            Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.HiddenFileId);
            Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == missingSiblingId);
            Assert.True(File.Exists(fx.KeepFullPath), "AT-MHC-4: sibling keep file continues");
            Assert.True(Directory.Exists(fx.ParentFullPath));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task AutoPush_AfterHide_DoesNotResurrectFromLeftoverDisk()
    {
        var fx = HideFixture.Create(writeHiddenLocal: true, writeMissingSiblingLocal: false);
        try
        {
            await fx.Engine.PushLocalChangesAsync(new[] { fx.Mapping });

            Assert.Equal(0, fx.Handler.AddEntityCalls);
            Assert.Equal(0, fx.Handler.AddEntitiesCalls);
            Assert.False(File.Exists(fx.HiddenFullPath), "AT-MHC-1: AutoPush must prune hidden mapped CloudFiles when full Sync walk is unfinished");
            Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.HiddenFileId);
            Assert.True(File.Exists(fx.KeepFullPath), "Cloud-visible sibling file must stay local");
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task AutoPush_AfterPruneDroppedMeta_DoesNotRecreateHiddenCloudFile()
    {
        var fx = HideFixture.Create(writeHiddenLocal: true, writeMissingSiblingLocal: false);
        try
        {
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });
            File.WriteAllText(fx.HiddenFullPath, "fic1-hidden-body");
            await fx.Engine.PushLocalChangesAsync(new[] { fx.Mapping });

            Assert.Equal(0, fx.Handler.AddEntityCalls);
            Assert.Equal(0, fx.Handler.AddEntitiesCalls);
            Assert.DoesNotContain(
                fx.Store.GetAll(fx.Mapping.Id),
                m => string.Equals(m.RelativePath, "at_fic1_leaf_files_only_test/readme_test.txt", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_EmptyRootListing_DoesNotPruneCloudVisibleSiblings()
    {
        var fx = HideFixture.Create(writeHiddenLocal: true, writeMissingSiblingLocal: false);
        try
        {
            fx.Handler.EmptyRootListing = true;
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(Directory.Exists(fx.ParentFullPath), "Cloud-visible parent folder must stay local");
            Assert.True(File.Exists(fx.KeepFullPath), "Cloud-visible sibling file must stay local");
            Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.ParentFolderId && m.IsFolder);
            Assert.False(File.Exists(fx.HiddenFullPath), "by-id omit still prunes the hidden CloudFile");
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_MissingLocalCloudVisibleFolder_DoesNotRematerialize_Ndr1()
    {
        var fx = HideFixture.Create(writeHiddenLocal: false, writeMissingSiblingLocal: false);
        try
        {
            Directory.Delete(fx.ParentFullPath, recursive: true);
            File.Delete(fx.KeepFullPath);
            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.False(Directory.Exists(fx.ParentFullPath), "NDR1: previously landed Cloud-visible folder delete must stay gone");
            Assert.False(File.Exists(fx.KeepFullPath), "NDR1: previously landed Cloud-visible file delete must stay gone");
            Assert.True(fx.Handler.DeleteEntityCalls >= 1);
            Assert.True(fx.Store.Tombstones.Contains(fx.Mapping.Id, "at_fic1_leaf_files_only_test", fx.ParentFolderId));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_CollapsedMetaAfterVisibleWipe_RematerializesCloudKids()
    {
        var fx = HideFixture.Create(writeHiddenLocal: false, writeMissingSiblingLocal: false);
        try
        {
            Directory.Delete(fx.ParentFullPath, recursive: true);
            File.Delete(fx.KeepFullPath);
            fx.Store.Delete(fx.Mapping.Id, "at_fic1_leaf_files_only_test");
            fx.Store.Delete(fx.Mapping.Id, "keep.txt");
            Assert.Single(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.StayFolderId);

            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(Directory.Exists(fx.ParentFullPath), "ordinary Sync rematerializes Cloud-visible folder after meta collapse");
            Assert.True(File.Exists(fx.KeepFullPath), "ordinary Sync rematerializes Cloud-visible file after meta collapse");
            Assert.True(Directory.Exists(fx.StayFullPath), "surviving sibling folder stays");
            Assert.Equal(0, fx.Handler.DeleteEntityCalls);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task AutoPush_ByIdOmitsCloudVisibleFolder_DoesNotPruneListedSibling()
    {
        var fx = HideFixture.Create(writeHiddenLocal: true, writeMissingSiblingLocal: false);
        try
        {
            fx.Handler.ByIdOmitIds.Add(fx.ParentFolderId);
            fx.Handler.ByIdOmitIds.Add(fx.KeepFileId);
            await fx.Engine.PushLocalChangesAsync(new[] { fx.Mapping });

            Assert.True(Directory.Exists(fx.ParentFullPath), "parent listing still shows Cloud-visible folder");
            Assert.True(File.Exists(fx.KeepFullPath), "parent listing still shows Cloud-visible file");
            Assert.True(Directory.Exists(fx.StayFullPath));
            Assert.False(File.Exists(fx.HiddenFullPath), "hidden CloudFile omitted from listing still prunes");
            Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.ParentFolderId && m.IsFolder);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task PruneHiddenById_DoesNotWaitForWalkOrSiblingPush()
    {
        var fx = HideFixture.Create(writeHiddenLocal: true, writeMissingSiblingLocal: false);
        try
        {
            await fx.Engine.PruneHiddenMappedCloudFilesAsync(new[] { fx.Mapping });

            Assert.False(File.Exists(fx.HiddenFullPath), "AT-MHC-1: by-id hide prune must not wait for walk or leftover Push");
            Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.HiddenFileId);
            Assert.True(File.Exists(fx.KeepFullPath), "Cloud-visible sibling file must stay local");
            Assert.True(Directory.Exists(fx.ParentFullPath), "Cloud-visible parent folder must stay local");
            Assert.Contains(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.ParentFolderId && m.IsFolder);
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public void MappedFullSync_PrunesHiddenBeforeLeftoverSiblingPush()
    {
        var root = RepoRoot();
        var sync = File.ReadAllText(Path.Combine(root, "ProtoLink.Communicator.Windows", "Services", "Cloud", "CloudFolderSynchronizer.cs"));
        Assert.DoesNotContain("PruneHiddenMappedCloudFilesAsync", sync);
        Assert.Contains("ReconcileAllAsync(list, cancellationToken)", sync);
        var engine = File.ReadAllText(Path.Combine(root, "ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.cs"));
        var coreAt = engine.IndexOf("ReconcileAllCoreAsync", StringComparison.Ordinal);
        Assert.True(coreAt >= 0, "ReconcileAllCoreAsync must exist");
        var localAt = engine.IndexOf("NotifyRootPipelineStepAsync(mapping, MappedSyncPipelineStep.LocalStore)", coreAt, StringComparison.Ordinal);
        var pruneAt = engine.IndexOf("PruneHiddenMappedByIdAsync", localAt, StringComparison.Ordinal);
        var walkAt = engine.IndexOf("WalkRemoteAsync(mapping.CloudFolderId", pruneAt, StringComparison.Ordinal);
        Assert.True(localAt >= 0, "LFB1 must emit local pipeline status");
        Assert.True(pruneAt > localAt, "AT-MHC: this root hide prune runs after local status");
        Assert.True(walkAt > pruneAt, "AT-MHC: small-map hide prune must run before this root walk/upload");
        Assert.Contains("AutoPushMaxBoundItems", engine);
        var leftoverAt = engine.IndexOf("BindUnboundMappedQueueLeftoversAsync", localAt, StringComparison.Ordinal);
        Assert.True(leftoverAt >= 0 && leftoverAt < pruneAt,
            "MSC3 large-map leftover queue-task bind must run before by-id hide prune");
    }

    [Fact]
    public async Task VisibleConfirm_HiddenTrueRow_IsNotCloudVisible()
    {
        var fx = HideFixture.Create(writeHiddenLocal: true, writeMissingSiblingLocal: false);
        try
        {
            fx.Handler.ReturnHiddenRowsOnById = true;
            await fx.Engine.PushLocalChangesAsync(new[] { fx.Mapping });

            Assert.False(File.Exists(fx.HiddenFullPath), "by-id hidden=true must not count as Cloud-visible");
            Assert.True(File.Exists(fx.KeepFullPath));
        }
        finally
        {
            fx.Dispose();
        }
    }

    [Fact]
    public async Task Reconcile_HidePrune_DoesNotWaitForSiblingMappingWalk()
    {
        var fx = HideFixture.Create(writeHiddenLocal: true, writeMissingSiblingLocal: false);
        var siblingRoot = Path.Combine(Path.GetTempPath(), "pl-mhc-sib-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(siblingRoot);
        try
        {
            var siblingFolderId = Guid.NewGuid();
            var siblingFileId = Guid.NewGuid();
            var siblingMapping = new SyncMappingInfo
            {
                Id = Guid.NewGuid().ToString("N"),
                CloudFolderId = siblingFolderId,
                LocalRootPath = siblingRoot
            };
            File.WriteAllText(Path.Combine(siblingRoot, "keep-sib.txt"), "sib");
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = siblingMapping.Id,
                RemoteId = siblingFileId,
                ParentRemoteId = siblingFolderId,
                RelativePath = "keep-sib.txt",
                IsFolder = false,
                SizeBytes = 3,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("sib")),
                RemoteUpdateTime = DateTime.UtcNow.AddHours(-1)
            });
            fx.Handler.SiblingRootFolderId = siblingFolderId;
            fx.Handler.SiblingFileId = siblingFileId;
            fx.Handler.OnSiblingWalk = () =>
            {
                Assert.False(File.Exists(fx.HiddenFullPath), "AT-MHC-1: hide prune must not wait for sibling map walk");
                Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m => m.RemoteId == fx.HiddenFileId);
            };

            await fx.Engine.ReconcileAllAsync(new[] { fx.Mapping, siblingMapping });

            Assert.False(File.Exists(fx.HiddenFullPath));
            Assert.True(File.Exists(fx.KeepFullPath));
            Assert.True(fx.Handler.SiblingWalkSeen);
        }
        finally
        {
            fx.Dispose();
            try { Directory.Delete(siblingRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void MappedFullSync_StartsFromShell_NotOnlyQuickStoreCloudViewLoaded()
    {
        var root = RepoRoot();
        var main = File.ReadAllText(Path.Combine(root, "ProtoLink.Communicator.Windows", "MainWindow.xaml.cs"));
        var mapping = File.ReadAllText(Path.Combine(root, "ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.Mapping.cs"));
        var cloudView = File.ReadAllText(Path.Combine(root, "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml.cs"));
        var xaml = File.ReadAllText(Path.Combine(root, "ProtoLink.Communicator.Windows", "MainWindow.xaml"));

        Assert.Contains("PART_SelectedContentHost", xaml, StringComparison.Ordinal);
        Assert.Contains("EnsureMappedSyncStarted", mapping, StringComparison.Ordinal);
        Assert.Contains("Messenger is the signed-in default tab", main, StringComparison.Ordinal);
        Assert.Contains("_cloudViewModel.EnsureMappedSyncStarted()", main, StringComparison.Ordinal);
        Assert.Contains("_cloudViewModel?.EnsureMappedSyncStarted()", main, StringComparison.Ordinal);
        Assert.Contains("_vm.EnsureMappedSyncStarted()", cloudView, StringComparison.Ordinal);
        Assert.DoesNotContain("StartDeferredSyncAsync", cloudView, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var view = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
            if (File.Exists(view))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Communicator.Windows repo root from " + AppContext.BaseDirectory);
    }

    private sealed class HideFixture
    {
        public required string Root { get; init; }
        public required string MetaDir { get; init; }
        public required JsonSyncMetadataStore Store { get; init; }
        public required SyncEngine Engine { get; init; }
        public required SyncMappingInfo Mapping { get; init; }
        public required HideHttpHandler Handler { get; init; }
        public required HttpClient Http { get; init; }
        public required Guid ParentFolderId { get; init; }
        public required Guid HiddenFileId { get; init; }
        public required Guid StayFolderId { get; init; }
        public required Guid KeepFileId { get; init; }
        public string ParentFullPath => Path.Combine(Root, "at_fic1_leaf_files_only_test");
        public string HiddenFullPath => Path.Combine(ParentFullPath, "readme_test.txt");
        public string KeepFullPath => Path.Combine(Root, "keep.txt");
        public string StayFullPath => Path.Combine(Root, "child_user_test_1");

        public static HideFixture Create(bool writeHiddenLocal, bool writeMissingSiblingLocal)
        {
            var root = Path.Combine(Path.GetTempPath(), "pl-mhc-" + Guid.NewGuid().ToString("N"));
            var metaDir = Path.Combine(Path.GetTempPath(), "pl-mhc-meta-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(metaDir);
            Directory.CreateDirectory(Path.Combine(root, "at_fic1_leaf_files_only_test"));
            Directory.CreateDirectory(Path.Combine(root, "child_user_test_1"));
            File.WriteAllText(Path.Combine(root, "keep.txt"), "keep");
            if (writeHiddenLocal)
                File.WriteAllText(Path.Combine(root, "at_fic1_leaf_files_only_test", "readme_test.txt"), "fic1-hidden-body");
            if (writeMissingSiblingLocal)
                File.WriteAllText(Path.Combine(root, "at_fic1_leaf_files_only_test", "gone_sibling.txt"), "gone");

            var mappingId = Guid.NewGuid().ToString("N");
            var cloudFolderId = Guid.NewGuid();
            var parentFolderId = Guid.NewGuid();
            var hiddenFileId = Guid.NewGuid();
            var keepFileId = Guid.NewGuid();
            var stayFolderId = Guid.NewGuid();
            var store = new JsonSyncMetadataStore(metaDir);
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = parentFolderId,
                ParentRemoteId = cloudFolderId,
                RelativePath = "at_fic1_leaf_files_only_test",
                IsFolder = true,
                SizeBytes = 0,
                RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = hiddenFileId,
                ParentRemoteId = parentFolderId,
                RelativePath = "at_fic1_leaf_files_only_test/readme_test.txt",
                IsFolder = false,
                SizeBytes = "fic1-hidden-body".Length,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("fic1-hidden-body")),
                RemoteUpdateTime = DateTime.UtcNow.AddHours(-1)
            });
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = keepFileId,
                ParentRemoteId = cloudFolderId,
                RelativePath = "keep.txt",
                IsFolder = false,
                SizeBytes = 4,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("keep")),
                RemoteUpdateTime = DateTime.UtcNow.AddHours(-1)
            });
            store.Upsert(new SyncItemMeta
            {
                MappingId = mappingId,
                RemoteId = stayFolderId,
                ParentRemoteId = cloudFolderId,
                RelativePath = "child_user_test_1",
                IsFolder = true,
                SizeBytes = 0,
                RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
                SyncPhase = CloudItemSyncStatus.PhaseSynced
            });

            var handler = new HideHttpHandler(cloudFolderId, parentFolderId, keepFileId, stayFolderId)
            {
                HiddenFileId = hiddenFileId
            };
            var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-mhc.local/") };
            return new HideFixture
            {
                Root = root,
                MetaDir = metaDir,
                Store = store,
                Engine = new SyncEngine(store, new CloudApiService(http)),
                Mapping = new SyncMappingInfo
                {
                    Id = mappingId,
                    CloudFolderId = cloudFolderId,
                    LocalRootPath = root
                },
                Handler = handler,
                Http = http,
                ParentFolderId = parentFolderId,
                HiddenFileId = hiddenFileId,
                StayFolderId = stayFolderId,
                KeepFileId = keepFileId
            };
        }

        public void Dispose()
        {
            Http.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    /// <summary>Parent listing omits the hidden CloudFile (DeleteEntity wiped relations).</summary>
    private sealed class HideHttpHandler : HttpMessageHandler
    {
        private readonly Guid _rootFolderId;
        private readonly Guid _parentFolderId;
        private readonly Guid _keepFileId;
        private readonly Guid _stayFolderId;

        public int AddEntityCalls { get; private set; }
        public int AddEntitiesCalls { get; private set; }
        public int DeleteEntityCalls { get; private set; }
        public bool EmptyRootListing { get; set; }
        public bool ReturnHiddenRowsOnById { get; set; }
        public HashSet<Guid> ByIdOmitIds { get; } = new();
        public Guid HiddenFileId { get; set; }
        public Guid? SiblingRootFolderId { get; set; }
        public Guid? SiblingFileId { get; set; }
        public Action? OnSiblingWalk { get; set; }
        public bool SiblingWalkSeen { get; private set; }

        public HideHttpHandler(Guid rootFolderId, Guid parentFolderId, Guid keepFileId, Guid stayFolderId)
        {
            _rootFolderId = rootFolderId;
            _parentFolderId = parentFolderId;
            _keepFileId = keepFileId;
            _stayFolderId = stayFolderId;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(GetEntities(request));
            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                var idText = path.Split('/').LastOrDefault() ?? "";
                if (Guid.TryParse(idText, out var id) && id == _keepFileId)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(Encoding.UTF8.GetBytes("keep"))
                    });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (OfflineAddEntitiesStub.IsAddEntitiesPath(path))
            {
                AddEntitiesCalls++;
                var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "";
                return Task.FromResult(OfflineAddEntitiesStub.Respond(body));
            }
            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase))
            {
                AddEntityCalls++;
                var id = Guid.NewGuid();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"id\":\"{id}\"}}", Encoding.UTF8, "application/json")
                });
            }
            if (path.Contains("DeleteEntity", StringComparison.OrdinalIgnoreCase))
            {
                DeleteEntityCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                });
            }
            if (path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
        }

        private HttpResponseMessage GetEntities(HttpRequestMessage request)
        {
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "{}";
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(body) ? "{}" : body);
            Guid? parentId = null;
            if (doc.RootElement.TryGetProperty("parentIds", out var parents)
                && parents.ValueKind == JsonValueKind.Array
                && parents.GetArrayLength() > 0)
                parentId = parents[0].GetGuid();

            var list = new List<object>();
            if (doc.RootElement.TryGetProperty("ids", out var ids)
                && ids.ValueKind == JsonValueKind.Array)
            {
                foreach (var idEl in ids.EnumerateArray())
                {
                    var id = idEl.GetGuid();
                    if (ByIdOmitIds.Contains(id))
                        continue;
                    if (id == _parentFolderId)
                        list.Add(EntityJson(_parentFolderId, CloudEntityCodes.CloudFolder, "at_fic1_leaf_files_only_test"));
                    else if (id == _keepFileId)
                        list.Add(EntityJson(_keepFileId, CloudEntityCodes.CloudFile, "keep.txt"));
                    else if (id == _stayFolderId)
                        list.Add(EntityJson(_stayFolderId, CloudEntityCodes.CloudFolder, "child_user_test_1"));
                    else if (id == _rootFolderId)
                        list.Add(EntityJson(_rootFolderId, CloudEntityCodes.CloudFolder, "User_Test_1"));
                    else if (SiblingRootFolderId is Guid sibling && id == sibling)
                        list.Add(EntityJson(sibling, CloudEntityCodes.CloudFolder, "Protolink.ru"));
                    else if (SiblingFileId is Guid siblingFile && id == siblingFile)
                        list.Add(EntityJson(siblingFile, CloudEntityCodes.CloudFile, "keep-sib.txt"));
                    else if (ReturnHiddenRowsOnById && id == HiddenFileId)
                        list.Add(EntityJson(HiddenFileId, CloudEntityCodes.CloudFile, "readme_test.txt", hidden: true));
                }
            }
            else if (parentId == _rootFolderId && !EmptyRootListing)
            {
                list.Add(EntityJson(_parentFolderId, CloudEntityCodes.CloudFolder, "at_fic1_leaf_files_only_test"));
                list.Add(EntityJson(_keepFileId, CloudEntityCodes.CloudFile, "keep.txt"));
                list.Add(EntityJson(_stayFolderId, CloudEntityCodes.CloudFolder, "child_user_test_1"));
            }
            else if (SiblingRootFolderId is Guid sibling && parentId == sibling)
            {
                SiblingWalkSeen = true;
                OnSiblingWalk?.Invoke();
                if (SiblingFileId is Guid siblingFile)
                    list.Add(EntityJson(siblingFile, CloudEntityCodes.CloudFile, "keep-sib.txt"));
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
            };
        }

        private static object EntityJson(Guid id, string code, string name, bool hidden = false) => new
        {
            id,
            code,
            hidden,
            version = 1,
            creationTime = DateTime.UtcNow,
            updateTime = DateTime.UtcNow,
            typeEntityId = code == CloudEntityCodes.CloudFolder
                ? CloudEntityCodes.TypeCloudFolderId
                : CloudEntityCodes.TypeCloudFileId,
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

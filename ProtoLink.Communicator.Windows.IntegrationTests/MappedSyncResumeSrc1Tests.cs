using System.Collections.ObjectModel;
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

/// <summary>SRC1 AT-SRC1-1…5: mapped folder Sync resumes from stop; from-start only after complete.</summary>
[Trait("Category", "Offline")]
public class MappedSyncResumeSrc1Tests
{
    private static readonly Guid NameTypeId = CloudEntityCodes.NameTypeId;

    [Fact]
    public void CursorStore_Roundtrip_KeepsStepPathItemSettled()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pl-src1-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new MappedSyncResumeCursorStore(dir);
            store.Save(new MappedSyncResumeCursor
            {
                MappingId = "map-a",
                Step = MappedSyncPipelineStep.CloudMeta,
                RelativePath = "films",
                Item = "films/index.html",
                SettledFolders = { "" },
                Complete = false
            });

            var loaded = new MappedSyncResumeCursorStore(dir).TryGetUnsettled("map-a");
            Assert.NotNull(loaded);
            Assert.Equal(MappedSyncPipelineStep.CloudMeta, loaded!.Step);
            Assert.Equal("films", loaded.RelativePath);
            Assert.Equal("films/index.html", loaded.Item);
            Assert.Contains("", loaded.SettledFolders);
            Assert.False(loaded.Complete);
            Assert.True(File.Exists(Path.Combine(dir, MappedSyncResumeCursorStore.FileName)));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task Reconcile_CancelDuringWalk_NextPassSkipsSettledRootListing()
    {
        var fx = CreateFixture("resume-walk");
        try
        {
            using var cts = new CancellationTokenSource();
            var handler = new Src1Handler(fx) { CancelWhenListingFolderId = fx.RemoteFolderId, CancelCts = cts };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(fx.Store, new CloudApiService(http));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => engine.ReconcileAllAsync(new[] { fx.Mapping }, cts.Token));

            var cursor = new MappedSyncResumeCursorStore(fx.MetaDir).TryGetUnsettled(fx.Mapping.Id);
            Assert.NotNull(cursor);
            Assert.False(cursor!.Complete);
            Assert.Contains("", cursor.SettledFolders);
            Assert.Null(fx.Store.GetLastSyncUtc(fx.Mapping.Id));

            var rootListsAfterCancel = handler.CountParent(fx.Mapping.CloudFolderId);
            Assert.True(rootListsAfterCancel >= 1);

            handler.CancelWhenListingFolderId = null;
            handler.CancelCts = null;
            var resumeEngine = new SyncEngine(new JsonSyncMetadataStore(fx.MetaDir), new CloudApiService(http));
            await resumeEngine.ReconcileAllAsync(new[] { fx.Mapping });

            var rootAfterResume = handler.CountParent(fx.Mapping.CloudFolderId);
            Assert.True(
                rootAfterResume - rootListsAfterCancel <= 2,
                "resume must not re-walk the map root; hide-prune and LastSync may list the root");
            Assert.True(handler.CountParent(fx.RemoteFolderId) >= 2, "interrupted nested folder may re-list");
            Assert.Null(new MappedSyncResumeCursorStore(fx.MetaDir).TryGetUnsettled(fx.Mapping.Id));
            Assert.NotNull(new JsonSyncMetadataStore(fx.MetaDir).GetLastSyncUtc(fx.Mapping.Id));
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_CompletedPass_LaterSyncWalksFromMapRoot()
    {
        var fx = CreateFixture("from-start");
        try
        {
            var handler = new Src1Handler(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(fx.Store, new CloudApiService(http));

            await engine.ReconcileAllAsync(new[] { fx.Mapping });
            var firstRoot = handler.CountParent(fx.Mapping.CloudFolderId);
            Assert.True(firstRoot >= 1);
            Assert.Null(new MappedSyncResumeCursorStore(fx.MetaDir).TryGetUnsettled(fx.Mapping.Id));

            await engine.ReconcileAllAsync(new[] { fx.Mapping });
            Assert.True(
                handler.CountParent(fx.Mapping.CloudFolderId) > firstRoot,
                "completed pass may walk from the map root");
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_TwoRoots_UnfinishedSiblingDoesNotFromStartWhenOtherCompletes()
    {
        var a = CreateFixture("root-a");
        var b = CreateFixture("root-b");
        try
        {
            using var cts = new CancellationTokenSource();
            var handler = new Src1Handler(a, b)
            {
                CancelWhenListingFolderId = b.RemoteFolderId,
                CancelCts = cts
            };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            foreach (var row in b.Store.GetAll(b.Mapping.Id))
                a.Store.Upsert(row);
            var engine = new SyncEngine(a.Store, new CloudApiService(http));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => engine.ReconcileAllAsync(new[] { a.Mapping, b.Mapping }, cts.Token));

            Assert.NotNull(a.Store.GetLastSyncUtc(a.Mapping.Id));
            Assert.Null(a.Store.GetLastSyncUtc(b.Mapping.Id));
            var bRootAfterCancel = handler.CountParent(b.Mapping.CloudFolderId);

            handler.CancelWhenListingFolderId = null;
            handler.CancelCts = null;
            var resume = new SyncEngine(new JsonSyncMetadataStore(a.MetaDir), new CloudApiService(http));
            await resume.ReconcileAllAsync(new[] { a.Mapping, b.Mapping });

            Assert.True(
                handler.CountParent(b.Mapping.CloudFolderId) - bRootAfterCancel <= 2,
                "unfinished sibling must not re-walk from the map root");
            Assert.True(handler.CountParent(a.Mapping.CloudFolderId) >= 2);
        }
        finally
        {
            a.Cleanup();
            b.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_MissingLocalPath_SoftFailsAndContinues()
    {
        var fx = CreateFixture("missing");
        try
        {
            Directory.Delete(fx.Root, recursive: true);
            var handler = new Src1Handler(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(fx.Store, new CloudApiService(http));
            await engine.ReconcileAllAsync(new[] { fx.Mapping });
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_Resume_LiveStatusNamesStoredSubfolder()
    {
        var fx = CreateFixture("sps1-resume");
        try
        {
            using var cts = new CancellationTokenSource();
            var handler = new Src1Handler(fx) { CancelWhenListingFolderId = fx.RemoteFolderId, CancelCts = cts };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(fx.Store, new CloudApiService(http));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => engine.ReconcileAllAsync(new[] { fx.Mapping }, cts.Token));

            handler.CancelWhenListingFolderId = null;
            handler.CancelCts = null;
            var live = new List<MappedSyncLiveStatus>();
            var resume = new SyncEngine(new JsonSyncMetadataStore(fx.MetaDir), new CloudApiService(http))
            {
                OnLiveStatus = s => live.Add(s)
            };
            await resume.ReconcileAllAsync(new[] { fx.Mapping });
            Assert.Contains(live, s =>
                (s.RelativePath ?? "").Contains("films", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Coordinator_SameFolderSyncWhileBusy_DoesNotCancelUnlimitedPass()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-src1-same-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var fake = new FolderSyncFake { HangSynchronizeFolder = true };
            var mapping = new CloudSyncMapping
            {
                CloudFolderId = Guid.NewGuid(),
                LocalPath = root,
                CloudFolderName = "User_Test_1"
            };
            fake.SetCurrentMappingId(mapping.CloudFolderId.ToString("N"));
            var mappings = new ObservableCollection<CloudSyncMapping> { mapping };
            var coordinator = new CloudMappedSyncCoordinator(
                fake,
                new CloudApiService(new HttpClient()),
                mappings,
                reloadCurrentFolderAsync: () => Task.CompletedTask,
                setStatus: _ => { },
                syncFullErrorReporter: null,
                dispatcher: null,
                isAuthenticated: () => true,
                getUserId: () => null,
                onAuthRequired: null,
                onSyncCompleted: null,
                startInterval: false);

            var first = coordinator.RunFolderSynchronizeAsync(mapping.CloudFolderId, mapping.LocalPath);
            await fake.FolderStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(coordinator.IsSyncActiveForTests);

            var second = coordinator.RunFolderSynchronizeAsync(mapping.CloudFolderId, mapping.LocalPath);
            await Task.Delay(150);
            Assert.False(fake.FolderWasCancelled);
            Assert.True(second.IsCompleted);

            fake.ReleaseFolder.TrySetResult();
            await first.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Source_ReconcileResumesCursor_AndKeepsLfb1InventoryCall()
    {
        var enginePath = FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.cs");
        var engine = File.ReadAllText(enginePath);
        Assert.Contains("InventoryLocalIntoStore(mapping);", engine);
        Assert.Contains("BeginRootCursor", engine);
        Assert.Contains("ResumeSkipsLocalInventory", engine);

        var resumePath = FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.Resume.cs");
        var resume = File.ReadAllText(resumePath);
        Assert.Contains("TryGetUnsettled", resume);
        Assert.Contains("IsUnsettled", engine + resume);

        var coordinator = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Cloud", "CloudMappedSyncCoordinator.cs"));
        Assert.Contains("SameMappedRootIsRunning", coordinator);
        Assert.Contains("RequestDeferredFolderAndCancelExclusiveWork", coordinator);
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

    private static Fixture CreateFixture(string tag)
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-src1-" + tag + "-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-src1-meta-" + tag + "-" + Guid.NewGuid().ToString("N"));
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
                LocalRootPath = root,
                CloudFolderName = tag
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

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class Src1Handler : HttpMessageHandler
    {
        private readonly Fixture[] _roots;
        private readonly Dictionary<Guid, int> _parentCounts = new();

        public Src1Handler(params Fixture[] roots) => _roots = roots;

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
                        var local = File.ReadAllBytes(Path.Combine(root.Root, "local.txt"));
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new ByteArrayContent(local)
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

    private sealed class FolderSyncFake : CloudFolderSynchronizer
    {
        public FolderSyncFake() : base(new CloudApiService(new HttpClient())) { }

        public TaskCompletionSource FolderStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFolder { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool HangSynchronizeFolder { get; set; }
        public bool FolderWasCancelled { get; private set; }
        private string? _currentMappingId;
        public override string? CurrentMappingId => _currentMappingId;
        public void SetCurrentMappingId(string? id) => _currentMappingId = id;

        public override bool AnyMappingNeedsRemoteBootstrap(IEnumerable<CloudSyncMapping> mappings) => false;

        public override void PrimeColdStartLocalStatus(
            IEnumerable<CloudSyncMapping> mappings,
            Action<string> reportStatus)
        {
            _ = mappings;
            _ = reportStatus;
        }

        public override async Task<bool> SynchronizeAsync(
            Guid cloudFolderId,
            string localPath,
            Action<string> reportStatus,
            Action<Exception>? reportFullError,
            Action? onAuthRequired = null,
            string? mappedLocalRootPath = null,
            CancellationToken cancellationToken = default)
        {
            _currentMappingId = cloudFolderId.ToString("N");
            FolderStarted.TrySetResult();
            if (HangSynchronizeFolder)
            {
                try
                {
                    await ReleaseFolder.Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    FolderWasCancelled = true;
                    throw;
                }
            }

            reportStatus("Sync complete.");
            return true;
        }
    }
}

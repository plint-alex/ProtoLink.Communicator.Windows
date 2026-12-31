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

/// <summary>LFB1 AT-LFB1-5…6: per-root pipeline, guard timer, disable file bytes.</summary>
[Trait("Category", "Offline")]
public class MappedSyncPipelineLfb1Tests
{
    private static readonly Guid NameTypeId = CloudEntityCodes.NameTypeId;

    [Fact]
    public void Guard_NoFolders_WaitsMinPass()
    {
        var start = DateTime.UtcNow;
        var delay = MappedSyncGuard.RemainingDelay(start, start, mappingCount: 0);
        Assert.Equal(MappedSyncGuard.MinPassDuration, delay);
    }

    [Fact]
    public void Guard_FastPass_WaitsRemainder()
    {
        var start = DateTime.UtcNow;
        var delay = MappedSyncGuard.RemainingDelay(start, start.AddMilliseconds(200), mappingCount: 1);
        Assert.True(delay > TimeSpan.FromSeconds(1.5));
        Assert.True(delay <= MappedSyncGuard.MinPassDuration);
    }

    [Fact]
    public void Guard_FirstPass_NoWait()
    {
        var delay = MappedSyncGuard.DelayBeforeNextPass(
            DateTime.MinValue, DateTime.MinValue, lastMappingCount: 0, DateTime.UtcNow);
        Assert.Equal(TimeSpan.Zero, delay);
    }

    [Fact]
    public void Guard_SlowPass_NoDelay()
    {
        var start = DateTime.UtcNow;
        var delay = MappedSyncGuard.RemainingDelay(
            start, start.Add(MappedSyncGuard.MinPassDuration).AddMilliseconds(10), mappingCount: 2);
        Assert.Equal(TimeSpan.Zero, delay);
    }

    [Fact]
    public async Task Reconcile_BytesOff_WritesMetaWithoutDownloadingFile()
    {
        var fx = CreateFixture("bytes-off");
        try
        {
            var handler = new CountingSyncHandler(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(fx.Store, new CloudApiService(http)) { FileBytesEnabled = false };

            await engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.Equal(0, handler.GetFileCount);
            Assert.False(File.Exists(fx.RemoteFilePath), "bytes-off must not download remote file");
            Assert.Contains(
                fx.Store.GetAll(fx.Mapping.Id),
                m => m.RemoteId == fx.RemoteFileId
                     && CloudItemSyncStatus.IsAwaitingLocalBytes(m.SyncPhase));
            Assert.True(Directory.Exists(fx.RemoteFolderPath), "cloud meta still materializes folders");
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_BytesOn_DownloadsAfterMeta_AndReportsPerRootSteps()
    {
        var fx = CreateFixture("bytes-on");
        try
        {
            var handler = new CountingSyncHandler(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var steps = new List<MappedSyncPipelineStep>();
            var engine = new SyncEngine(fx.Store, new CloudApiService(http))
            {
                OnRootPipelineStepAsync = (_, step) =>
                {
                    steps.Add(step);
                    return Task.CompletedTask;
                }
            };

            await engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.Equal(
                new[]
                {
                    MappedSyncPipelineStep.LocalStore,
                    MappedSyncPipelineStep.CloudMeta,
                    MappedSyncPipelineStep.FileBytes
                },
                steps);
            Assert.True(handler.GetFileCount > 0);
            Assert.Equal(fx.RemoteBody, File.ReadAllText(fx.RemoteFilePath));
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_BytesOn_ReportsFolderStepAndFileDownload()
    {
        var fx = CreateFixture("live-status");
        try
        {
            fx.Mapping.CloudFolderName = "User_Test_1";
            var handler = new CountingSyncHandler(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var live = new List<MappedSyncLiveStatus>();
            var engine = new SyncEngine(fx.Store, new CloudApiService(http))
            {
                OnLiveStatus = status => live.Add(status)
            };

            await engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.Contains(live, s => s.FolderName == "User_Test_1" && s.Step == MappedSyncPipelineStep.LocalStore);
            Assert.Contains(live, s => s.FolderName == "User_Test_1" && s.Step == MappedSyncPipelineStep.CloudMeta);
            Assert.Contains(live, s => s.FolderName == "User_Test_1" && s.Step == MappedSyncPipelineStep.FileBytes);
            Assert.Contains(
                live,
                s => s.Step == MappedSyncPipelineStep.FileBytes
                     && s.Direction == MappedSyncByteDirection.Download
                     && string.Equals(s.FileName, "index.html", StringComparison.OrdinalIgnoreCase));
            var download = live.Last(s => s.Direction == MappedSyncByteDirection.Download);
            Assert.Contains("file bytes · download · index.html", MappedSyncStatusFormat.FormatStatus(download));
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_TwoRoots_EmitsLocalStatusBeforeSiblingQueueHeal()
    {
        var a = CreateFixture("cold-a");
        var bRoot = Path.Combine(Path.GetTempPath(), "pl-lfb1-cold-b-" + Guid.NewGuid().ToString("N"));
        var dest = Path.Combine(bRoot, "Agents", "roles", "frontend-developer", "progress", "P1-cold-test");
        Directory.CreateDirectory(Path.Combine(bRoot, "Agents", "roles", "frontend-developer", "todo"));
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "index.html"), "cold-body");
        var bId = Guid.NewGuid().ToString("N");
        var bCloud = Guid.NewGuid();
        var agentsId = Guid.NewGuid();
        var rolesId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var todoId = Guid.NewGuid();
        var progressId = Guid.NewGuid();
        var movedId = Guid.NewGuid();
        try
        {
            a.Mapping.CloudFolderName = "User_Test_1";
            foreach (var row in new[]
                     {
                         FolderMeta(bId, bCloud, agentsId, "Agents"),
                         FolderMeta(bId, agentsId, rolesId, "Agents/roles"),
                         FolderMeta(bId, rolesId, roleId, "Agents/roles/frontend-developer"),
                         FolderMeta(bId, roleId, todoId, "Agents/roles/frontend-developer/todo"),
                         FolderMeta(bId, roleId, progressId, "Agents/roles/frontend-developer/progress"),
                         FolderMeta(bId, todoId, movedId, "Agents/roles/frontend-developer/todo/P1-cold-test")
                     })
                a.Store.Upsert(row);

            var bMapping = new SyncMappingInfo
            {
                Id = bId,
                CloudFolderId = bCloud,
                LocalRootPath = bRoot,
                CloudFolderName = "Protolink.ru"
            };
            var handler = new CountingSyncHandler(a);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var firstStatusRequests = -1;
            var engine = new SyncEngine(a.Store, new CloudApiService(http))
            {
                OnLiveStatus = _ =>
                {
                    if (firstStatusRequests < 0)
                        firstStatusRequests = handler.RequestCount;
                }
            };

            await engine.ReconcileAllAsync(new[] { a.Mapping, bMapping });

            Assert.Equal(0, firstStatusRequests);
            Assert.True(handler.RequestCount > 0, "pipeline must still talk to Cloud after local status");
        }
        finally
        {
            a.Cleanup();
            try { Directory.Delete(bRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task Reconcile_TwoRoots_FinishesFirstRootBytesBeforeSecondWalk()
    {
        var a = CreateFixture("root-a");
        var b = CreateFixture("root-b");
        try
        {
            var handler = new CountingSyncHandler(a, b);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(a.Store, new CloudApiService(http));
            // Second mapping shares store dir so one engine owns both roots.
            var storeB = a.Store;
            foreach (var row in b.Store.GetAll(b.Mapping.Id))
                storeB.Upsert(row);

            await engine.ReconcileAllAsync(new[] { a.Mapping, b.Mapping });

            var firstBWalk = handler.Events.FindIndex(e => e == "walk:" + b.Mapping.CloudFolderId.ToString("N"));
            var firstAFile = handler.Events.FindIndex(e => e == "file:" + a.RemoteFileId.ToString("N"));
            Assert.True(firstAFile >= 0, "root A bytes must run");
            Assert.True(firstBWalk >= 0, "root B walk must run");
            Assert.True(firstAFile < firstBWalk, "root A bytes must finish before root B cloud walk");
            Assert.Equal(a.RemoteBody, File.ReadAllText(a.RemoteFilePath));
            Assert.Equal(b.RemoteBody, File.ReadAllText(b.RemoteFilePath));
            Assert.True(ReadLastSyncUtc(a) is DateTime, "root A LastSync must stamp after its pipeline");
            Assert.True(ReadLastSyncUtc(a, b.Mapping.Id) is DateTime, "root B LastSync must stamp after its pipeline");
        }
        finally
        {
            a.Cleanup();
            b.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_SecondRootWalkThrow_StillStartsNextRootAndStampsFirstLastSync()
    {
        var a = CreateFixture("root-a-failnext");
        var b = CreateFixture("root-b-failnext");
        try
        {
            a.Mapping.CloudFolderName = "User_Test_1";
            b.Mapping.CloudFolderName = "Protolink.ru";
            var handler = new CountingSyncHandler(a, b) { ThrowWalkCloudFolderId = b.Mapping.CloudFolderId };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var live = new List<MappedSyncLiveStatus>();
            var engine = new SyncEngine(a.Store, new CloudApiService(http))
            {
                OnLiveStatus = status => live.Add(status)
            };
            foreach (var row in b.Store.GetAll(b.Mapping.Id))
                a.Store.Upsert(row);

            var ex = await Record.ExceptionAsync(() =>
                engine.ReconcileAllAsync(new[] { a.Mapping, b.Mapping }));

            Assert.Null(ex);
            Assert.Contains(live, s => s.FolderName == "User_Test_1" && s.Step == MappedSyncPipelineStep.FileBytes);
            Assert.Contains(live, s => s.FolderName == "Protolink.ru" && s.Step == MappedSyncPipelineStep.LocalStore);
            Assert.True(ReadLastSyncUtc(a) is DateTime, "first root LastSync must stamp even if the next root throws");
            Assert.Equal(a.RemoteBody, File.ReadAllText(a.RemoteFilePath));
        }
        finally
        {
            a.Cleanup();
            b.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_FailedMissingRemoteFile_StillStampsLastSyncAfterPipeline()
    {
        var fx = CreateFixture("failed-missing");
        try
        {
            var missingId = Guid.NewGuid();
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = missingId,
                ParentRemoteId = fx.Mapping.CloudFolderId,
                RelativePath = "gone-remote.txt",
                IsFolder = false,
                SizeBytes = 4,
                ContentHash = "",
                SyncPhase = CloudItemSyncStatus.PhaseFailed
            });

            var handler = new CountingSyncHandler(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(fx.Store, new CloudApiService(http));
            await engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(ReadLastSyncUtc(fx) is DateTime, "sticky Failed missing files must not freeze LastSync");
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_BytesOff_InventoriesNewLocalFileIntoStoreWithoutUpload()
    {
        var fx = CreateFixture("inv-bytes-off");
        try
        {
            var extra = Path.Combine(fx.Root, "extra-local.txt");
            File.WriteAllText(extra, "extra-bytes-off");
            var bound = fx.Store.GetAll(fx.Mapping.Id).Single(m => m.RemoteId == fx.LocalFileId);
            var baselineSize = bound.SizeBytes;
            File.WriteAllText(Path.Combine(fx.Root, "local.txt"), new string('z', 80));

            var handler = new CountingSyncHandler(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(fx.Store, new CloudApiService(http)) { FileBytesEnabled = false };

            await engine.ReconcileAllAsync(new[] { fx.Mapping });

            var extraRow = fx.Store.GetAll(fx.Mapping.Id).Single(m => m.RelativePath == "extra-local.txt");
            Assert.Equal(Guid.Empty, extraRow.RemoteId);
            Assert.Equal("extra-bytes-off".Length, extraRow.SizeBytes);
            var after = fx.Store.GetAll(fx.Mapping.Id).Single(m => m.RemoteId == fx.LocalFileId);
            Assert.Equal(baselineSize, after.SizeBytes);
            Assert.Equal(0, handler.AddFileCount);
            Assert.True(File.Exists(extra));
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_StaleMetaSize_DoesNotPruneOrSkipEmptyRemoteOverwrite()
    {
        var fx = CreateFixture("stale-size");
        try
        {
            var localPath = Path.Combine(fx.Root, "local.txt");
            File.WriteAllText(localPath, new string('x', 64));
            var row = fx.Store.GetAll(fx.Mapping.Id).Single(m => m.RemoteId == fx.LocalFileId);
            row.SizeBytes = 1;
            row.ContentHash = "aa";
            fx.Store.Upsert(row);

            var handler = new CountingSyncHandler(fx) { EmptyLocalFileBytes = true };
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(fx.Store, new CloudApiService(http));
            await engine.ReconcileAllAsync(new[] { fx.Mapping });

            Assert.True(File.Exists(localPath), "stale SizeBytes must not hide-prune a listed local file");
            Assert.Empty(File.ReadAllBytes(localPath));
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_MissingLocalRoot_SoftFailsAndContinuesSibling()
    {
        var missing = CreateFixture("missing");
        var sibling = CreateFixture("sibling");
        try
        {
            Directory.Delete(missing.Mapping.LocalRootPath, recursive: true);
            var handler = new CountingSyncHandler(missing, sibling);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(sibling.Store, new CloudApiService(http));
            foreach (var row in missing.Store.GetAll(missing.Mapping.Id))
                sibling.Store.Upsert(row);

            var ex = await Record.ExceptionAsync(() =>
                engine.ReconcileAllAsync(new[] { missing.Mapping, sibling.Mapping }));

            Assert.Null(ex);
            Assert.Equal(sibling.RemoteBody, File.ReadAllText(sibling.RemoteFilePath));
        }
        finally
        {
            missing.Cleanup();
            sibling.Cleanup();
        }
    }

    [Fact]
    public async Task SynchronizeAll_FillsPipelineStatusAndSyncLog()
    {
        var fx = CreateFixture("sync-all-log");
        try
        {
            fx.Mapping.CloudFolderName = "User_Test_1";
            var handler = new CountingSyncHandler(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var statuses = new List<string>();
            var sync = new CloudFolderSynchronizer(new CloudApiService(http), fx.Store);
            var mapping = new CloudSyncMapping
            {
                CloudFolderId = fx.Mapping.CloudFolderId,
                LocalPath = fx.Root,
                CloudFolderName = "User_Test_1"
            };

            var ok = await sync.SynchronizeAllAsync(new[] { mapping }, statuses.Add, null);

            Assert.True(ok);
            Assert.Contains(statuses, s => s.Contains("Syncing User_Test_1 · local", StringComparison.Ordinal));
            Assert.Contains(statuses, s => s.Contains("cloud meta", StringComparison.Ordinal));
            Assert.Contains(statuses, s => s.Contains("file bytes", StringComparison.Ordinal));
            var log = sync.SyncLog.SnapshotText();
            Assert.Contains("User_Test_1 · local", log);
            Assert.Contains("cloud meta", log);
            Assert.Contains("file bytes", log);
            Assert.DoesNotContain("No Sync log yet.", log);
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public void DefaultFoldersChrome_KeepsSyncFileBytesOnOwnRow()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? xamlPath = null;
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
            if (File.Exists(candidate))
            {
                xamlPath = candidate;
                break;
            }
            dir = dir.Parent;
        }

        Assert.False(string.IsNullOrEmpty(xamlPath));
        var xaml = File.ReadAllText(xamlPath!);
        var lookAt = xaml.IndexOf("AutomationProperties.Name=\"Look tabs\"", StringComparison.Ordinal);
        var chromeAt = xaml.IndexOf("AutomationProperties.Name=\"Mapped Sync chrome\"", StringComparison.Ordinal);
        var bytesAt = xaml.IndexOf("AutomationProperties.Name=\"Sync file bytes\"", StringComparison.Ordinal);
        var logAt = xaml.IndexOf("AutomationProperties.Name=\"Sync log\"", StringComparison.Ordinal);
        Assert.True(lookAt >= 0 && chromeAt > lookAt, "Sync chrome must sit below look tabs");
        Assert.True(bytesAt > chromeAt && logAt > bytesAt, "Sync file bytes and Sync log must live on the mapped Sync chrome row");
        var lookEnd = xaml.IndexOf("</StackPanel>", lookAt, StringComparison.Ordinal);
        Assert.True(lookEnd > lookAt && lookEnd < chromeAt);
        var lookBlock = xaml.Substring(lookAt, lookEnd - lookAt);
        Assert.DoesNotContain("AutomationProperties.Name=\"Sync file bytes\"", lookBlock);
        Assert.DoesNotContain("AutomationProperties.Name=\"Sync log\"", lookBlock);
    }

    [Fact]
    public void IntervalMappedSync_RequestsFullPipeline()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? path = null;
        while (dir != null)
        {
            var candidate = Path.Combine(
                dir.FullName,
                "ProtoLink.Communicator.Windows",
                "Services",
                "Cloud",
                "CloudMappedSyncCoordinator.cs");
            if (File.Exists(candidate))
            {
                path = candidate;
                break;
            }
            dir = dir.Parent;
        }

        Assert.False(string.IsNullOrEmpty(path));
        var src = File.ReadAllText(path!);
        var intervalAt = src.IndexOf("StartAutoSyncInterval", StringComparison.Ordinal);
        var fullAt = src.IndexOf("await RequestFullSyncAsync();", intervalAt, StringComparison.Ordinal);
        var pushAt = src.IndexOf("await PushLocalChangesAllAsync(notifyIfUploaded: true, budget: AutoPushBudget);", intervalAt, StringComparison.Ordinal);
        Assert.True(fullAt > intervalAt, "interval mapped Sync must run the LFB1 per-root pipeline");
        Assert.True(pushAt < 0 || fullAt < pushAt, "interval must not AutoPush instead of the pipeline");
    }

    [Fact]
    public void MappedFullSync_EmitsLocalStatusBeforeHidePrune()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? enginePath = null;
        string? syncPath = null;
        while (dir != null)
        {
            var engineCandidate = Path.Combine(
                dir.FullName,
                "ProtoLink.Communicator.Windows",
                "Services",
                "Sync",
                "SyncEngine.cs");
            var syncCandidate = Path.Combine(
                dir.FullName,
                "ProtoLink.Communicator.Windows",
                "Services",
                "Cloud",
                "CloudFolderSynchronizer.cs");
            if (File.Exists(engineCandidate) && File.Exists(syncCandidate))
            {
                enginePath = engineCandidate;
                syncPath = syncCandidate;
                break;
            }
            dir = dir.Parent;
        }

        Assert.False(string.IsNullOrEmpty(enginePath));
        var engine = File.ReadAllText(enginePath!);
        var coreAt = engine.IndexOf("ReconcileAllCoreAsync", StringComparison.Ordinal);
        Assert.True(coreAt >= 0, "ReconcileAllCoreAsync must exist");
        var localAt = engine.IndexOf(
            "NotifyRootPipelineStepAsync(mapping, MappedSyncPipelineStep.LocalStore)",
            coreAt,
            StringComparison.Ordinal);
        var inventoryAt = engine.IndexOf("InventoryLocalIntoStore(mapping);", localAt, StringComparison.Ordinal);
        var pruneAt = engine.IndexOf("PruneHiddenMappedByIdAsync", inventoryAt, StringComparison.Ordinal);
        Assert.True(localAt >= 0 && inventoryAt > localAt, "local status must emit before disk inventory");
        Assert.True(pruneAt > inventoryAt, "per-root hide prune must run after local status");
        Assert.Contains("ReconcileOneRootAsync", engine);
        Assert.Contains("StampLastSyncAfterPipelineAsync", engine);
        Assert.Contains("anyRootCompleted", engine);
        var oneRootAt = engine.IndexOf("private async Task ReconcileOneRootAsync", coreAt, StringComparison.Ordinal);
        Assert.True(oneRootAt > coreAt, "ReconcileOneRootAsync must follow ReconcileAllCoreAsync");
        var coreBody = engine.Substring(coreAt, oneRootAt - coreAt);
        Assert.DoesNotContain("HealAllMappedQueueMovesAsync", coreBody);
        Assert.DoesNotContain("RematerializeSmallMapsMissingLocalsAsync", coreBody);
        Assert.True(localAt > oneRootAt, "first local status lives inside the per-root loop");
        var sync = File.ReadAllText(syncPath!);
        Assert.DoesNotContain("PruneHiddenMappedCloudFilesAsync", sync);
        Assert.Contains("ReconcileAllAsync(list, cancellationToken)", sync);
        Assert.Contains("PrimeColdStartLocalStatus", sync);
        Assert.Contains("EmitColdStartLocalStatus", engine);
        var coordinatorPath = Path.Combine(
            Path.GetDirectoryName(syncPath!)!,
            "CloudMappedSyncCoordinator.cs");
        var coordinator = File.ReadAllText(coordinatorPath);
        var fullSyncAt = coordinator.IndexOf("RequestFullSyncCoreAsync", StringComparison.Ordinal);
        Assert.True(fullSyncAt >= 0, "RequestFullSyncCoreAsync must exist");
        var primeAt = coordinator.IndexOf("PrimeColdStartLocalStatus", fullSyncAt, StringComparison.Ordinal);
        var healAt = coordinator.IndexOf("HealSameNamedMappingsAsync(CancellationToken.None)", fullSyncAt, StringComparison.Ordinal);
        Assert.True(primeAt >= 0 && healAt > primeAt, "cold start must prime first-root local status before same-named heal");
        var healRunnerPath = Path.Combine(
            Path.GetDirectoryName(Path.GetDirectoryName(syncPath!)!)!,
            "Sync",
            "SameNamedCloudFolderHealRunner.cs");
        var healRunner = File.ReadAllText(healRunnerPath);
        Assert.Contains("cancellationToken: cancellationToken", healRunner);
    }

    private static DateTime? ReadLastSyncUtc(Fixture fx, string? mappingId = null)
    {
        var path = Path.Combine(fx.MetaDir, "cloud-sync-metadata.json");
        if (!File.Exists(path))
            return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty("LastSync", out var last))
            return null;
        var id = mappingId ?? fx.Mapping.Id;
        if (!last.TryGetProperty(id, out var stamped))
            return null;
        return stamped.GetDateTime();
    }

    private static Fixture CreateFixture(string tag)
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-lfb1-" + tag + "-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-lfb1-meta-" + tag + "-" + Guid.NewGuid().ToString("N"));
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

    private static SyncItemMeta FolderMeta(string mappingId, Guid parent, Guid id, string path) => new()
    {
        MappingId = mappingId,
        RemoteId = id,
        ParentRemoteId = parent,
        RelativePath = path,
        IsFolder = true,
        SizeBytes = 0
    };

    private sealed class CountingSyncHandler : HttpMessageHandler
    {
        private readonly Fixture[] _roots;

        public CountingSyncHandler(params Fixture[] roots) => _roots = roots;

        public int GetFileCount { get; private set; }
        public int AddFileCount { get; private set; }
        public int RequestCount { get; private set; }
        public List<string> Events { get; } = new();
        public bool EmptyLocalFileBytes { get; set; }
        public Guid? ThrowWalkCloudFolderId { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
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
                    var root = _roots.FirstOrDefault(r => r.Mapping.CloudFolderId == pid);
                    if (root != null)
                        Events.Add("walk:" + root.Mapping.CloudFolderId.ToString("N"));
                    if (ThrowWalkCloudFolderId is Guid failId && failId == pid)
                        throw new HttpRequestException("simulated walk timeout");
                }

                return Task.FromResult(GetEntities(parentId));
            }

            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                GetFileCount++;
                var idText = path.Split('/').LastOrDefault() ?? "";
                if (Guid.TryParse(idText, out var id))
                {
                    Events.Add("file:" + id.ToString("N"));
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
                        var local = EmptyLocalFileBytes
                            ? Array.Empty<byte>()
                            : File.ReadAllBytes(Path.Combine(root.Root, "local.txt"));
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

            if (path.Contains("AddFile", StringComparison.OrdinalIgnoreCase)
                || path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                AddFileCount++;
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

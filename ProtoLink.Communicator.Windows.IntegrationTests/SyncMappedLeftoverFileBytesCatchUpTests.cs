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
/// MSC3: FileBytes resume must reach FileBytes first (SRC1), then bind leftover
/// queue-task evidence and heal sibling-map queue-moves while FileBytes continues.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMappedLeftoverFileBytesCatchUpTests
{
    private static readonly Guid NameTypeId = CloudEntityCodes.NameTypeId;
    private const string Nested = "plru-nested";
    private const string StoredItem = Nested + "/leaf.txt";
    private const string LeftoverTask = "Agents/roles/tester/progress/P1-leftover-progress";
    private const string LeftoverEvidenceRel = LeftoverTask + "/evidence/win-qs.png";
    private const string NativeRel =
        "Agents/roles/tester/done/P1-leftover-native/live-verify/bin/release/native";

    [Fact]
    public async Task Reconcile_LargeMap_ResumeFileBytes_BindsLeftoverEvidenceAfterFileBytesStarts()
    {
        var fx = CreateLargeLeftoverRoot();
        try
        {
            var cursorPath = Path.Combine(fx.MetaDir, MappedSyncResumeCursorStore.FileName);
            new MappedSyncResumeCursorStore(fx.MetaDir).Save(new MappedSyncResumeCursor
            {
                MappingId = fx.Mapping.Id,
                Step = MappedSyncPipelineStep.FileBytes,
                RelativePath = Nested,
                Item = StoredItem,
                SettledFolders = new List<string> { "", Nested },
                Complete = false
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var handler = new CatchUpHandler { HangNativeAddFile = true, HangGetFile = true };
            handler.SeedLarge(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var sawFileBytes = false;
            Guid evidenceAtFirstFileBytes = Guid.Empty;
            Guid evidenceAfterFileBytes = Guid.Empty;
            var engine = new SyncEngine(fx.Store, new CloudApiService(http))
            {
                FileBytesEnabled = true,
                OnLiveStatus = status =>
                {
                    if (!string.Equals(status.FolderName, fx.Mapping.CloudFolderName, StringComparison.Ordinal))
                        return;
                    if (status.Step != MappedSyncPipelineStep.FileBytes)
                        return;
                    if (!sawFileBytes)
                    {
                        sawFileBytes = true;
                        evidenceAtFirstFileBytes = RemoteIdOrEmpty(fx.Store, fx.Mapping.Id, LeftoverEvidenceRel);
                        return;
                    }

                    evidenceAfterFileBytes = RemoteIdOrEmpty(fx.Store, fx.Mapping.Id, LeftoverEvidenceRel);
                    if (evidenceAfterFileBytes != Guid.Empty)
                        cts.Cancel();
                }
            };

            try
            {
                await engine.ReconcileAllAsync(new[] { fx.Mapping }, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // FileBytes must start before leftover bind; leftover native AddFile may hang later.
            }

            Assert.True(sawFileBytes, "FileBytes resume must reach FileBytes before leftover bind");
            Assert.Equal(Guid.Empty, evidenceAtFirstFileBytes);
            Assert.NotEqual(Guid.Empty, evidenceAfterFileBytes);
            AssertBound(fx.Store, fx.Mapping.Id, LeftoverEvidenceRel);
            Assert.Null(fx.Store.GetLastSyncUtc(fx.Mapping.Id));
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_LargeMap_FileBytes_CloudListedFolderAndIndex_BindsNestedEvidence()
    {
        var fx = CreateLargeLeftoverRoot();
        try
        {
            var taskId = Guid.NewGuid();
            var indexId = Guid.NewGuid();
            var progressId = fx.Store.GetAll(fx.Mapping.Id)
                .First(m => SyncPathUtil.Normalize(m.RelativePath) == "agents/roles/tester/progress")
                .RemoteId;
            fx.Store.Upsert(Folder(fx.Mapping.Id, progressId, taskId, LeftoverTask));
            fx.Store.Upsert(FileMeta(
                fx.Mapping.Id, taskId, indexId, LeftoverTask + "/index.html", "leftover-body"));

            new MappedSyncResumeCursorStore(fx.MetaDir).Save(new MappedSyncResumeCursor
            {
                MappingId = fx.Mapping.Id,
                Step = MappedSyncPipelineStep.FileBytes,
                RelativePath = Nested,
                Item = StoredItem,
                SettledFolders = new List<string> { "", Nested },
                Complete = false
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var handler = new CatchUpHandler { HangNativeAddFile = true, HangGetFile = true };
            handler.SeedLarge(fx);
            handler.Seed(progressId, taskId, CloudEntityCodes.TypeCloudFolderId, "P1-leftover-progress");
            handler.Seed(taskId, indexId, CloudEntityCodes.TypeCloudFileId, "index.html");
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var engine = new SyncEngine(fx.Store, new CloudApiService(http))
            {
                FileBytesEnabled = true,
                OnLiveStatus = status =>
                {
                    if (!string.Equals(status.FolderName, fx.Mapping.CloudFolderName, StringComparison.Ordinal))
                        return;
                    if (RemoteIdOrEmpty(fx.Store, fx.Mapping.Id, LeftoverEvidenceRel) != Guid.Empty)
                        cts.Cancel();
                }
            };

            try
            {
                await engine.ReconcileAllAsync(new[] { fx.Mapping }, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Nested evidence must bind after Cloud already lists the task folder and index.html.
            }

            AssertBound(fx.Store, fx.Mapping.Id, LeftoverTask);
            AssertBound(fx.Store, fx.Mapping.Id, LeftoverTask + "/index.html");
            AssertBound(fx.Store, fx.Mapping.Id, LeftoverTask + "/evidence");
            AssertBound(fx.Store, fx.Mapping.Id, LeftoverEvidenceRel);
            Assert.Null(fx.Store.GetLastSyncUtc(fx.Mapping.Id));
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public async Task Reconcile_LargeMap_LeftoverBind_BindsEvidenceBeforeLeftoverNativeWalk()
    {
        var fx = CreateLargeLeftoverRoot();
        try
        {
            new MappedSyncResumeCursorStore(fx.MetaDir).Save(new MappedSyncResumeCursor
            {
                MappingId = fx.Mapping.Id,
                Step = MappedSyncPipelineStep.FileBytes,
                RelativePath = Nested,
                Item = StoredItem,
                SettledFolders = new List<string> { "", Nested },
                Complete = false
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var handler = new CatchUpHandler { HangNativeAddFile = true, HangGetFile = true };
            handler.SeedLarge(fx);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var nativeWalkedBeforeEvidence = false;
            var engine = new SyncEngine(fx.Store, new CloudApiService(http))
            {
                FileBytesEnabled = true,
                OnLiveStatus = status =>
                {
                    if (!string.Equals(status.FolderName, fx.Mapping.CloudFolderName, StringComparison.Ordinal))
                        return;
                    if (status.Step != MappedSyncPipelineStep.FileBytes)
                        return;
                    var evidenceBound = RemoteIdOrEmpty(fx.Store, fx.Mapping.Id, LeftoverEvidenceRel) != Guid.Empty;
                    var path = SyncPathUtil.Normalize(status.RelativePath ?? "");
                    if (!evidenceBound
                        && path.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
                        && path.Contains("/native", StringComparison.OrdinalIgnoreCase))
                    {
                        nativeWalkedBeforeEvidence = true;
                    }

                    if (evidenceBound)
                        cts.Cancel();
                }
            };

            try
            {
                await engine.ReconcileAllAsync(new[] { fx.Mapping }, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Leftover bind must upload nested evidence before walking leftover native.
            }

            Assert.False(
                nativeWalkedBeforeEvidence,
                "large-map leftover bind must not walk leftover native while nested evidence stays unbound");
            AssertBound(fx.Store, fx.Mapping.Id, LeftoverEvidenceRel);
            Assert.Null(fx.Store.GetLastSyncUtc(fx.Mapping.Id));
        }
        finally
        {
            fx.Cleanup();
        }
    }

    [Fact]
    public void Source_LeftoverQueueTaskBind_SnapshotsQueueTaskTreesOnly()
    {
        var apply = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.cs"));
        var applyAt = apply.IndexOf("private async Task<SyncFolderCompleteSettle.PassResult> ApplyLocalPhaseAsync", StringComparison.Ordinal);
        Assert.True(applyAt >= 0, "ApplyLocalPhaseAsync must exist");
        var applyNext = apply.IndexOf("private async Task<int> ApplyRemotePhaseAsync", applyAt, StringComparison.Ordinal);
        Assert.True(applyNext > applyAt);
        var applyBody = apply.Substring(applyAt, applyNext - applyAt);
        Assert.Contains("leftoverQueueTaskOnly", applyBody);
        Assert.Contains("SnapshotLeftoverQueueTaskFs", applyBody);

        var catchUp = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.FileBytesCatchUp.cs"));
        Assert.Contains("IsDeferredLeftoverBuildOutput", catchUp);
    }

    [Fact]
    public async Task Reconcile_LargeMap_FileBytes_HealsSiblingQueueMoveTodoToDone()
    {
        var plru = CreateLargeLeftoverRoot();
        var ut1 = CreateSiblingUt1Root(plru.Store);
        try
        {
            new MappedSyncResumeCursorStore(plru.MetaDir).Save(new MappedSyncResumeCursor
            {
                MappingId = plru.Mapping.Id,
                Step = MappedSyncPipelineStep.FileBytes,
                RelativePath = Nested,
                Item = StoredItem,
                SettledFolders = new List<string> { "", Nested },
                Complete = false
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var handler = new CatchUpHandler();
            handler.SeedLarge(plru);
            handler.SeedUt1(ut1);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var moved = false;
            var destBound = false;
            var engine = new SyncEngine(plru.Store, new CloudApiService(http))
            {
                FileBytesEnabled = true,
                OnLiveStatus = status =>
                {
                    if (!string.Equals(status.FolderName, plru.Mapping.CloudFolderName, StringComparison.Ordinal))
                        return;
                    if (status.Step != MappedSyncPipelineStep.FileBytes)
                        return;
                    if (!moved)
                    {
                        var dest = Path.Combine(ut1.Root, "Agents", "roles", "analyst", "done", "P1-move-test");
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        Directory.Move(ut1.TodoTaskDir, dest);
                        moved = true;
                        return;
                    }

                    destBound = RemoteIdOrEmpty(
                        plru.Store, ut1.Mapping.Id, "Agents/roles/analyst/done/P1-move-test") == ut1.TaskId;
                    if (destBound)
                        cts.Cancel();
                }
            };

            try
            {
                await engine.ReconcileAllAsync(new[] { ut1.Mapping, plru.Mapping }, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Sibling queue-move must reparent while the large-map FileBytes pass continues.
            }

            Assert.True(moved, "large-map FileBytes must start so the sibling todo→done can run");
            Assert.True(destBound, "Win sibling queue-move must reparent while PLRU FileBytes holds Sync");
            Assert.Equal(
                ut1.TaskId,
                RemoteIdOrEmpty(plru.Store, ut1.Mapping.Id, "Agents/roles/analyst/done/P1-move-test"));
            Assert.Equal(
                ut1.EvidencePngId,
                RemoteIdOrEmpty(
                    plru.Store, ut1.Mapping.Id, "Agents/roles/analyst/done/P1-move-test/evidence/win-qs.png"));
            Assert.Contains(handler.KidsOf(ut1.DoneId), id => id == ut1.TaskId);
            Assert.DoesNotContain(
                plru.Store.GetAll(ut1.Mapping.Id),
                m => SyncPathUtil.Normalize(m.RelativePath)
                    .StartsWith("agents/roles/analyst/todo/p1-move-test", StringComparison.Ordinal));
        }
        finally
        {
            ut1.Cleanup();
            plru.Cleanup();
        }
    }

    [Fact]
    public void Source_FileBytesCatchUp_BindsLeftoverAfterFileBytesStarts()
    {
        var engine = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.cs"));
        var oneRootAt = engine.IndexOf("private async Task ReconcileOneRootAsync", StringComparison.Ordinal);
        Assert.True(oneRootAt >= 0, "ReconcileOneRootAsync must exist");
        var nextAt = engine.IndexOf("private void InventoryLocalIntoStore", oneRootAt, StringComparison.Ordinal);
        var oneRoot = engine.Substring(oneRootAt, nextAt - oneRootAt);
        Assert.Contains("!ResumeSkipsCloudWalk()", oneRoot);
        var leftoverAt = oneRoot.IndexOf("BindUnboundMappedQueueLeftoversAsync", StringComparison.Ordinal);
        var walkAt = oneRoot.IndexOf("WalkRemoteAsync", StringComparison.Ordinal);
        Assert.True(leftoverAt >= 0 && walkAt > leftoverAt,
            "from-start / CloudMeta resume leftover bind stays before WalkRemote");

        var compareAt = engine.IndexOf("private async Task ApplyComparePhaseAsync", StringComparison.Ordinal);
        Assert.True(compareAt >= 0, "ApplyComparePhaseAsync must exist");
        var compareNext = engine.IndexOf("private async Task SeedInventoryFromRemoteAsync", compareAt, StringComparison.Ordinal);
        Assert.True(compareNext > compareAt);
        var compare = engine.Substring(compareAt, compareNext - compareAt);
        Assert.Contains("CatchUpLargeMapLeftoverAndQueueMovesAsync", compare);
        var catchUp = File.ReadAllText(
            FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.FileBytesCatchUp.cs"));
        Assert.Contains("HealAllMappedQueueMovesAsync", catchUp);
        Assert.Contains("BindUnboundMappedQueueLeftoversAsync", catchUp);
        Assert.Contains("deferBuildOutputUpload: true", catchUp);
    }

    private static LargeFx CreateLargeLeftoverRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-fb-left-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-msc3-fb-left-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        Directory.CreateDirectory(Path.Combine(root, Nested));
        File.WriteAllText(Path.Combine(root, Nested, "leaf.txt"), "leaf-plru");
        File.WriteAllText(Path.Combine(root, Nested, "later.txt"), "later-plru");
        var nativeDir = Path.Combine(root, NativeRel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(nativeDir);
        File.WriteAllBytes(Path.Combine(nativeDir, "webview2loader.dll"), new byte[] { 1, 2, 3, 4 });
        var leftoverDir = Path.Combine(root, LeftoverTask.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.Combine(leftoverDir, "evidence"));
        File.WriteAllText(Path.Combine(leftoverDir, "index.html"), "leftover-body");
        File.WriteAllBytes(Path.Combine(root, LeftoverEvidenceRel.Replace('/', Path.DirectorySeparatorChar)), new byte[] { 9, 8, 7 });

        var mappingId = Guid.NewGuid().ToString("N");
        var cloudFolderId = Guid.NewGuid();
        var nestedFolderId = Guid.NewGuid();
        var nestedFileId = Guid.NewGuid();
        var laterFileId = Guid.NewGuid();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(Folder(mappingId, cloudFolderId, nestedFolderId, Nested));
        store.Upsert(FileMeta(mappingId, nestedFolderId, nestedFileId, StoredItem, "leaf-plru"));
        store.Upsert(FileMeta(mappingId, nestedFolderId, laterFileId, Nested + "/later.txt", "later-plru"));

        var leftoverParent = cloudFolderId;
        Guid leftoverFolderId = Guid.Empty;
        foreach (var folder in new[]
                 {
                     "Agents",
                     "Agents/roles",
                     "Agents/roles/tester",
                     "Agents/roles/tester/progress",
                     "Agents/roles/tester/done"
                 })
        {
            var id = Guid.NewGuid();
            store.Upsert(Folder(mappingId, leftoverParent, id, folder));
            leftoverParent = id;
            leftoverFolderId = id;
        }

        _ = leftoverFolderId;
        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            var id = Guid.NewGuid();
            File.WriteAllText(Path.Combine(root, name), "yy");
            store.Upsert(FileMeta(mappingId, cloudFolderId, id, name, "x"));
        }

        return new LargeFx(
            root,
            metaDir,
            store,
            new SyncMappingInfo
            {
                Id = mappingId,
                CloudFolderId = cloudFolderId,
                LocalRootPath = root,
                CloudFolderName = "plru-resume"
            },
            nestedFolderId,
            nestedFileId,
            laterFileId);
    }

    private static Ut1Fx CreateSiblingUt1Root(JsonSyncMetadataStore store)
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-fb-ut1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var todoTask = Path.Combine(root, "Agents", "roles", "analyst", "todo", "P1-move-test");
        Directory.CreateDirectory(Path.Combine(todoTask, "evidence"));
        Directory.CreateDirectory(Path.Combine(root, "Agents", "roles", "analyst", "done"));
        File.WriteAllText(Path.Combine(todoTask, "index.html"), "move-body-12");
        File.WriteAllBytes(Path.Combine(todoTask, "evidence", "win-qs.png"), new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 });

        var mappingId = Guid.NewGuid().ToString("N");
        var ids = new Ut1Ids();
        store.Upsert(Folder(mappingId, ids.CloudFolderId, ids.AgentsId, "Agents"));
        store.Upsert(Folder(mappingId, ids.AgentsId, ids.RolesId, "Agents/roles"));
        store.Upsert(Folder(mappingId, ids.RolesId, ids.RoleId, "Agents/roles/analyst"));
        store.Upsert(Folder(mappingId, ids.RoleId, ids.TodoId, "Agents/roles/analyst/todo"));
        store.Upsert(Folder(mappingId, ids.RoleId, ids.DoneId, "Agents/roles/analyst/done"));
        store.Upsert(Folder(mappingId, ids.TodoId, ids.TaskId, "Agents/roles/analyst/todo/P1-move-test"));
        store.Upsert(FileMeta(mappingId, ids.TaskId, ids.IndexId,
            "Agents/roles/analyst/todo/P1-move-test/index.html", "move-body-12"));
        store.Upsert(Folder(mappingId, ids.TaskId, ids.EvidenceFolderId,
            "Agents/roles/analyst/todo/P1-move-test/evidence"));
        store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = ids.EvidencePngId,
            ParentRemoteId = ids.EvidenceFolderId,
            RelativePath = "Agents/roles/analyst/todo/P1-move-test/evidence/win-qs.png",
            IsFolder = false,
            SizeBytes = 8,
            ContentHash = ContentHashUtil.Sha256Hex(new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 }),
            RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
            SyncPhase = CloudItemSyncStatus.PhaseSynced
        });

        return new Ut1Fx(
            root,
            store,
            new SyncMappingInfo
            {
                Id = mappingId,
                CloudFolderId = ids.CloudFolderId,
                LocalRootPath = root,
                CloudFolderName = "User_Test_1"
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
        SizeBytes = 0,
        RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
        SyncPhase = CloudItemSyncStatus.PhaseSynced
    };

    private static SyncItemMeta FileMeta(
        string mappingId, Guid parent, Guid id, string path, string body) => new()
    {
        MappingId = mappingId,
        RemoteId = id,
        ParentRemoteId = parent,
        RelativePath = path,
        IsFolder = false,
        SizeBytes = Encoding.UTF8.GetByteCount(body),
        ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes(body)),
        RemoteUpdateTime = DateTime.UtcNow.AddHours(-1),
        SyncPhase = CloudItemSyncStatus.PhaseSynced
    };

    private static void AssertBound(JsonSyncMetadataStore store, string mappingId, string relativePath)
    {
        Assert.NotEqual(Guid.Empty, RemoteIdOrEmpty(store, mappingId, relativePath));
    }

    private static Guid RemoteIdOrEmpty(JsonSyncMetadataStore store, string mappingId, string relativePath)
    {
        var want = SyncPathUtil.Normalize(relativePath);
        var row = store.GetAll(mappingId)
            .FirstOrDefault(m => SyncPathUtil.Normalize(m.RelativePath) == want);
        return row?.RemoteId ?? Guid.Empty;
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

    private sealed class LargeFx
    {
        public LargeFx(
            string root,
            string metaDir,
            JsonSyncMetadataStore store,
            SyncMappingInfo mapping,
            Guid nestedFolderId,
            Guid nestedFileId,
            Guid laterFileId)
        {
            Root = root;
            MetaDir = metaDir;
            Store = store;
            Mapping = mapping;
            NestedFolderId = nestedFolderId;
            NestedFileId = nestedFileId;
            LaterFileId = laterFileId;
        }

        public string Root { get; }
        public string MetaDir { get; }
        public JsonSyncMetadataStore Store { get; }
        public SyncMappingInfo Mapping { get; }
        public Guid NestedFolderId { get; }
        public Guid NestedFileId { get; }
        public Guid LaterFileId { get; }

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(MetaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class Ut1Ids
    {
        public Guid CloudFolderId { get; } = Guid.NewGuid();
        public Guid AgentsId { get; } = Guid.NewGuid();
        public Guid RolesId { get; } = Guid.NewGuid();
        public Guid RoleId { get; } = Guid.NewGuid();
        public Guid TodoId { get; } = Guid.NewGuid();
        public Guid DoneId { get; } = Guid.NewGuid();
        public Guid TaskId { get; } = Guid.NewGuid();
        public Guid IndexId { get; } = Guid.NewGuid();
        public Guid EvidenceFolderId { get; } = Guid.NewGuid();
        public Guid EvidencePngId { get; } = Guid.NewGuid();
    }

    private sealed class Ut1Fx
    {
        public Ut1Fx(
            string root,
            JsonSyncMetadataStore store,
            SyncMappingInfo mapping,
            string todoTaskDir,
            Ut1Ids ids)
        {
            Root = root;
            Store = store;
            Mapping = mapping;
            TodoTaskDir = todoTaskDir;
            TaskId = ids.TaskId;
            DoneId = ids.DoneId;
            EvidencePngId = ids.EvidencePngId;
            Ids = ids;
        }

        public string Root { get; }
        public JsonSyncMetadataStore Store { get; }
        public SyncMappingInfo Mapping { get; }
        public string TodoTaskDir { get; }
        public Guid TaskId { get; }
        public Guid DoneId { get; }
        public Guid EvidencePngId { get; }
        public Ut1Ids Ids { get; }

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class CatchUpHandler : HttpMessageHandler
    {
        private readonly Dictionary<Guid, List<(Guid Id, Guid Type, string Code)>> _kids = new();
        private string _lastAddFileBody = "";

        public bool HangNativeAddFile { get; init; }
        public bool HangGetFile { get; init; }

        public void SeedLarge(LargeFx fx)
        {
            Seed(fx.Mapping.CloudFolderId, fx.NestedFolderId, CloudEntityCodes.TypeCloudFolderId, Nested);
            Seed(fx.NestedFolderId, fx.NestedFileId, CloudEntityCodes.TypeCloudFileId, "leaf.txt");
            Seed(fx.NestedFolderId, fx.LaterFileId, CloudEntityCodes.TypeCloudFileId, "later.txt");
            foreach (var row in fx.Store.GetAll(fx.Mapping.Id))
            {
                if (row.RemoteId == Guid.Empty)
                    continue;
                Seed(
                    row.ParentRemoteId,
                    row.RemoteId,
                    row.IsFolder ? CloudEntityCodes.TypeCloudFolderId : CloudEntityCodes.TypeCloudFileId,
                    SyncPathUtil.NameOf(row.RelativePath));
            }
        }

        public void SeedUt1(Ut1Fx fx)
        {
            var ids = fx.Ids;
            Seed(ids.CloudFolderId, ids.AgentsId, CloudEntityCodes.TypeCloudFolderId, "Agents");
            Seed(ids.AgentsId, ids.RolesId, CloudEntityCodes.TypeCloudFolderId, "roles");
            Seed(ids.RolesId, ids.RoleId, CloudEntityCodes.TypeCloudFolderId, "analyst");
            Seed(ids.RoleId, ids.TodoId, CloudEntityCodes.TypeCloudFolderId, "todo");
            Seed(ids.RoleId, ids.DoneId, CloudEntityCodes.TypeCloudFolderId, "done");
            Seed(ids.TodoId, ids.TaskId, CloudEntityCodes.TypeCloudFolderId, "P1-move-test");
            Seed(ids.TaskId, ids.IndexId, CloudEntityCodes.TypeCloudFileId, "index.html");
            Seed(ids.TaskId, ids.EvidenceFolderId, CloudEntityCodes.TypeCloudFolderId, "evidence");
            Seed(ids.EvidenceFolderId, ids.EvidencePngId, CloudEntityCodes.TypeCloudFileId, "win-qs.png");
        }

        public IReadOnlyList<Guid> KidsOf(Guid parent) =>
            _kids.TryGetValue(parent, out var list)
                ? list.Select(x => x.Id).ToList()
                : Array.Empty<Guid>();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content == null
                    ? "{}"
                    : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(body) ? "{}" : body);
                Guid? parentId = null;
                if (doc.RootElement.TryGetProperty("parentIds", out var parents)
                    && parents.ValueKind == JsonValueKind.Array
                    && parents.GetArrayLength() > 0)
                    parentId = parents[0].GetGuid();
                return Page(ListChildren(parentId));
            }

            if (path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                await BufferAddFileContentAsync(request, cancellationToken).ConfigureAwait(false);
                if (HangNativeAddFile
                    && _lastAddFileBody.IndexOf("webview2loader.dll", StringComparison.OrdinalIgnoreCase) >= 0)
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                return Ok();
            }

            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                if (HangGetFile)
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("x"))
                };
            }

            if (OfflineAddEntitiesStub.IsAddEntitiesPath(path))
            {
                var body = request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                RememberCreates(body);
                return OfflineAddEntitiesStub.Respond(body);
            }

            if (path.Contains("AddEntity", StringComparison.OrdinalIgnoreCase))
            {
                var id = Guid.NewGuid();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"id\":\"{id}\"}}", Encoding.UTF8, "application/json")
                };
            }

            if (path.Contains("AddParent", StringComparison.OrdinalIgnoreCase)
                || path.Contains("RemoveParent", StringComparison.OrdinalIgnoreCase)
                || path.Contains("addParent", StringComparison.OrdinalIgnoreCase)
                || path.Contains("removeParent", StringComparison.OrdinalIgnoreCase))
            {
                await ApplyParentAsync(request, path, cancellationToken).ConfigureAwait(false);
                return Ok();
            }

            return Ok();
        }

        private async Task ApplyParentAsync(
            HttpRequestMessage request,
            string path,
            CancellationToken cancellationToken)
        {
            if (request.Content == null)
                return;
            var body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            Guid child = Guid.Empty;
            Guid parent = Guid.Empty;
            if (doc.RootElement.TryGetProperty("id", out var idEl) || doc.RootElement.TryGetProperty("Id", out idEl))
                child = idEl.GetGuid();
            if (doc.RootElement.TryGetProperty("parentId", out var pEl) || doc.RootElement.TryGetProperty("ParentId", out pEl))
                parent = pEl.GetGuid();
            if (child == Guid.Empty || parent == Guid.Empty)
                return;
            foreach (var kv in _kids)
                kv.Value.RemoveAll(x => x.Id == child);
            if (path.Contains("RemoveParent", StringComparison.OrdinalIgnoreCase)
                || path.Contains("removeParent", StringComparison.OrdinalIgnoreCase))
                return;
            var existing = _kids.Values.SelectMany(v => v).FirstOrDefault(x => x.Id == child);
            var type = existing.Type == Guid.Empty ? CloudEntityCodes.TypeCloudFolderId : existing.Type;
            var code = string.IsNullOrEmpty(existing.Code) ? "P1-move-test" : existing.Code;
            Seed(parent, child, type, code);
        }

        private void RememberCreates(string body)
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            if (!doc.RootElement.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Array)
                return;
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("tempId", out var t) && !item.TryGetProperty("TempId", out t))
                    continue;
                if (!t.TryGetGuid(out var id))
                    continue;
                var code = item.TryGetProperty("code", out var c) ? c.GetString()
                    : item.TryGetProperty("Code", out var c2) ? c2.GetString()
                    : "CloudFile";
                Guid parent = Guid.Empty;
                if (item.TryGetProperty("parentIds", out var p) || item.TryGetProperty("ParentIds", out p))
                {
                    if (p.ValueKind == JsonValueKind.Array && p.GetArrayLength() > 0)
                        parent = p[0].GetGuid();
                }

                var name = ReadName(item) ?? "unnamed";
                var type = string.Equals(code, CloudEntityCodes.CloudFolder, StringComparison.OrdinalIgnoreCase)
                    ? CloudEntityCodes.TypeCloudFolderId
                    : CloudEntityCodes.TypeCloudFileId;
                if (parent != Guid.Empty)
                    Seed(parent, id, type, name);
            }
        }

        private static string? ReadName(JsonElement item)
        {
            if (!item.TryGetProperty("values", out var values) && !item.TryGetProperty("Values", out values))
                return null;
            if (values.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var v in values.EnumerateArray())
            {
                if (v.TryGetProperty("value", out var val) || v.TryGetProperty("Value", out val))
                    return val.GetString();
            }

            return null;
        }

        private async Task BufferAddFileContentAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            _lastAddFileBody = "";
            if (request.Content == null)
                return;
            var contentType = request.Content.Headers.ContentType;
            var raw = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            _lastAddFileBody = Encoding.UTF8.GetString(raw);
            var restored = new ByteArrayContent(raw);
            if (contentType != null)
                restored.Headers.ContentType = contentType;
            request.Content = restored;
        }

        public void Seed(Guid parent, Guid id, Guid type, string code)
        {
            if (!_kids.TryGetValue(parent, out var list))
            {
                list = new List<(Guid, Guid, string)>();
                _kids[parent] = list;
            }

            if (list.Any(x => x.Id == id))
                return;
            list.Add((id, type, code));
        }

        private List<object> ListChildren(Guid? parentId)
        {
            var list = new List<object>();
            if (parentId is Guid pid && _kids.TryGetValue(pid, out var kids))
            {
                foreach (var kid in kids)
                    list.Add(EntityJson(kid.Id, kid.Type, kid.Code));
            }

            return list;
        }

        private static HttpResponseMessage Page(List<object> list) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
        };

        private static HttpResponseMessage Ok() => new(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };

        private static object EntityJson(Guid id, Guid typeId, string name) => new
        {
            id,
            code = typeId == CloudEntityCodes.TypeCloudFolderId
                ? CloudEntityCodes.CloudFolder
                : CloudEntityCodes.CloudFile,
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
                    parents = new[] { NameTypeId }
                }
            }
        };
    }
}

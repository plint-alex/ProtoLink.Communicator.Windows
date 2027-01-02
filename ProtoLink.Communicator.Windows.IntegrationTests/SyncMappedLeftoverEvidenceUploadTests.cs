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
/// MSC3 live PLRU: after a task folder and index.html bind, nested evidence files
/// must still upload. Queue-move descendant marking must not swallow new files.
/// </summary>
[Trait("Category", "Offline")]
public class SyncMappedLeftoverEvidenceUploadTests
{
    [Fact]
    public async Task PushLocal_BoundFolder_UploadsUnsetEvidenceFiles()
    {
        var fx = CreateBoundFolderFixture(includeEvidenceOnCloud: false);
        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        var applied = await engine.PushLocalChangesAsync(new[] { fx.Mapping });
        Assert.True(applied > 0, "unset evidence files must upload after folder+index bind");
        Assert.True(handler.AddFileCount > 0, "evidence bytes must AddFile");

        AssertBound(fx, "Agents/roles/devops/done/P1-install-test/evidence");
        AssertBound(fx, "Agents/roles/devops/done/P1-install-test/evidence/install-pf.log");
        AssertBound(fx, "Agents/roles/devops/done/P1-install-test/evidence/win-qs.png");

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.MetaDir, "cloud-sync-metadata.json")));
        Assert.True(doc.RootElement.GetProperty("LastSync").TryGetProperty(fx.Mapping.Id, out _));

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task PushLocal_CloudListedEvidenceFiles_BindMetaWithoutGetFile()
    {
        var fx = CreateBoundFolderFixture(includeEvidenceOnCloud: true);
        var handler = new EvidenceHandler(fx) { HangGetFile = true };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.PushLocalChangesAsync(new[] { fx.Mapping });
        Assert.Equal(0, handler.GetFileCount);
        AssertBound(fx, "Agents/roles/devops/done/P1-install-test/evidence");
        AssertBound(fx, "Agents/roles/devops/done/P1-install-test/evidence/install-pf.log");
        AssertBound(fx, "Agents/roles/devops/done/P1-install-test/evidence/win-qs.png");

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.MetaDir, "cloud-sync-metadata.json")));
        Assert.True(doc.RootElement.GetProperty("LastSync").TryGetProperty(fx.Mapping.Id, out _));

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_CloudListedEvidenceFiles_BindLocalMeta()
    {
        var fx = CreateBoundFolderFixture(includeEvidenceOnCloud: true);
        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.ReconcileAllAsync(new[] { fx.Mapping });
        AssertBound(fx, "Agents/roles/devops/done/P1-install-test/evidence/install-pf.log");
        AssertBound(fx, "Agents/roles/devops/done/P1-install-test/evidence/win-qs.png");

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task PushLocal_QueueMove_UploadsEvidenceFilesMissingFromMeta()
    {
        var fx = CreateQueueMoveFixture();
        var dest = Path.Combine(fx.Root, "Agents", "roles", "tester", "progress", "P1-move-test");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        Directory.Move(fx.TodoTaskDir, dest);

        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        var applied = await engine.PushLocalChangesAsync(new[] { fx.Mapping });
        Assert.True(applied > 0, "queue move must apply");
        Assert.True(handler.AddParentCount > 0, "queue move must reparent the Cloud folder");

        AssertBound(fx, "Agents/roles/tester/progress/P1-move-test");
        AssertBound(fx, "Agents/roles/tester/progress/P1-move-test/index.html");
        AssertBound(fx, "Agents/roles/tester/progress/P1-move-test/evidence");
        AssertBound(fx, "Agents/roles/tester/progress/P1-move-test/evidence/win-qs.png");
        Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m =>
            SyncPathUtil.Normalize(m.RelativePath)
                .StartsWith("agents/roles/tester/todo/p1-move-test", StringComparison.Ordinal));

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task PushLocal_QueueMove_BoundNestedEvidence_KeepsCloudKidsAndRemoteIds()
    {
        var fx = CreateQueueMoveFixture(bindNestedEvidence: true);
        var dest = Path.Combine(fx.Root, "Agents", "roles", "tester", "done", "P1-move-test");
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "done"));
        Directory.Move(fx.TodoTaskDir, dest);

        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.PushLocalChangesAsync(new[] { fx.Mapping });

        Assert.False(Directory.Exists(fx.TodoTaskDir), "AutoPush must not rematerialize the old todo path");
        Assert.Equal(fx.Ids.TaskId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test"));
        Assert.Equal(fx.Ids.EvidenceFolderId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/evidence"));
        Assert.Equal(fx.Ids.EvidencePngId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/evidence/win-qs.png"));
        Assert.Equal(0, handler.DeleteEntityCount);
        Assert.Contains(handler.KidsOf(fx.Ids.TaskId), id => id == fx.Ids.EvidenceFolderId);
        Assert.Contains(handler.KidsOf(fx.Ids.EvidenceFolderId), id => id == fx.Ids.EvidencePngId);

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_QueueMove_BoundNestedEvidence_KeepsCloudKidsAndRemoteIds()
    {
        var fx = CreateQueueMoveFixture(bindNestedEvidence: true);
        var dest = Path.Combine(fx.Root, "Agents", "roles", "tester", "done", "P1-move-test");
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "done"));
        Directory.Move(fx.TodoTaskDir, dest);

        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.ReconcileAllAsync(new[] { fx.Mapping });

        Assert.False(Directory.Exists(fx.TodoTaskDir), "ordinary Sync must not rematerialize the old todo path");
        AssertBound(fx, "Agents/roles/tester/done/P1-move-test");
        AssertBound(fx, "Agents/roles/tester/done/P1-move-test/index.html");
        AssertBound(fx, "Agents/roles/tester/done/P1-move-test/evidence");
        AssertBound(fx, "Agents/roles/tester/done/P1-move-test/evidence/win-qs.png");
        Assert.Equal(fx.Ids.EvidenceFolderId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/evidence"));
        Assert.Equal(fx.Ids.EvidencePngId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/evidence/win-qs.png"));
        Assert.Equal(0, handler.DeleteEntityCount);
        Assert.Contains(handler.KidsOf(fx.Ids.TaskId), id => id == fx.Ids.EvidenceFolderId);
        Assert.Contains(handler.KidsOf(fx.Ids.EvidenceFolderId), id => id == fx.Ids.EvidencePngId);

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_QueueMove_UnboundDestInventory_BindsRealRemoteIds()
    {
        var fx = CreateQueueMoveFixture(bindNestedEvidence: true);
        var dest = Path.Combine(fx.Root, "Agents", "roles", "tester", "done", "P1-move-test");
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "done"));
        Directory.Move(fx.TodoTaskDir, dest);
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = fx.Ids.DoneId,
            RelativePath = "Agents/roles/tester/done/P1-move-test",
            IsFolder = true,
            SizeBytes = 20
        });
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/tester/done/P1-move-test/index.html",
            IsFolder = false,
            SizeBytes = 12
        });

        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.ReconcileAllAsync(new[] { fx.Mapping });

        Assert.Equal(fx.Ids.TaskId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test"));
        Assert.Equal(fx.Ids.IndexId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/index.html"));
        Assert.Equal(fx.Ids.EvidencePngId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/evidence/win-qs.png"));
        Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m =>
            SyncPathUtil.Normalize(m.RelativePath)
                .StartsWith("agents/roles/tester/todo/p1-move-test", StringComparison.Ordinal));

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_QueueMove_LiveBoundSizeZeroUnboundDest_ReparentsAndBinds()
    {
        var fx = CreateQueueMoveFixture(bindNestedEvidence: true);
        foreach (var row in fx.Store.GetAll(fx.Mapping.Id).ToList())
        {
            if (SyncPathUtil.Normalize(row.RelativePath)
                .StartsWith("agents/roles/tester/todo/p1-move-test", StringComparison.Ordinal))
            {
                row.SizeBytes = 0;
                fx.Store.Upsert(row);
            }
        }

        var dest = Path.Combine(fx.Root, "Agents", "roles", "tester", "done", "P1-move-test");
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "done"));
        Directory.Move(fx.TodoTaskDir, dest);
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = fx.Ids.DoneId,
            RelativePath = "Agents/roles/tester/done/P1-move-test",
            IsFolder = true,
            SizeBytes = 20
        });
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/tester/done/P1-move-test/index.html",
            IsFolder = false,
            SizeBytes = 12
        });
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/tester/done/P1-move-test/evidence",
            IsFolder = true,
            SizeBytes = 8
        });
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/tester/done/P1-move-test/evidence/win-qs.png",
            IsFolder = false,
            SizeBytes = 8
        });

        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.ReconcileAllAsync(new[] { fx.Mapping });

        Assert.Equal(fx.Ids.TaskId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test"));
        Assert.Equal(fx.Ids.IndexId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/index.html"));
        Assert.Equal(fx.Ids.EvidencePngId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/evidence/win-qs.png"));
        Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m =>
            SyncPathUtil.Normalize(m.RelativePath)
                .StartsWith("agents/roles/tester/todo/p1-move-test", StringComparison.Ordinal));
        Assert.True(handler.AddParentCount > 0, "live size-zero queue move must reparent the Cloud folder");
        Assert.Contains(handler.KidsOf(fx.Ids.DoneId), id => id == fx.Ids.TaskId);

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task PushLocal_QueueMove_GoneBoundSourceUnboundDest_ReparentsBeforeSnapshotAdds()
    {
        var fx = CreateQueueMoveFixture(bindNestedEvidence: true);
        var dest = Path.Combine(fx.Root, "Agents", "roles", "tester", "done", "P1-move-test");
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "done"));
        Directory.Move(fx.TodoTaskDir, dest);
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = fx.Ids.DoneId,
            RelativePath = "Agents/roles/tester/done/P1-move-test",
            IsFolder = true,
            SizeBytes = 20
        });
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/tester/done/P1-move-test/index.html",
            IsFolder = false,
            SizeBytes = 12
        });

        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.PushLocalChangesAsync(new[] { fx.Mapping });

        Assert.Equal(fx.Ids.TaskId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test"));
        Assert.Equal(fx.Ids.IndexId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/index.html"));
        Assert.Equal(fx.Ids.EvidencePngId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/evidence/win-qs.png"));
        Assert.True(handler.AddParentCount > 0, "AutoPush must reparent a gone bound queue leaf");
        Assert.Contains(handler.KidsOf(fx.Ids.DoneId), id => id == fx.Ids.TaskId);
        Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m =>
            m.RemoteId == Guid.Empty
            && SyncPathUtil.Normalize(m.RelativePath)
                .StartsWith("agents/roles/tester/done/p1-move-test", StringComparison.Ordinal));

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_LeftoverEmptyRemoteIdEvidence_BindsRealRemoteIdsAndStampsLastSync()
    {
        var fx = CreateBoundFolderFixture(includeEvidenceOnCloud: true);
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/devops/done/P1-install-test/evidence",
            IsFolder = true,
            SizeBytes = 8
        });
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/devops/done/P1-install-test/evidence/win-qs.png",
            IsFolder = false,
            SizeBytes = 8
        });

        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.ReconcileAllAsync(new[] { fx.Mapping });

        Assert.Equal(fx.Ids.EvidenceFolderId, RemoteIdOf(fx, "Agents/roles/devops/done/P1-install-test/evidence"));
        Assert.Equal(fx.Ids.EvidencePngId, RemoteIdOf(fx, "Agents/roles/devops/done/P1-install-test/evidence/win-qs.png"));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.MetaDir, "cloud-sync-metadata.json")));
        Assert.True(doc.RootElement.GetProperty("LastSync").TryGetProperty(fx.Mapping.Id, out _));

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_QueueMove_UnboundDestWithoutSourceMeta_AdoptsCloudSibling()
    {
        var fx = CreateQueueMoveFixture(bindNestedEvidence: true);
        var dest = Path.Combine(fx.Root, "Agents", "roles", "tester", "done", "P1-move-test");
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "done"));
        Directory.Move(fx.TodoTaskDir, dest);
        foreach (var row in fx.Store.GetAll(fx.Mapping.Id).ToList())
        {
            if (SyncPathUtil.Normalize(row.RelativePath)
                .StartsWith("agents/roles/tester/todo/p1-move-test", StringComparison.Ordinal))
                fx.Store.Delete(fx.Mapping.Id, row.RelativePath);
        }

        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = fx.Ids.DoneId,
            RelativePath = "Agents/roles/tester/done/P1-move-test",
            IsFolder = true,
            SizeBytes = 20
        });
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/tester/done/P1-move-test/index.html",
            IsFolder = false,
            SizeBytes = 12
        });
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/tester/done/P1-move-test/evidence/win-qs.png",
            IsFolder = false,
            SizeBytes = 8
        });

        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.ReconcileAllAsync(new[] { fx.Mapping });

        Assert.Equal(fx.Ids.TaskId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test"));
        Assert.Equal(fx.Ids.IndexId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/index.html"));
        Assert.Equal(fx.Ids.EvidencePngId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/evidence/win-qs.png"));
        Assert.True(handler.AddParentCount > 0, "unbound dest must adopt the Cloud leftover from the old queue");
        Assert.Contains(handler.KidsOf(fx.Ids.DoneId), id => id == fx.Ids.TaskId);

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task PushLocal_LargeMap_QueueMove_ReparentsWithoutWalk()
    {
        var fx = CreateQueueMoveFixture(bindNestedEvidence: true);
        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            File.WriteAllText(Path.Combine(fx.Root, name), "x");
            var id = Guid.NewGuid();
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = id,
                ParentRemoteId = fx.Ids.CloudFolderId,
                RelativePath = name,
                IsFolder = false,
                SizeBytes = 1,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("x"))
            });
        }

        var dest = Path.Combine(fx.Root, "Agents", "roles", "tester", "done", "P1-move-test");
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "done"));
        Directory.Move(fx.TodoTaskDir, dest);

        var handler = new EvidenceHandler(fx);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));

        await engine.PushLocalChangesAsync(new[] { fx.Mapping });

        Assert.Equal(fx.Ids.TaskId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test"));
        Assert.Equal(fx.Ids.EvidencePngId, RemoteIdOf(fx, "Agents/roles/tester/done/P1-move-test/evidence/win-qs.png"));
        Assert.True(handler.AddParentCount > 0, "large-map AutoPush must reparent without a Cloud walk");
        Assert.Contains(handler.KidsOf(fx.Ids.DoneId), id => id == fx.Ids.TaskId);
        Assert.False(Directory.Exists(fx.TodoTaskDir));

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public void WalkRemote_LargeMap_HealsQueueMovesOnceAtRootListing()
    {
        var enginePath = FindSyncEngineSource();
        var src = File.ReadAllText(enginePath);
        var walkAt = src.IndexOf("private async Task WalkRemoteParallelAsync", StringComparison.Ordinal);
        Assert.True(walkAt >= 0, "WalkRemoteParallelAsync must exist");
        var nextAt = src.IndexOf("private Guid? ResolveParentId", walkAt, StringComparison.Ordinal);
        Assert.True(nextAt > walkAt, "ResolveParentId must follow WalkRemoteParallelAsync");
        var body = src.Substring(walkAt, nextAt - walkAt);
        var healAt = body.IndexOf("HealAllMappedQueueMovesAsync", StringComparison.Ordinal);
        Assert.True(healAt >= 0, "large-map walk must still heal queue-moves");
        var rootGuardAt = body.LastIndexOf("string.IsNullOrEmpty(relativeParent)", healAt, StringComparison.Ordinal);
        Assert.True(rootGuardAt >= 0 && rootGuardAt < healAt,
            "HealAllMappedQueueMoves must run at the large-map root listing, not after every folder");
        Assert.Equal(healAt, body.IndexOf("HealAllMappedQueueMovesAsync", healAt, StringComparison.Ordinal));
        Assert.DoesNotContain(
            "HealAllMappedQueueMovesAsync",
            body.Substring(healAt + "HealAllMappedQueueMovesAsync".Length));
    }

    [Fact]
    public async Task Reconcile_LargeMap_LeftoverEmptyRemoteId_BindsWithoutPerFolderHealAll()
    {
        var fx = CreateBoundFolderFixture(includeEvidenceOnCloud: true);
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/devops/done/P1-install-test/evidence",
            IsFolder = true,
            SizeBytes = 8
        });
        fx.Store.Upsert(new SyncItemMeta
        {
            MappingId = fx.Mapping.Id,
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.Empty,
            RelativePath = "Agents/roles/devops/done/P1-install-test/evidence/win-qs.png",
            IsFolder = false,
            SizeBytes = 8
        });

        var handler = new EvidenceHandler(fx);
        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            File.WriteAllText(Path.Combine(fx.Root, name), "x");
            var id = Guid.NewGuid();
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = id,
                ParentRemoteId = fx.Ids.CloudFolderId,
                RelativePath = name,
                IsFolder = false,
                SizeBytes = 1,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("x"))
            });
            handler.SeedChild(fx.Ids.CloudFolderId, id, CloudEntityCodes.TypeCloudFileId, name);
        }

        for (var i = 0; i < 12; i++)
        {
            var leaf = $"P1-left-{i:D2}";
            var dir = Path.Combine(fx.Root, "Agents", "roles", "devops", "done", leaf);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "index.html"), "left");
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = Guid.Empty,
                ParentRemoteId = fx.Ids.DoneId,
                RelativePath = $"Agents/roles/devops/done/{leaf}",
                IsFolder = true,
                SizeBytes = 4
            });
        }

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));
        await engine.ReconcileAllAsync(new[] { fx.Mapping });

        Assert.Equal(fx.Ids.EvidenceFolderId, RemoteIdOf(fx, "Agents/roles/devops/done/P1-install-test/evidence"));
        Assert.Equal(fx.Ids.EvidencePngId, RemoteIdOf(fx, "Agents/roles/devops/done/P1-install-test/evidence/win-qs.png"));
        Assert.True(
            handler.GetEntitiesCount < 400,
            $"per-folder HealAll must not explode GetEntities (count={handler.GetEntitiesCount})");

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public void ReconcileOneRoot_LargeMap_ApplyLocalLeftoverBeforeWalkRemote()
    {
        var enginePath = FindSyncEngineSource();
        var src = File.ReadAllText(enginePath);
        var oneRootAt = src.IndexOf("private async Task ReconcileOneRootAsync", StringComparison.Ordinal);
        Assert.True(oneRootAt >= 0, "ReconcileOneRootAsync must exist");
        var nextAt = src.IndexOf("private void InventoryLocalIntoStore", oneRootAt, StringComparison.Ordinal);
        Assert.True(nextAt > oneRootAt, "InventoryLocalIntoStore must follow ReconcileOneRootAsync");
        var body = src.Substring(oneRootAt, nextAt - oneRootAt);
        var leftoverAt = body.IndexOf("BindUnboundMappedQueueLeftoversAsync", StringComparison.Ordinal);
        var walkAt = body.IndexOf("WalkRemoteAsync", StringComparison.Ordinal);
        Assert.True(leftoverAt >= 0, "large-map Reconcile must bind leftover queue-task files before the Cloud walk");
        Assert.True(walkAt > leftoverAt, "leftover queue-task bind must run before WalkRemoteAsync on the large map");
        Assert.DoesNotContain("ResumeUnfinishedCloudMeta()", body);
        Assert.Contains("AutoPushMaxBoundItems", body);
    }

    [Fact]
    public async Task Reconcile_LargeMap_UnboundLeftoverProgress_BindsBeforeCloudMetaWalk()
    {
        var fx = CreateBoundFolderFixture(includeEvidenceOnCloud: true);
        var testerRoleId = Guid.NewGuid();
        var progressId = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "progress"));
        var leftoverDir = Path.Combine(
            fx.Root, "Agents", "roles", "tester", "progress", "P1-leftover-progress");
        var leftoverEvidence = Path.Combine(leftoverDir, "evidence");
        Directory.CreateDirectory(leftoverEvidence);
        File.WriteAllText(Path.Combine(leftoverDir, "index.html"), "leftover-body");
        File.WriteAllText(Path.Combine(leftoverEvidence, "win-qs.png"), "png-bytes");

        fx.Store.Upsert(Folder(fx.Mapping.Id, fx.Ids.RolesId, testerRoleId, "Agents/roles/tester"));
        fx.Store.Upsert(Folder(fx.Mapping.Id, testerRoleId, progressId, "Agents/roles/tester/progress"));

        var handler = new EvidenceHandler(fx);
        handler.SeedChild(fx.Ids.RolesId, testerRoleId, CloudEntityCodes.TypeCloudFolderId, "tester");
        handler.SeedChild(testerRoleId, progressId, CloudEntityCodes.TypeCloudFolderId, "progress");
        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            File.WriteAllText(Path.Combine(fx.Root, name), "x");
            var id = Guid.NewGuid();
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = id,
                ParentRemoteId = fx.Ids.CloudFolderId,
                RelativePath = name,
                IsFolder = false,
                SizeBytes = 1,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("x"))
            });
            handler.SeedChild(fx.Ids.CloudFolderId, id, CloudEntityCodes.TypeCloudFileId, name);
        }

        Guid folderAtFirstCloudMeta = Guid.Empty;
        Guid fileAtFirstCloudMeta = Guid.Empty;
        var sawCloudMeta = false;
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http))
        {
            OnLiveStatus = status =>
            {
                if (sawCloudMeta || status.Step != MappedSyncPipelineStep.CloudMeta)
                    return;
                sawCloudMeta = true;
                folderAtFirstCloudMeta = RemoteIdOrEmpty(
                    fx, "Agents/roles/tester/progress/P1-leftover-progress");
                fileAtFirstCloudMeta = RemoteIdOrEmpty(
                    fx, "Agents/roles/tester/progress/P1-leftover-progress/evidence/win-qs.png");
            }
        };

        await engine.ReconcileAllAsync(new[] { fx.Mapping });

        Assert.True(sawCloudMeta, "large-map Reconcile must emit CloudMeta");
        Assert.NotEqual(Guid.Empty, folderAtFirstCloudMeta);
        Assert.NotEqual(Guid.Empty, fileAtFirstCloudMeta);
        AssertBound(fx, "Agents/roles/tester/progress/P1-leftover-progress");
        AssertBound(fx, "Agents/roles/tester/progress/P1-leftover-progress/index.html");
        AssertBound(fx, "Agents/roles/tester/progress/P1-leftover-progress/evidence/win-qs.png");
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.MetaDir, "cloud-sync-metadata.json")));
        Assert.True(doc.RootElement.GetProperty("LastSync").TryGetProperty(fx.Mapping.Id, out _));

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_LargeMap_LeftoverNativeAddFileHang_StillBindsProgressEvidenceBeforeWalk()
    {
        var fx = CreateBoundFolderFixture(includeEvidenceOnCloud: true);
        var testerRoleId = Guid.NewGuid();
        var doneId = Guid.NewGuid();
        var progressId = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "done"));
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "progress"));
        var nativeDir = Path.Combine(
            fx.Root, "Agents", "roles", "tester", "done", "P1-leftover-native",
            "live-verify", "bin", "release", "native");
        Directory.CreateDirectory(nativeDir);
        File.WriteAllBytes(Path.Combine(nativeDir, "webview2loader.dll"), new byte[] { 1, 2, 3, 4 });
        var leftoverDir = Path.Combine(
            fx.Root, "Agents", "roles", "tester", "progress", "P1-leftover-progress");
        var leftoverEvidence = Path.Combine(leftoverDir, "evidence");
        Directory.CreateDirectory(leftoverEvidence);
        File.WriteAllText(Path.Combine(leftoverDir, "index.html"), "leftover-body");
        File.WriteAllText(Path.Combine(leftoverEvidence, "win-qs.png"), "png-bytes");

        fx.Store.Upsert(Folder(fx.Mapping.Id, fx.Ids.RolesId, testerRoleId, "Agents/roles/tester"));
        fx.Store.Upsert(Folder(fx.Mapping.Id, testerRoleId, doneId, "Agents/roles/tester/done"));
        fx.Store.Upsert(Folder(fx.Mapping.Id, testerRoleId, progressId, "Agents/roles/tester/progress"));

        var handler = new EvidenceHandler(fx) { HangNativeAddFile = true };
        handler.SeedChild(fx.Ids.RolesId, testerRoleId, CloudEntityCodes.TypeCloudFolderId, "tester");
        handler.SeedChild(testerRoleId, doneId, CloudEntityCodes.TypeCloudFolderId, "done");
        handler.SeedChild(testerRoleId, progressId, CloudEntityCodes.TypeCloudFolderId, "progress");
        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            File.WriteAllText(Path.Combine(fx.Root, name), "x");
            var id = Guid.NewGuid();
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = id,
                ParentRemoteId = fx.Ids.CloudFolderId,
                RelativePath = name,
                IsFolder = false,
                SizeBytes = 1,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("x"))
            });
            handler.SeedChild(fx.Ids.CloudFolderId, id, CloudEntityCodes.TypeCloudFileId, name);
        }

        Guid folderAtFirstCloudMeta = Guid.Empty;
        Guid fileAtFirstCloudMeta = Guid.Empty;
        var sawCloudMeta = false;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http))
        {
            OnLiveStatus = status =>
            {
                if (sawCloudMeta || status.Step != MappedSyncPipelineStep.CloudMeta)
                    return;
                sawCloudMeta = true;
                folderAtFirstCloudMeta = RemoteIdOrEmpty(
                    fx, "Agents/roles/tester/progress/P1-leftover-progress");
                fileAtFirstCloudMeta = RemoteIdOrEmpty(
                    fx, "Agents/roles/tester/progress/P1-leftover-progress/evidence/win-qs.png");
                cts.Cancel();
            }
        };

        try
        {
            await engine.ReconcileAllAsync(new[] { fx.Mapping }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Native AddFile may hang after CloudMeta; leftover progress evidence must already be bound.
        }

        Assert.True(sawCloudMeta, "leftover native AddFile hang must not stall CloudMeta");
        Assert.NotEqual(Guid.Empty, folderAtFirstCloudMeta);
        Assert.NotEqual(Guid.Empty, fileAtFirstCloudMeta);
        AssertBound(fx, "Agents/roles/tester/progress/P1-leftover-progress/evidence/win-qs.png");

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_LargeMap_ResumeCloudMeta_BindsLeftoverEvidenceWithoutNativeAddFile()
    {
        var fx = CreateBoundFolderFixture(includeEvidenceOnCloud: true);
        var testerRoleId = Guid.NewGuid();
        var doneId = Guid.NewGuid();
        var progressId = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "done"));
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "progress"));
        var nativeDir = Path.Combine(
            fx.Root, "Agents", "roles", "tester", "done", "P1-leftover-native",
            "live-verify", "bin", "release", "native");
        Directory.CreateDirectory(nativeDir);
        File.WriteAllBytes(Path.Combine(nativeDir, "webview2loader.dll"), new byte[] { 1, 2, 3, 4 });
        var leftoverDir = Path.Combine(
            fx.Root, "Agents", "roles", "tester", "progress", "P1-leftover-progress");
        var leftoverEvidence = Path.Combine(leftoverDir, "evidence");
        Directory.CreateDirectory(leftoverEvidence);
        File.WriteAllText(Path.Combine(leftoverDir, "index.html"), "leftover-body");
        File.WriteAllText(Path.Combine(leftoverEvidence, "win-qs.png"), "png-bytes");

        fx.Store.Upsert(Folder(fx.Mapping.Id, fx.Ids.RolesId, testerRoleId, "Agents/roles/tester"));
        fx.Store.Upsert(Folder(fx.Mapping.Id, testerRoleId, doneId, "Agents/roles/tester/done"));
        fx.Store.Upsert(Folder(fx.Mapping.Id, testerRoleId, progressId, "Agents/roles/tester/progress"));

        var handler = new EvidenceHandler(fx) { HangNativeAddFile = true };
        handler.SeedChild(fx.Ids.RolesId, testerRoleId, CloudEntityCodes.TypeCloudFolderId, "tester");
        handler.SeedChild(testerRoleId, doneId, CloudEntityCodes.TypeCloudFolderId, "done");
        handler.SeedChild(testerRoleId, progressId, CloudEntityCodes.TypeCloudFolderId, "progress");
        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            File.WriteAllText(Path.Combine(fx.Root, name), "x");
            var id = Guid.NewGuid();
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = id,
                ParentRemoteId = fx.Ids.CloudFolderId,
                RelativePath = name,
                IsFolder = false,
                SizeBytes = 1,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("x"))
            });
            handler.SeedChild(fx.Ids.CloudFolderId, id, CloudEntityCodes.TypeCloudFileId, name);
        }

        new MappedSyncResumeCursorStore(fx.MetaDir).Save(new MappedSyncResumeCursor
        {
            MappingId = fx.Mapping.Id,
            Step = MappedSyncPipelineStep.CloudMeta,
            RelativePath = "",
            SettledFolders = new List<string> { "" },
            Complete = false
        });

        Guid fileAtFirstCloudMeta = Guid.Empty;
        var sawCloudMeta = false;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http))
        {
            OnLiveStatus = status =>
            {
                if (sawCloudMeta || status.Step != MappedSyncPipelineStep.CloudMeta)
                    return;
                sawCloudMeta = true;
                fileAtFirstCloudMeta = RemoteIdOrEmpty(
                    fx, "Agents/roles/tester/progress/P1-leftover-progress/evidence/win-qs.png");
                cts.Cancel();
            }
        };

        try
        {
            await engine.ReconcileAllAsync(new[] { fx.Mapping }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Resume must reach CloudMeta; leftover evidence binds before that walk.
        }

        Assert.True(sawCloudMeta, "CloudMeta resume must reach CloudMeta after MSC3 inventory");
        Assert.NotEqual(Guid.Empty, fileAtFirstCloudMeta);
        AssertBound(fx, "Agents/roles/tester/progress/P1-leftover-progress/evidence/win-qs.png");

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public void HealMappedQueueMoves_LargeMap_SkipsBindLeftoverBeforeLeftoverApplyLocal()
    {
        var healPath = FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.QueueMoveHeal.cs");
        var heal = File.ReadAllText(healPath);
        var healAt = heal.IndexOf("private async Task<int> HealMappedQueueMovesAsync", StringComparison.Ordinal);
        Assert.True(healAt >= 0, "HealMappedQueueMovesAsync must exist");
        var nextAt = heal.IndexOf("private async Task<int> AdoptUnboundQueueTaskFoldersAsync", healAt, StringComparison.Ordinal);
        Assert.True(nextAt > healAt, "AdoptUnbound must follow HealMappedQueueMoves");
        var body = heal.Substring(healAt, nextAt - healAt);
        Assert.Contains("AutoPushMaxBoundItems", body);
        var bindAt = body.IndexOf("BindLeftoverQueueTaskFilesAsync", StringComparison.Ordinal);
        Assert.True(bindAt >= 0, "small-map heal still binds leftover queue files");
        var largeAt = body.IndexOf("AutoPushMaxBoundItems", StringComparison.Ordinal);
        Assert.True(largeAt >= 0 && largeAt < bindAt,
            "large-map heal must skip BindLeftoverQueueTaskFiles before leftover ApplyLocal");

        var enginePath = FindSyncEngineSource();
        var src = File.ReadAllText(enginePath);
        var oneRootAt = src.IndexOf("private async Task ReconcileOneRootAsync", StringComparison.Ordinal);
        var inventoryAt = src.IndexOf("private void InventoryLocalIntoStore", oneRootAt, StringComparison.Ordinal);
        var oneRoot = src.Substring(oneRootAt, inventoryAt - oneRootAt);
        Assert.Contains("InventoryLocalIntoStore(mapping);", oneRoot);
        var leftoverAt = oneRoot.IndexOf("BindUnboundMappedQueueLeftoversAsync", StringComparison.Ordinal);
        var bindAfterAt = oneRoot.IndexOf("BindLeftoverQueueTaskFilesAsync", StringComparison.Ordinal);
        var walkAt = oneRoot.IndexOf("WalkRemoteAsync", StringComparison.Ordinal);
        Assert.True(leftoverAt >= 0 && walkAt > leftoverAt,
            "leftover queue-task bind must run before WalkRemoteAsync on the large map");
        Assert.True(bindAfterAt > leftoverAt,
            "large-map leftover queue-task bind must run before BindLeftoverQueueTaskFiles");

        var resumeSkipAt = oneRoot.IndexOf("ResumeSkipsLocalInventory", StringComparison.Ordinal);
        var inventoryCallAt = oneRoot.IndexOf("InventoryLocalIntoStore(mapping);", StringComparison.Ordinal);
        Assert.True(resumeSkipAt >= 0 && inventoryCallAt > resumeSkipAt,
            "SRC1 resume must still inventory new local paths");
    }

    [Fact]
    public void ReconcileOneRoot_LargeMap_LeftoverApplyLocalBeforeByIdHidePrune()
    {
        var enginePath = FindSyncEngineSource();
        var src = File.ReadAllText(enginePath);
        var oneRootAt = src.IndexOf("private async Task ReconcileOneRootAsync", StringComparison.Ordinal);
        Assert.True(oneRootAt >= 0, "ReconcileOneRootAsync must exist");
        var nextAt = src.IndexOf("private void InventoryLocalIntoStore", oneRootAt, StringComparison.Ordinal);
        Assert.True(nextAt > oneRootAt, "InventoryLocalIntoStore must follow ReconcileOneRootAsync");
        var body = src.Substring(oneRootAt, nextAt - oneRootAt);
        var leftoverAt = body.IndexOf("BindUnboundMappedQueueLeftoversAsync", StringComparison.Ordinal);
        var pruneAt = body.IndexOf("PruneHiddenMappedByIdAsync", StringComparison.Ordinal);
        var walkAt = body.IndexOf("WalkRemoteAsync", StringComparison.Ordinal);
        Assert.True(leftoverAt >= 0, "large-map Reconcile must bind leftover queue-task files");
        Assert.True(pruneAt > leftoverAt,
            "large-map leftover queue-task bind must run before by-id hide prune of every bound row");
        Assert.True(walkAt > leftoverAt, "leftover queue-task bind must run before WalkRemoteAsync on the large map");
        Assert.Contains("AutoPushMaxBoundItems", body);
    }

    [Fact]
    public async Task Reconcile_LargeMap_LeftoverNativePath_BindsBeforeByIdHidePrune()
    {
        var fx = CreateBoundFolderFixture(includeEvidenceOnCloud: true);
        var testerRoleId = Guid.NewGuid();
        var doneId = Guid.NewGuid();
        var progressId = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "done"));
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "progress"));
        var nativeDir = Path.Combine(
            fx.Root, "Agents", "roles", "tester", "done", "P1-leftover-native",
            "live-verify", "bin", "release", "native");
        Directory.CreateDirectory(nativeDir);
        File.WriteAllBytes(Path.Combine(nativeDir, "webview2loader.dll"), new byte[] { 1, 2, 3, 4 });
        var leftoverDir = Path.Combine(
            fx.Root, "Agents", "roles", "tester", "progress", "P1-leftover-progress");
        var leftoverEvidence = Path.Combine(leftoverDir, "evidence");
        Directory.CreateDirectory(leftoverEvidence);
        File.WriteAllText(Path.Combine(leftoverDir, "index.html"), "leftover-body");
        File.WriteAllText(Path.Combine(leftoverEvidence, "win-qs.png"), "png-bytes");

        fx.Store.Upsert(Folder(fx.Mapping.Id, fx.Ids.RolesId, testerRoleId, "Agents/roles/tester"));
        fx.Store.Upsert(Folder(fx.Mapping.Id, testerRoleId, doneId, "Agents/roles/tester/done"));
        fx.Store.Upsert(Folder(fx.Mapping.Id, testerRoleId, progressId, "Agents/roles/tester/progress"));

        var handler = new EvidenceHandler(fx) { HangById = true };
        handler.SeedChild(fx.Ids.RolesId, testerRoleId, CloudEntityCodes.TypeCloudFolderId, "tester");
        handler.SeedChild(testerRoleId, doneId, CloudEntityCodes.TypeCloudFolderId, "done");
        handler.SeedChild(testerRoleId, progressId, CloudEntityCodes.TypeCloudFolderId, "progress");
        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            File.WriteAllText(Path.Combine(fx.Root, name), "x");
            var id = Guid.NewGuid();
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = id,
                ParentRemoteId = fx.Ids.CloudFolderId,
                RelativePath = name,
                IsFolder = false,
                SizeBytes = 1,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("x"))
            });
            handler.SeedChild(fx.Ids.CloudFolderId, id, CloudEntityCodes.TypeCloudFileId, name);
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));
        try
        {
            await engine.ReconcileAllAsync(new[] { fx.Mapping }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // By-id hide prune may still hang after leftover bind; leftover evidence must already be bound.
            // Native / bin uploads stay FileBytes so leftover bind cannot stall on native AddFile.
        }

        Assert.True(handler.GetEntitiesByIdCount == 0 || RemoteIdOrEmpty(
                fx, "Agents/roles/tester/progress/P1-leftover-progress/evidence/win-qs.png") != Guid.Empty,
            "nested progress evidence must bind even when large-map by-id hide prune hangs");
        AssertBound(fx, "Agents/roles/tester/progress/P1-leftover-progress");
        AssertBound(fx, "Agents/roles/tester/progress/P1-leftover-progress/index.html");
        AssertBound(fx, "Agents/roles/tester/progress/P1-leftover-progress/evidence/win-qs.png");
        var nativeId = RemoteIdOrEmpty(
            fx, "Agents/roles/tester/done/P1-leftover-native/live-verify/bin/release/native/webview2loader.dll");
        if (nativeId == Guid.Empty)
        {
            Assert.Null(fx.Store.GetLastSyncUtc(fx.Mapping.Id));
        }
        else
        {
            AssertBound(fx, "Agents/roles/tester/done/P1-leftover-native/live-verify/bin/release/native/webview2loader.dll");
        }

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_LargeMap_PollutedSiblingCursor_StillUploadsLeftoverNativeAndEvidence()
    {
        var fx = CreateBoundFolderFixture(includeEvidenceOnCloud: true);
        var testerRoleId = Guid.NewGuid();
        var progressId = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(fx.Root, "Agents", "roles", "tester", "progress"));
        var leftoverDir = Path.Combine(
            fx.Root, "Agents", "roles", "tester", "progress", "P1-leftover-progress");
        var leftoverEvidence = Path.Combine(leftoverDir, "evidence");
        Directory.CreateDirectory(leftoverEvidence);
        File.WriteAllText(Path.Combine(leftoverDir, "index.html"), "leftover-body");
        File.WriteAllText(Path.Combine(leftoverEvidence, "win-qs.png"), "png-bytes");
        var nativeDir = Path.Combine(
            fx.Root, "Agents", "roles", "tester", "progress", "P1-leftover-progress",
            "live-verify", "bin", "native");
        Directory.CreateDirectory(nativeDir);
        File.WriteAllBytes(Path.Combine(nativeDir, "webview2loader.dll"), new byte[] { 9, 8, 7 });

        fx.Store.Upsert(Folder(fx.Mapping.Id, fx.Ids.RolesId, testerRoleId, "Agents/roles/tester"));
        fx.Store.Upsert(Folder(fx.Mapping.Id, testerRoleId, progressId, "Agents/roles/tester/progress"));

        var handler = new EvidenceHandler(fx);
        handler.SeedChild(fx.Ids.RolesId, testerRoleId, CloudEntityCodes.TypeCloudFolderId, "tester");
        handler.SeedChild(testerRoleId, progressId, CloudEntityCodes.TypeCloudFolderId, "progress");
        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            File.WriteAllText(Path.Combine(fx.Root, name), "x");
            var id = Guid.NewGuid();
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = id,
                ParentRemoteId = fx.Ids.CloudFolderId,
                RelativePath = name,
                IsFolder = false,
                SizeBytes = 1,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("x"))
            });
            handler.SeedChild(fx.Ids.CloudFolderId, id, CloudEntityCodes.TypeCloudFileId, name);
        }

        new MappedSyncResumeCursorStore(fx.MetaDir).Save(new MappedSyncResumeCursor
        {
            MappingId = fx.Mapping.Id,
            Step = MappedSyncPipelineStep.CloudMeta,
            RelativePath = "at-msc3-agents-test-sibling",
            SettledFolders = new List<string> { "", "at-msc3-agents-test-sibling", "child_user_test_1" },
            Complete = false
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));
        await engine.ReconcileAllAsync(new[] { fx.Mapping });

        AssertBound(fx, "Agents/roles/tester/progress/P1-leftover-progress/evidence/win-qs.png");
        AssertBound(fx, "Agents/roles/tester/progress/P1-leftover-progress/live-verify/bin/native/webview2loader.dll");
        var cursor = new MappedSyncResumeCursorStore(fx.MetaDir).TryGetUnsettled(fx.Mapping.Id);
        if (cursor != null)
        {
            Assert.DoesNotContain("at-msc3-agents-test-sibling", cursor.SettledFolders);
            Assert.DoesNotContain("child_user_test_1", cursor.SettledFolders);
            Assert.DoesNotContain("at-msc3-agents-test-sibling", cursor.RelativePath);
        }

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public async Task Reconcile_LargeMap_ResumeCloudMeta_QueueMove_ReparentsAndUploadsNestedEvidence()
    {
        var fx = CreateQueueMoveFixture();
        var dest = Path.Combine(fx.Root, "Agents", "roles", "tester", "progress", "P1-move-test");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        Directory.Move(fx.TodoTaskDir, dest);
        var handler = new EvidenceHandler(fx);
        for (var i = 0; i < 501; i++)
        {
            var name = $"bulk-{i:D3}.txt";
            File.WriteAllText(Path.Combine(fx.Root, name), "x");
            var id = Guid.NewGuid();
            fx.Store.Upsert(new SyncItemMeta
            {
                MappingId = fx.Mapping.Id,
                RemoteId = id,
                ParentRemoteId = fx.Ids.CloudFolderId,
                RelativePath = name,
                IsFolder = false,
                SizeBytes = 1,
                ContentHash = ContentHashUtil.Sha256Hex(Encoding.UTF8.GetBytes("x"))
            });
            handler.SeedChild(fx.Ids.CloudFolderId, id, CloudEntityCodes.TypeCloudFileId, name);
        }

        new MappedSyncResumeCursorStore(fx.MetaDir).Save(new MappedSyncResumeCursor
        {
            MappingId = fx.Mapping.Id,
            Step = MappedSyncPipelineStep.CloudMeta,
            RelativePath = "",
            SettledFolders = new List<string>(),
            Complete = false
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var engine = new SyncEngine(fx.Store, new CloudApiService(http));
        await engine.ReconcileAllAsync(new[] { fx.Mapping });

        Assert.Equal(fx.Ids.TaskId, RemoteIdOf(fx, "Agents/roles/tester/progress/P1-move-test"));
        AssertBound(fx, "Agents/roles/tester/progress/P1-move-test/index.html");
        AssertBound(fx, "Agents/roles/tester/progress/P1-move-test/evidence");
        AssertBound(fx, "Agents/roles/tester/progress/P1-move-test/evidence/win-qs.png");
        Assert.DoesNotContain(fx.Store.GetAll(fx.Mapping.Id), m =>
            SyncPathUtil.Normalize(m.RelativePath)
                .StartsWith("agents/roles/tester/todo/p1-move-test", StringComparison.Ordinal));
        Assert.True(handler.AddParentCount > 0, "resume CloudMeta must still reparent the gone todo leaf");

        TryDelete(fx.Root);
        TryDelete(fx.MetaDir);
    }

    [Fact]
    public void Classify_QueueMove_KeepsUnsetEvidenceFilesAsAdded()
    {
        var folderId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var todoParent = Guid.NewGuid();
        var store = new List<SyncItemMeta>
        {
            new()
            {
                MappingId = "m",
                RemoteId = folderId,
                ParentRemoteId = todoParent,
                RelativePath = "Agents/roles/tester/todo/P1-move-test",
                IsFolder = true,
                SizeBytes = 12
            },
            new()
            {
                MappingId = "m",
                RemoteId = fileId,
                ParentRemoteId = folderId,
                RelativePath = "Agents/roles/tester/todo/P1-move-test/index.html",
                IsFolder = false,
                SizeBytes = 12
            }
        };
        var fs = new List<FsEntry>
        {
            new()
            {
                RelativePath = "Agents/roles/tester/progress/P1-move-test",
                IsFolder = true,
                SizeBytes = 20
            },
            new()
            {
                RelativePath = "Agents/roles/tester/progress/P1-move-test/index.html",
                IsFolder = false,
                SizeBytes = 12
            },
            new()
            {
                RelativePath = "Agents/roles/tester/progress/P1-move-test/evidence",
                IsFolder = true,
                SizeBytes = 8
            },
            new()
            {
                RelativePath = "Agents/roles/tester/progress/P1-move-test/evidence/win-qs.png",
                IsFolder = false,
                SizeBytes = 8
            }
        };

        var changes = new LocalChangeClassifier().Classify(fs, store);
        Assert.Single(changes.OfType<LocalChange.Renamed>());
        var added = changes.OfType<LocalChange.Added>()
            .Select(a => SyncPathUtil.Normalize(a.Entry.RelativePath))
            .ToList();
        Assert.Contains("agents/roles/tester/progress/p1-move-test/evidence", added);
        Assert.Contains("agents/roles/tester/progress/p1-move-test/evidence/win-qs.png", added);
        Assert.Empty(changes.OfType<LocalChange.Removed>());
    }

    [Fact]
    public void OrderLocalAdds_UploadsNestedEvidenceBeforeNewTaskFolders()
    {
        var adds = new[]
        {
            Added("Agents/roles/frontend-developer/progress/P1-new-task", isFolder: true),
            Added("Agents/roles/frontend-developer/progress/P1-new-task/index.html", isFolder: false),
            Added("Agents/roles/devops/done/P1-install-test/evidence", isFolder: true),
            Added("Agents/roles/devops/done/P1-install-test/evidence/install-pf.log", isFolder: false)
        };
        var ordered = SyncEngine.OrderLocalAddsForSettle(adds)
            .Select(a => SyncPathUtil.Normalize(a.Entry.RelativePath))
            .ToList();
        Assert.Equal("agents/roles/devops/done/p1-install-test/evidence", ordered[0]);
        Assert.Equal("agents/roles/devops/done/p1-install-test/evidence/install-pf.log", ordered[1]);
        Assert.Equal("agents/roles/frontend-developer/progress/p1-new-task", ordered[2]);
        Assert.Equal("agents/roles/frontend-developer/progress/p1-new-task/index.html", ordered[3]);
        Assert.True(AgentsRoleQueuePaths.IsNestedUnderQueueTask(
            "Agents/roles/devops/done/P1-install-test/evidence/install-pf.log"));
        Assert.False(AgentsRoleQueuePaths.IsNestedUnderQueueTask(
            "Agents/roles/frontend-developer/progress/P1-new-task"));
    }

    private static LocalChange.Added Added(string relativePath, bool isFolder) =>
        new(new FsEntry { RelativePath = relativePath, IsFolder = isFolder, SizeBytes = isFolder ? 0 : 4 });

    private static void AssertBound(Fixture fx, string relativePath)
    {
        var want = SyncPathUtil.Normalize(relativePath);
        var row = fx.Store.GetAll(fx.Mapping.Id)
            .FirstOrDefault(m => SyncPathUtil.Normalize(m.RelativePath) == want);
        Assert.NotNull(row);
        Assert.NotEqual(Guid.Empty, row!.RemoteId);
    }

    private static Guid RemoteIdOf(Fixture fx, string relativePath)
    {
        var want = SyncPathUtil.Normalize(relativePath);
        var row = fx.Store.GetAll(fx.Mapping.Id)
            .FirstOrDefault(m => SyncPathUtil.Normalize(m.RelativePath) == want);
        Assert.NotNull(row);
        return row!.RemoteId;
    }

    private static Guid RemoteIdOrEmpty(Fixture fx, string relativePath)
    {
        var want = SyncPathUtil.Normalize(relativePath);
        var row = fx.Store.GetAll(fx.Mapping.Id)
            .FirstOrDefault(m => SyncPathUtil.Normalize(m.RelativePath) == want);
        return row?.RemoteId ?? Guid.Empty;
    }

    private static Fixture CreateBoundFolderFixture(bool includeEvidenceOnCloud)
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-left-ev-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-msc3-left-ev-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);

        var task = Path.Combine(root, "Agents", "roles", "devops", "done", "P1-install-test");
        var evidence = Path.Combine(task, "evidence");
        Directory.CreateDirectory(evidence);
        File.WriteAllText(Path.Combine(task, "index.html"), "install-body");
        File.WriteAllText(Path.Combine(evidence, "install-pf.log"), "pf-ok");
        File.WriteAllBytes(Path.Combine(evidence, "win-qs.png"), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        File.WriteAllText(Path.Combine(root, "keep.txt"), "keep-warm");

        var mappingId = Guid.NewGuid().ToString("N");
        var ids = new EvidenceIds();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(Folder(mappingId, ids.CloudFolderId, ids.AgentsId, "Agents"));
        store.Upsert(Folder(mappingId, ids.AgentsId, ids.RolesId, "Agents/roles"));
        store.Upsert(Folder(mappingId, ids.RolesId, ids.RoleId, "Agents/roles/devops"));
        store.Upsert(Folder(mappingId, ids.RoleId, ids.DoneId, "Agents/roles/devops/done"));
        store.Upsert(Folder(mappingId, ids.DoneId, ids.TaskId, "Agents/roles/devops/done/P1-install-test"));
        store.Upsert(FileMeta(mappingId, ids.TaskId, ids.IndexId,
            "Agents/roles/devops/done/P1-install-test/index.html", "install-body"));
        store.Upsert(FileMeta(mappingId, ids.CloudFolderId, ids.KeepId, "keep.txt", "keep-warm"));

        return new Fixture(root, metaDir, store, new SyncMappingInfo
        {
            Id = mappingId,
            CloudFolderId = ids.CloudFolderId,
            LocalRootPath = root
        }, task, ids, includeEvidenceOnCloud);
    }

    private static Fixture CreateQueueMoveFixture(bool bindNestedEvidence = false)
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-move-ev-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-msc3-move-ev-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);

        var todoTask = Path.Combine(root, "Agents", "roles", "tester", "todo", "P1-move-test");
        var evidence = Path.Combine(todoTask, "evidence");
        Directory.CreateDirectory(evidence);
        Directory.CreateDirectory(Path.Combine(root, "Agents", "roles", "tester", "progress"));
        Directory.CreateDirectory(Path.Combine(root, "Agents", "roles", "tester", "done"));
        File.WriteAllText(Path.Combine(todoTask, "index.html"), "move-body-12");
        File.WriteAllBytes(Path.Combine(evidence, "win-qs.png"), new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 });
        File.WriteAllText(Path.Combine(root, "keep.txt"), "keep-warm");

        var mappingId = Guid.NewGuid().ToString("N");
        var ids = new EvidenceIds();
        var store = new JsonSyncMetadataStore(metaDir);
        store.Upsert(Folder(mappingId, ids.CloudFolderId, ids.AgentsId, "Agents"));
        store.Upsert(Folder(mappingId, ids.AgentsId, ids.RolesId, "Agents/roles"));
        store.Upsert(Folder(mappingId, ids.RolesId, ids.RoleId, "Agents/roles/tester"));
        store.Upsert(Folder(mappingId, ids.RoleId, ids.TodoId, "Agents/roles/tester/todo"));
        store.Upsert(Folder(mappingId, ids.RoleId, ids.ProgressId, "Agents/roles/tester/progress"));
        store.Upsert(Folder(mappingId, ids.RoleId, ids.DoneId, "Agents/roles/tester/done"));
        store.Upsert(Folder(mappingId, ids.TodoId, ids.TaskId, "Agents/roles/tester/todo/P1-move-test"));
        store.Upsert(FileMeta(mappingId, ids.TaskId, ids.IndexId,
            "Agents/roles/tester/todo/P1-move-test/index.html", "move-body-12"));
        store.Upsert(FileMeta(mappingId, ids.CloudFolderId, ids.KeepId, "keep.txt", "keep-warm"));
        if (bindNestedEvidence)
        {
            store.Upsert(Folder(mappingId, ids.TaskId, ids.EvidenceFolderId,
                "Agents/roles/tester/todo/P1-move-test/evidence", sizeBytes: 8));
            store.Upsert(FileMetaBytes(mappingId, ids.EvidenceFolderId, ids.EvidencePngId,
                "Agents/roles/tester/todo/P1-move-test/evidence/win-qs.png",
                new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 }));
            store.Upsert(Folder(mappingId, ids.TodoId, ids.TaskId,
                "Agents/roles/tester/todo/P1-move-test", sizeBytes: 20));
        }

        return new Fixture(root, metaDir, store, new SyncMappingInfo
        {
            Id = mappingId,
            CloudFolderId = ids.CloudFolderId,
            LocalRootPath = root
        }, todoTask, ids, IncludeEvidenceOnCloud: bindNestedEvidence);
    }

    private static SyncItemMeta Folder(
        string mappingId, Guid parent, Guid id, string path, long sizeBytes = 0) => new()
    {
        MappingId = mappingId,
        RemoteId = id,
        ParentRemoteId = parent,
        RelativePath = path,
        IsFolder = true,
        SizeBytes = sizeBytes
    };

    private static SyncItemMeta FileMeta(string mappingId, Guid parent, Guid id, string path, string body) =>
        FileMetaBytes(mappingId, parent, id, path, Encoding.UTF8.GetBytes(body));

    private static SyncItemMeta FileMetaBytes(string mappingId, Guid parent, Guid id, string path, byte[] bytes) => new()
    {
        MappingId = mappingId,
        RemoteId = id,
        ParentRemoteId = parent,
        RelativePath = path,
        IsFolder = false,
        SizeBytes = bytes.Length,
        ContentHash = ContentHashUtil.Sha256Hex(bytes)
    };

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { /* ignore */ }
    }

    private static string FindSyncEngineSource() =>
        FindRepoFile("ProtoLink.Communicator.Windows", "Services", "Sync", "SyncEngine.cs");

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

    private sealed class EvidenceIds
    {
        public Guid CloudFolderId { get; } = Guid.NewGuid();
        public Guid AgentsId { get; } = Guid.NewGuid();
        public Guid RolesId { get; } = Guid.NewGuid();
        public Guid RoleId { get; } = Guid.NewGuid();
        public Guid TodoId { get; } = Guid.NewGuid();
        public Guid ProgressId { get; } = Guid.NewGuid();
        public Guid DoneId { get; } = Guid.NewGuid();
        public Guid TaskId { get; } = Guid.NewGuid();
        public Guid IndexId { get; } = Guid.NewGuid();
        public Guid KeepId { get; } = Guid.NewGuid();
        public Guid EvidenceFolderId { get; } = Guid.NewGuid();
        public Guid EvidenceLogId { get; } = Guid.NewGuid();
        public Guid EvidencePngId { get; } = Guid.NewGuid();
    }

    private sealed record Fixture(
        string Root,
        string MetaDir,
        JsonSyncMetadataStore Store,
        SyncMappingInfo Mapping,
        string TodoTaskDir,
        EvidenceIds Ids,
        bool IncludeEvidenceOnCloud);

    private sealed class EvidenceHandler : HttpMessageHandler
    {
        private readonly Fixture _fx;
        private readonly Dictionary<Guid, List<(Guid Id, Guid Type, string Code)>> _kids = new();
        private readonly Dictionary<Guid, byte[]> _blobs = new();
        public int AddFileCount { get; private set; }
        public int AddParentCount { get; private set; }
        public int GetFileCount { get; private set; }
        public int GetEntitiesCount { get; private set; }
        public int GetEntitiesByIdCount { get; private set; }
        public int DeleteEntityCount { get; private set; }
        public bool HangGetFile { get; init; }
        public bool HangById { get; init; }
        public bool HangNativeAddFile { get; init; }
        private string _lastAddFileBody = "";

        public void SeedChild(Guid parent, Guid id, Guid type, string code) =>
            Seed(parent, id, type, code);

        public IReadOnlyList<Guid> KidsOf(Guid parent) =>
            _kids.TryGetValue(parent, out var list)
                ? list.Select(x => x.Id).ToList()
                : Array.Empty<Guid>();

        public EvidenceHandler(Fixture fx)
        {
            _fx = fx;
            var ids = fx.Ids;
            Seed(ids.CloudFolderId, ids.AgentsId, CloudEntityCodes.TypeCloudFolderId, "Agents");
            Seed(ids.CloudFolderId, ids.KeepId, CloudEntityCodes.TypeCloudFileId, "keep.txt");
            Seed(ids.AgentsId, ids.RolesId, CloudEntityCodes.TypeCloudFolderId, "roles");
            // Cloud-first rename follow (AT-NDR1-10) uses Cloud display names.
            // Role Cloud name must match the bound disk/meta role, not the temp path.
            var testerTree = Directory.Exists(Path.Combine(fx.Root, "Agents", "roles", "tester"));
            var devopsTree = Directory.Exists(Path.Combine(fx.Root, "Agents", "roles", "devops"));
            Seed(ids.RolesId, ids.RoleId, CloudEntityCodes.TypeCloudFolderId,
                testerTree && !devopsTree ? "tester" : "devops");
            if (testerTree)
            {
                Seed(ids.RoleId, ids.TodoId, CloudEntityCodes.TypeCloudFolderId, "todo");
                Seed(ids.RoleId, ids.ProgressId, CloudEntityCodes.TypeCloudFolderId, "progress");
                Seed(ids.RoleId, ids.DoneId, CloudEntityCodes.TypeCloudFolderId, "done");
                Seed(ids.TodoId, ids.TaskId, CloudEntityCodes.TypeCloudFolderId, "P1-move-test");
                Seed(ids.TaskId, ids.IndexId, CloudEntityCodes.TypeCloudFileId, "index.html");
                if (fx.IncludeEvidenceOnCloud)
                {
                    Seed(ids.TaskId, ids.EvidenceFolderId, CloudEntityCodes.TypeCloudFolderId, "evidence");
                    Seed(ids.EvidenceFolderId, ids.EvidencePngId, CloudEntityCodes.TypeCloudFileId, "win-qs.png");
                    _blobs[ids.EvidencePngId] = new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 };
                }
            }
            else
            {
                Seed(ids.RoleId, ids.DoneId, CloudEntityCodes.TypeCloudFolderId, "done");
                Seed(ids.DoneId, ids.TaskId, CloudEntityCodes.TypeCloudFolderId, "P1-install-test");
                Seed(ids.TaskId, ids.IndexId, CloudEntityCodes.TypeCloudFileId, "index.html");
                if (fx.IncludeEvidenceOnCloud)
                {
                    Seed(ids.TaskId, ids.EvidenceFolderId, CloudEntityCodes.TypeCloudFolderId, "evidence");
                    Seed(ids.EvidenceFolderId, ids.EvidenceLogId, CloudEntityCodes.TypeCloudFileId, "install-pf.log");
                    Seed(ids.EvidenceFolderId, ids.EvidencePngId, CloudEntityCodes.TypeCloudFileId, "win-qs.png");
                }
            }

            _blobs[ids.KeepId] = Encoding.UTF8.GetBytes("keep-warm");
            _blobs[ids.IndexId] = Encoding.UTF8.GetBytes(
                Directory.Exists(Path.Combine(fx.Root, "Agents", "roles", "tester"))
                    ? "move-body-12"
                    : "install-body");
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (path.Contains("GetEntities", StringComparison.OrdinalIgnoreCase))
            {
                GetEntitiesCount++;
                return await GetEntitiesAsync(request, cancellationToken).ConfigureAwait(false);
            }
            if (path.Contains("DeleteEntity", StringComparison.OrdinalIgnoreCase))
            {
                DeleteEntityCount++;
                await ApplyDeleteAsync(request, cancellationToken).ConfigureAwait(false);
                return Ok();
            }
            if (path.Contains("RemoveParent", StringComparison.OrdinalIgnoreCase))
                return Ok();
            if (path.Contains("AddParent", StringComparison.OrdinalIgnoreCase))
            {
                AddParentCount++;
                await ApplyAddParentAsync(request, cancellationToken).ConfigureAwait(false);
                return Ok();
            }
            if (path.Contains("getFile", StringComparison.OrdinalIgnoreCase))
            {
                GetFileCount++;
                if (HangGetFile)
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                var idText = path.Split('/').LastOrDefault() ?? "";
                if (!Guid.TryParse(idText, out var id) || !_blobs.TryGetValue(id, out var bytes))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }
            if (path.Contains("addFile", StringComparison.OrdinalIgnoreCase))
            {
                AddFileCount++;
                if (HangNativeAddFile)
                    await BufferAddFileContentAsync(request, cancellationToken).ConfigureAwait(false);
                if (HangNativeAddFile
                    && _lastAddFileBody.IndexOf("webview2loader.dll", StringComparison.OrdinalIgnoreCase) >= 0)
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                var idText = request.RequestUri?.Query ?? "";
                await CaptureBlobAsync(request, cancellationToken).ConfigureAwait(false);
                _ = idText;
                return Ok();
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
            return Ok();
        }

        private void Seed(Guid parent, Guid id, Guid type, string code)
        {
            if (!_kids.TryGetValue(parent, out var list))
            {
                list = new List<(Guid, Guid, string)>();
                _kids[parent] = list;
            }
            list.Add((id, type, code));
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

        private async Task ApplyDeleteAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content == null) return;
            var body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            Guid id = Guid.Empty;
            if (doc.RootElement.TryGetProperty("id", out var idEl) || doc.RootElement.TryGetProperty("Id", out idEl))
                id = idEl.GetGuid();
            if (id == Guid.Empty) return;
            foreach (var kv in _kids)
                kv.Value.RemoveAll(x => x.Id == id);
            _kids.Remove(id);
        }

        private async Task ApplyAddParentAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content == null) return;
            var body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            Guid child = Guid.Empty;
            Guid parent = Guid.Empty;
            if (doc.RootElement.TryGetProperty("id", out var idEl) || doc.RootElement.TryGetProperty("Id", out idEl))
                child = idEl.GetGuid();
            if (doc.RootElement.TryGetProperty("parentId", out var pEl) || doc.RootElement.TryGetProperty("ParentId", out pEl))
                parent = pEl.GetGuid();
            if (child == Guid.Empty || parent == Guid.Empty) return;
            foreach (var kv in _kids)
                kv.Value.RemoveAll(x => x.Id == child);
            var existing = _kids.Values.SelectMany(v => v).FirstOrDefault(x => x.Id == child);
            var type = existing.Type == Guid.Empty ? CloudEntityCodes.TypeCloudFolderId : existing.Type;
            var code = string.IsNullOrEmpty(existing.Code) ? "P1-move-test" : existing.Code;
            Seed(parent, child, type, code);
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

        private async Task CaptureBlobAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content == null) return;
            var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var q = request.RequestUri?.Query ?? "";
            foreach (var part in q.TrimStart('?').Split('&'))
            {
                var kv = part.Split('=');
                if (kv.Length == 2 && kv[0].Contains("id", StringComparison.OrdinalIgnoreCase)
                    && Guid.TryParse(Uri.UnescapeDataString(kv[1]), out var id))
                    _blobs[id] = bytes;
            }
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
            if (parentId == null
                && doc.RootElement.TryGetProperty("ParentIds", out var parents2)
                && parents2.ValueKind == JsonValueKind.Array
                && parents2.GetArrayLength() > 0)
                parentId = parents2[0].GetGuid();
            var skip = ReadInt(doc.RootElement, "skip", "Skip");
            var take = ReadInt(doc.RootElement, "take", "Take");
            if (doc.RootElement.TryGetProperty("ids", out var idsEl)
                && idsEl.ValueKind == JsonValueKind.Array
                && idsEl.GetArrayLength() > 0)
            {
                GetEntitiesByIdCount++;
                if (HangById)
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                var listById = new List<object>();
                foreach (var idEl in idsEl.EnumerateArray())
                {
                    var id = idEl.GetGuid();
                    var hit = _kids.Values.SelectMany(v => v).FirstOrDefault(x => x.Id == id);
                    if (hit.Id != Guid.Empty)
                        listById.Add(Entity(hit.Id, hit.Type, hit.Code));
                }
                return Json(listById);
            }

            var list = new List<object>();
            if (parentId is Guid pid && _kids.TryGetValue(pid, out var kids))
            {
                IEnumerable<(Guid Id, Guid Type, string Code)> page = kids;
                if (skip > 0)
                    page = page.Skip(skip);
                if (take > 0)
                    page = page.Take(take);
                foreach (var kid in page)
                    list.Add(Entity(kid.Id, kid.Type, kid.Code));
            }
            return Json(list);
        }

        private static int ReadInt(JsonElement root, string camel, string pascal)
        {
            if (root.TryGetProperty(camel, out var el) || root.TryGetProperty(pascal, out el))
            {
                if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n))
                    return n;
            }

            return 0;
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

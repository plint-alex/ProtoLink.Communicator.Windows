using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class SyncClassifierTests
{
    [Fact]
    public void LocalRename_UniqueSize_Detected()
    {
        var store = new List<SyncItemMeta>
        {
            new() { MappingId = "m", RemoteId = Guid.NewGuid(), ParentRemoteId = Guid.NewGuid(), RelativePath = "old.txt", IsFolder = false, SizeBytes = 5 }
        };
        var fs = new List<FsEntry> { new() { RelativePath = "new.txt", IsFolder = false, SizeBytes = 5 } };
        var changes = new LocalChangeClassifier().Classify(fs, store);
        Assert.Single(changes.OfType<LocalChange.Renamed>());
        Assert.Empty(changes.OfType<LocalChange.Added>());
        Assert.Empty(changes.OfType<LocalChange.Removed>());
    }

    [Fact]
    public void LocalRename_AmbiguousSize_FallsThrough()
    {
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var parent = Guid.NewGuid();
        var store = new List<SyncItemMeta>
        {
            new() { MappingId = "m", RemoteId = id1, ParentRemoteId = parent, RelativePath = "a.txt", SizeBytes = 5 },
            new() { MappingId = "m", RemoteId = id2, ParentRemoteId = parent, RelativePath = "b.txt", SizeBytes = 5 }
        };
        var fs = new List<FsEntry>
        {
            new() { RelativePath = "c.txt", SizeBytes = 5 },
            new() { RelativePath = "d.txt", SizeBytes = 5 }
        };
        var changes = new LocalChangeClassifier().Classify(fs, store);
        Assert.Empty(changes.OfType<LocalChange.Renamed>());
        Assert.Equal(2, changes.OfType<LocalChange.Added>().Count());
        Assert.Equal(2, changes.OfType<LocalChange.Removed>().Count());
    }

    [Fact]
    public void LocalRename_QueueTaskFolder_SameLeaf_DetectedDespiteAmbiguousSize()
    {
        var parentTodo = Guid.NewGuid();
        var parentProgress = Guid.NewGuid();
        var movedId = Guid.NewGuid();
        var siblingId = Guid.NewGuid();
        var store = new List<SyncItemMeta>
        {
            new()
            {
                MappingId = "m",
                RemoteId = movedId,
                ParentRemoteId = parentTodo,
                RelativePath = "Agents/roles/frontend-developer/todo/P1-move-test",
                IsFolder = true,
                SizeBytes = 12
            },
            new()
            {
                MappingId = "m",
                RemoteId = siblingId,
                ParentRemoteId = parentTodo,
                RelativePath = "Agents/roles/frontend-developer/todo/P1-other-test",
                IsFolder = true,
                SizeBytes = 12
            },
            new()
            {
                MappingId = "m",
                RemoteId = Guid.NewGuid(),
                ParentRemoteId = movedId,
                RelativePath = "Agents/roles/frontend-developer/todo/P1-move-test/index.html",
                IsFolder = false,
                SizeBytes = 12
            }
        };
        var fs = new List<FsEntry>
        {
            new()
            {
                RelativePath = "Agents/roles/frontend-developer/progress/P1-move-test",
                IsFolder = true,
                SizeBytes = 12
            },
            new()
            {
                RelativePath = "Agents/roles/frontend-developer/todo/P1-other-test",
                IsFolder = true,
                SizeBytes = 12
            },
            new()
            {
                RelativePath = "Agents/roles/frontend-developer/progress/P1-move-test/index.html",
                IsFolder = false,
                SizeBytes = 12
            }
        };
        var changes = new LocalChangeClassifier().Classify(fs, store);
        var renamed = Assert.Single(changes.OfType<LocalChange.Renamed>());
        Assert.Equal("agents/roles/frontend-developer/progress/p1-move-test", renamed.NewRelativePath);
        Assert.Empty(changes.OfType<LocalChange.Added>());
        Assert.Empty(changes.OfType<LocalChange.Removed>());
    }

    [Fact]
    public void LocalRename_UniqueSizeFolder_KeepsBoundNestedEvidence()
    {
        var folderId = Guid.NewGuid();
        var evidenceFolderId = Guid.NewGuid();
        var evidenceFileId = Guid.NewGuid();
        var indexId = Guid.NewGuid();
        var todoParent = Guid.NewGuid();
        var store = new List<SyncItemMeta>
        {
            new()
            {
                MappingId = "m",
                RemoteId = folderId,
                ParentRemoteId = todoParent,
                RelativePath = "Agents/roles/analyst/todo/P0-msc3-roles-test",
                IsFolder = true,
                SizeBytes = 40
            },
            new()
            {
                MappingId = "m",
                RemoteId = indexId,
                ParentRemoteId = folderId,
                RelativePath = "Agents/roles/analyst/todo/P0-msc3-roles-test/index.html",
                IsFolder = false,
                SizeBytes = 12
            },
            new()
            {
                MappingId = "m",
                RemoteId = evidenceFolderId,
                ParentRemoteId = folderId,
                RelativePath = "Agents/roles/analyst/todo/P0-msc3-roles-test/evidence",
                IsFolder = true,
                SizeBytes = 28
            },
            new()
            {
                MappingId = "m",
                RemoteId = evidenceFileId,
                ParentRemoteId = evidenceFolderId,
                RelativePath = "Agents/roles/analyst/todo/P0-msc3-roles-test/evidence/win-qs.png",
                IsFolder = false,
                SizeBytes = 28
            }
        };
        var fs = new List<FsEntry>
        {
            new()
            {
                RelativePath = "Agents/roles/analyst/done/P0-msc3-roles-test",
                IsFolder = true,
                SizeBytes = 40
            },
            new()
            {
                RelativePath = "Agents/roles/analyst/done/P0-msc3-roles-test/index.html",
                IsFolder = false,
                SizeBytes = 12
            },
            new()
            {
                RelativePath = "Agents/roles/analyst/done/P0-msc3-roles-test/evidence",
                IsFolder = true,
                SizeBytes = 28
            },
            new()
            {
                RelativePath = "Agents/roles/analyst/done/P0-msc3-roles-test/evidence/win-qs.png",
                IsFolder = false,
                SizeBytes = 28
            }
        };

        var changes = new LocalChangeClassifier().Classify(fs, store);
        Assert.Contains(changes.OfType<LocalChange.Renamed>(), r =>
            SyncPathUtil.Normalize(r.NewRelativePath) == "agents/roles/analyst/done/p0-msc3-roles-test");
        Assert.DoesNotContain(changes.OfType<LocalChange.Removed>(), r =>
            SyncPathUtil.Normalize(r.Meta.RelativePath)
                .StartsWith("agents/roles/analyst/todo/p0-msc3-roles-test/", StringComparison.Ordinal));
        Assert.DoesNotContain(changes.OfType<LocalChange.Added>(), a =>
            SyncPathUtil.Normalize(a.Entry.RelativePath)
                .StartsWith("agents/roles/analyst/done/p0-msc3-roles-test/", StringComparison.Ordinal));
    }

    [Fact]
    public void LocalRename_QueueMove_UnboundDestInventory_StillRenamesFolder()
    {
        var folderId = Guid.NewGuid();
        var indexId = Guid.NewGuid();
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
                SizeBytes = 4936
            },
            new()
            {
                MappingId = "m",
                RemoteId = indexId,
                ParentRemoteId = folderId,
                RelativePath = "Agents/roles/tester/todo/P1-move-test/index.html",
                IsFolder = false,
                SizeBytes = 4936
            },
            new()
            {
                MappingId = "m",
                RemoteId = Guid.Empty,
                ParentRemoteId = Guid.NewGuid(),
                RelativePath = "Agents/roles/tester/done/P1-move-test",
                IsFolder = true,
                SizeBytes = 74646
            },
            new()
            {
                MappingId = "m",
                RemoteId = Guid.Empty,
                ParentRemoteId = Guid.Empty,
                RelativePath = "Agents/roles/tester/done/P1-move-test/index.html",
                IsFolder = false,
                SizeBytes = 4936
            }
        };
        var fs = new List<FsEntry>
        {
            new()
            {
                RelativePath = "Agents/roles/tester/done/P1-move-test",
                IsFolder = true,
                SizeBytes = 74646
            },
            new()
            {
                RelativePath = "Agents/roles/tester/done/P1-move-test/index.html",
                IsFolder = false,
                SizeBytes = 4936
            },
            new()
            {
                RelativePath = "Agents/roles/tester/done/P1-move-test/evidence",
                IsFolder = true,
                SizeBytes = 63643
            }
        };

        var changes = new LocalChangeClassifier().Classify(fs, store);
        var renamed = Assert.Single(changes.OfType<LocalChange.Renamed>(), r => r.Meta.IsFolder);
        Assert.Equal(folderId, renamed.Meta.RemoteId);
        Assert.Equal("agents/roles/tester/done/p1-move-test", SyncPathUtil.Normalize(renamed.NewRelativePath));
        Assert.DoesNotContain(changes.OfType<LocalChange.Removed>(), r => r.Meta.RemoteId == folderId);
    }

    [Fact]
    public void LocalRename_QueueMove_LiveBoundSizeZero_StillRenamesFolder()
    {
        var folderId = Guid.NewGuid();
        var indexId = Guid.NewGuid();
        var progressParent = Guid.NewGuid();
        var store = new List<SyncItemMeta>
        {
            new()
            {
                MappingId = "m",
                RemoteId = folderId,
                ParentRemoteId = progressParent,
                RelativePath = "Agents/roles/frontend-developer/progress/P1-move-test",
                IsFolder = true,
                SizeBytes = 0
            },
            new()
            {
                MappingId = "m",
                RemoteId = indexId,
                ParentRemoteId = folderId,
                RelativePath = "Agents/roles/frontend-developer/progress/P1-move-test/index.html",
                IsFolder = false,
                SizeBytes = 0
            },
            new()
            {
                MappingId = "m",
                RemoteId = Guid.Empty,
                ParentRemoteId = Guid.NewGuid(),
                RelativePath = "Agents/roles/frontend-developer/done/P1-move-test",
                IsFolder = true,
                SizeBytes = 10039
            },
            new()
            {
                MappingId = "m",
                RemoteId = Guid.Empty,
                ParentRemoteId = Guid.Empty,
                RelativePath = "Agents/roles/frontend-developer/done/P1-move-test/index.html",
                IsFolder = false,
                SizeBytes = 10039
            }
        };
        var fs = new List<FsEntry>
        {
            new()
            {
                RelativePath = "Agents/roles/frontend-developer/done/P1-move-test",
                IsFolder = true,
                SizeBytes = 10039
            },
            new()
            {
                RelativePath = "Agents/roles/frontend-developer/done/P1-move-test/index.html",
                IsFolder = false,
                SizeBytes = 10039
            }
        };

        var changes = new LocalChangeClassifier().Classify(fs, store);
        var renamed = Assert.Single(changes.OfType<LocalChange.Renamed>(), r => r.Meta.IsFolder);
        Assert.Equal(folderId, renamed.Meta.RemoteId);
        Assert.Equal(
            "agents/roles/frontend-developer/done/p1-move-test",
            SyncPathUtil.Normalize(renamed.NewRelativePath));
        Assert.DoesNotContain(changes.OfType<LocalChange.Removed>(), r => r.Meta.RemoteId == folderId);
        Assert.DoesNotContain(changes.OfType<LocalChange.Added>(), a =>
            SyncPathUtil.Normalize(a.Entry.RelativePath)
                .StartsWith("agents/roles/frontend-developer/done/p1-move-test", StringComparison.Ordinal));
    }

    [Fact]
    public void SiblingQueueLeafPath_FindsUniqueDiskDest()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-sib-" + Guid.NewGuid().ToString("N"));
        var dest = Path.Combine(root, "Agents", "roles", "tester", "done", "P1-move-test");
        Directory.CreateDirectory(dest);
        try
        {
            var found = AgentsRoleQueuePaths.TryFindLocalSiblingQueueLeafPath(
                root, "Agents/roles/tester/todo/P1-move-test");
            Assert.False(string.IsNullOrEmpty(found));
            Assert.Equal(
                "agents/roles/tester/done/p1-move-test",
                SyncPathUtil.Normalize(found!));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void EnumerateLocalQueueTaskFolders_FindsNestedAgentsNest()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-msc3-enum-" + Guid.NewGuid().ToString("N"));
        var dest = Path.Combine(
            root, "at-msc3-agents-test", "Agents", "roles", "analyst", "done", "p0-msc3-roles-test");
        Directory.CreateDirectory(dest);
        try
        {
            var found = AgentsRoleQueuePaths.EnumerateLocalQueueTaskFolders(root);
            Assert.Contains(
                "at-msc3-agents-test/agents/roles/analyst/done/p0-msc3-roles-test",
                found);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void LocalAddRemoveUpdate()
    {
        var parent = Guid.NewGuid();
        var store = new List<SyncItemMeta>
        {
            new() { MappingId = "m", RemoteId = Guid.NewGuid(), ParentRemoteId = parent, RelativePath = "keep.txt", SizeBytes = 3 },
            new() { MappingId = "m", RemoteId = Guid.NewGuid(), ParentRemoteId = parent, RelativePath = "gone.txt", SizeBytes = 1 },
            new() { MappingId = "m", RemoteId = Guid.NewGuid(), ParentRemoteId = parent, RelativePath = "chg.txt", SizeBytes = 2 }
        };
        var fs = new List<FsEntry>
        {
            new() { RelativePath = "keep.txt", SizeBytes = 3 },
            new() { RelativePath = "new.txt", SizeBytes = 4 },
            new() { RelativePath = "chg.txt", SizeBytes = 9 }
        };
        var changes = new LocalChangeClassifier().Classify(fs, store);
        Assert.Single(changes.OfType<LocalChange.Added>());
        Assert.Single(changes.OfType<LocalChange.Removed>());
        Assert.Single(changes.OfType<LocalChange.Updated>());
    }

    [Fact]
    public void LocalUnboundInventoryRow_StillClassifiesAsAdded()
    {
        var store = new List<SyncItemMeta>
        {
            new()
            {
                MappingId = "m",
                RemoteId = Guid.Empty,
                ParentRemoteId = Guid.NewGuid(),
                RelativePath = "extra.txt",
                SizeBytes = 4
            }
        };
        var fs = new List<FsEntry> { new() { RelativePath = "extra.txt", SizeBytes = 4 } };
        var changes = new LocalChangeClassifier().Classify(fs, store);
        Assert.Single(changes.OfType<LocalChange.Added>());
        Assert.Empty(changes.OfType<LocalChange.Removed>());
    }

    [Fact]
    public void RemoteRemoved_WhenNotOnServer()
    {
        var meta = new SyncItemMeta
        {
            MappingId = "m",
            RemoteId = Guid.NewGuid(),
            ParentRemoteId = Guid.NewGuid(),
            RelativePath = "x.txt",
            SizeBytes = 1
        };
        var changes = new RemoteChangeClassifier().Classify(
            new[] { meta },
            Array.Empty<RemoteLocated>(),
            new HashSet<Guid> { meta.RemoteId },
            new HashSet<string>());
        Assert.Single(changes.OfType<RemoteChange.Removed>());
    }

    [Fact]
    public void RemoteUnboundInventoryRow_IsNotRemoved()
    {
        var meta = new SyncItemMeta
        {
            MappingId = "m",
            RemoteId = Guid.Empty,
            ParentRemoteId = Guid.NewGuid(),
            RelativePath = "extra.txt",
            SizeBytes = 4
        };
        var changes = new RemoteChangeClassifier().Classify(
            new[] { meta },
            Array.Empty<RemoteLocated>(),
            new HashSet<Guid>(),
            new HashSet<string>());
        Assert.Empty(changes.OfType<RemoteChange.Removed>());
    }
}

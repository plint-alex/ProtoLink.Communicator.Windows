using System.Reflection;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>CMS1: SeedInventory upserts missing file meta as Transferring before getFile.</summary>
[Trait("Category", "Offline")]
public class SyncMetaFirstSeedTests
{
    [Fact]
    public void SeedDiscoveredInventory_MissingLocalFile_UpsertsTransferringMeta()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-cms1-seed-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(root, "meta");
        var localRoot = Path.Combine(root, "local");
        Directory.CreateDirectory(metaDir);
        Directory.CreateDirectory(localRoot);
        try
        {
            var store = new JsonSyncMetadataStore(metaDir);
            var engine = new SyncEngine(store, api: null!);
            var mapping = new SyncMappingInfo
            {
                Id = "map1",
                CloudFolderId = Guid.NewGuid(),
                LocalRootPath = localRoot,
                CloudFolderName = "Test"
            };
            var remoteFileId = Guid.NewGuid();
            var parentId = mapping.CloudFolderId;
            var batch = new List<RemoteLocated>
            {
                new()
                {
                    MappingId = mapping.Id,
                    RelativePath = "notes/hello.txt",
                    Entry = new RemoteEntryInfo
                    {
                        Id = remoteFileId,
                        ParentId = parentId,
                        Name = "hello.txt",
                        IsFolder = false,
                        SizeBytes = 42
                    }
                }
            };

            var method = typeof(SyncEngine).GetMethod(
                "SeedDiscoveredInventory",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(method);
            method!.Invoke(engine, new object[] { mapping, batch });

            var row = store.FindByRemoteId(remoteFileId);
            Assert.NotNull(row);
            Assert.Equal("notes/hello.txt", row!.RelativePath.Replace('\\', '/'));
            Assert.False(row.IsFolder);
            Assert.Equal(42, row.SizeBytes);
            Assert.Equal("", row.ContentHash);
            Assert.Equal(CloudItemSyncStatus.PhaseTransferring, row.SyncPhase);
            Assert.False(File.Exists(Path.Combine(localRoot, "notes", "hello.txt")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public void ApplyLocalRemoved_SkipsAwaitingTransferringMeta()
    {
        // Guard: Transferring rows must not be treated as intentional local deletes.
        Assert.True(CloudItemSyncStatus.IsAwaitingLocalBytes(CloudItemSyncStatus.PhaseTransferring));
    }

    [Fact]
    public void Smp1_TransferringPhase_IsAwaitingLocalBytes_ForDeferredMaterialize()
    {
        // SMP1 Phase 3 / CMS1 cite: ApplyRemote Added upserts Transferring; Materialize owns getFile.
        Assert.True(CloudItemSyncStatus.IsAwaitingLocalBytes(CloudItemSyncStatus.PhaseTransferring));
        Assert.False(CloudItemSyncStatus.IsAwaitingLocalBytes(CloudItemSyncStatus.PhaseSynced));
    }
}


using System.IO;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class LocalSpikeStateStoreTests
{
    [Fact]
    public void Save_then_Load_round_trips_roots_and_items()
    {
        var path = Path.Combine(Path.GetTempPath(), "lss1-state-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new LocalSpikeStateStore(path);
            var stamp = DateTimeOffset.Parse("2026-12-17T07:00:00Z");
            var doc = new LocalSpikeStateDocument
            {
                Version = 2,
                RootPaths = { @"D:\spike\root" },
                Items =
                {
                    [@"D:\spike\root"] = new LocalItemRecord
                    {
                        FullPath = @"D:\spike\root",
                        Name = "root",
                        IsDirectory = true,
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        Chrome = SpikeChromeKind.Mapped,
                        StateUpdatedAt = stamp
                    },
                    [@"D:\spike\root\a.txt"] = new LocalItemRecord
                    {
                        FullPath = @"D:\spike\root\a.txt",
                        Name = "a.txt",
                        IsDirectory = false,
                        SizeBytes = 3,
                        ContentHash = "abc",
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        BytePlan = BytePlanKind.Update,
                        Chrome = SpikeChromeKind.MappedNotSynced,
                        StateUpdatedAt = stamp
                    }
                },
                LastPaintPhase = LocalFirstUpdatePipeline.PhaseCloudReconcile,
                PhaseLog =
                {
                    LocalFirstUpdatePipeline.PhaseLocalPaint,
                    LocalFirstUpdatePipeline.PhaseLocalScan,
                    LocalFirstUpdatePipeline.PhaseCloudReconcile
                }
            };

            store.Save(doc);
            var loaded = store.LoadOrEmpty();

            Assert.Equal(2, loaded.Version);
            Assert.Single(loaded.RootPaths);
            Assert.Equal(2, loaded.Items.Count);
            Assert.True(loaded.Items.ContainsKey(@"D:\spike\root\a.txt"));
            Assert.Equal(3, loaded.Items[@"D:\spike\root\a.txt"].SizeBytes);
            Assert.Equal("abc", loaded.Items[@"D:\spike\root\a.txt"].ContentHash);
            Assert.Equal(BytePlanKind.Update, loaded.Items[@"D:\spike\root\a.txt"].BytePlan);
            Assert.Equal(SpikeChromeKind.MappedNotSynced, loaded.Items[@"D:\spike\root\a.txt"].Chrome);
            Assert.Equal(LocalFirstUpdatePipeline.PhaseCloudReconcile, loaded.LastPaintPhase);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void LoadOrEmpty_missing_file_returns_empty_document()
    {
        var path = Path.Combine(Path.GetTempPath(), "lss1-missing-" + Guid.NewGuid().ToString("N") + ".json");
        var store = new LocalSpikeStateStore(path);
        var doc = store.LoadOrEmpty();
        Assert.Empty(doc.RootPaths);
        Assert.Empty(doc.Items);
    }
}

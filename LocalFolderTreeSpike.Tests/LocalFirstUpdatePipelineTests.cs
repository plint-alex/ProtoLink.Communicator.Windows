using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class LocalFirstUpdatePipelineTests
{
    [Fact]
    public void Pipeline_phase_order_is_local_paint_then_scan_then_cloud()
    {
        var root = Path.Combine(Path.GetTempPath(), "lfs1-pipe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "a.txt"), Encoding.UTF8.GetBytes("a"));

        try
        {
            var pipeline = new LocalFirstUpdatePipeline();
            var empty = new LocalSpikeStateDocument { RootPaths = { root } };
            var painted = pipeline.PaintLocalFirst(empty);
            Assert.Equal(LocalFirstUpdatePipeline.PhaseLocalPaint, painted.LastPaintPhase);

            var scanned = pipeline.RunLocalScan(new[] { root }, painted);
            Assert.Equal(LocalFirstUpdatePipeline.PhaseLocalScan, scanned.LastPaintPhase);
            Assert.All(
                scanned.Items.Values,
                i => Assert.Equal(SpikeChromeKind.Incomplete, i.Chrome));

            var fixture = CloudBytePlanReconciler.BuildMatchingFixture(scanned, root);
            var clouded = pipeline.RunCloudReconcile(scanned, root, fixture);
            var applied = pipeline.RunBytePlanApply(clouded, root, fixture);

            Assert.Equal(
                new[]
                {
                    LocalFirstUpdatePipeline.PhaseLocalPaint,
                    LocalFirstUpdatePipeline.PhaseLocalScan,
                    LocalFirstUpdatePipeline.PhaseCloudReconcile,
                    LocalFirstUpdatePipeline.PhaseByteApply
                },
                pipeline.PhaseLog.ToArray());
            Assert.Equal(LocalFirstUpdatePipeline.PhaseByteApply, applied.LastPaintPhase);
            Assert.Contains(
                applied.Items.Values,
                i => i.Chrome == SpikeChromeKind.Mapped && !i.IsDirectory);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Cold_start_PaintLocalFirst_uses_saved_chrome_before_cloud()
    {
        var path = Path.Combine(Path.GetTempPath(), "lfs1-cold-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var store = new LocalSpikeStateStore(path);
            var stamp = DateTimeOffset.Parse("2026-12-17T09:00:00Z");
            var saved = new LocalSpikeStateDocument
            {
                Version = 2,
                RootPaths = { @"D:\lfs1\saved" },
                Items =
                {
                    [@"D:\lfs1\saved"] = new LocalItemRecord
                    {
                        FullPath = @"D:\lfs1\saved",
                        Name = "saved",
                        IsDirectory = true,
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        BytePlan = BytePlanKind.None,
                        Chrome = SpikeChromeKind.Mapped,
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
            store.Save(saved);

            var pipeline = new LocalFirstUpdatePipeline();
            var loaded = store.LoadOrEmpty();
            var painted = pipeline.PaintLocalFirst(loaded);

            Assert.Equal(SpikeChromeKind.Mapped, painted.Items[@"D:\lfs1\saved"].Chrome);
            Assert.Equal(LocalFirstUpdatePipeline.PhaseLocalPaint, painted.LastPaintPhase);
            Assert.Equal(LocalFirstUpdatePipeline.PhaseLocalPaint, pipeline.PhaseLog[^1]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var candidate in new[] { path, path + "-wal", path + "-shm" })
            {
                try
                {
                    if (File.Exists(candidate))
                    {
                        File.Delete(candidate);
                    }
                }
                catch (IOException)
                {
                }
            }
        }
    }
}

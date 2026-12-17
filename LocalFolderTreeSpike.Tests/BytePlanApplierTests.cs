using System.IO;
using System.Text;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class BytePlanApplierTests
{
    [Fact]
    public void Apply_Add_Update_Remove_clears_plans_and_writes_disk()
    {
        var root = Path.Combine(Path.GetTempPath(), "lbs1-apply-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var keep = Path.Combine(root, "keep.txt");
        var update = Path.Combine(root, "update.txt");
        var remove = Path.Combine(root, "remove.txt");
        File.WriteAllBytes(keep, Encoding.UTF8.GetBytes("keep"));
        File.WriteAllBytes(update, Encoding.UTF8.GetBytes("old"));
        File.WriteAllBytes(remove, Encoding.UTF8.GetBytes("gone"));

        try
        {
            var scanned = LocalSpikeScanner.Scan(new[] { root });
            var updatePayload = SoftReadyPayload.IntentionalUpdate;
            var addPayload = SoftReadyPayload.CloudOnly;
            var fixture = CloudBytePlanReconciler.BuildMatchingFixture(
                scanned,
                root,
                extraCloudOnly: new[]
                {
                    SoftReadyPayload.File("nested/cloud-only.txt", addPayload)
                },
                omitLocalRelativePaths: new[] { "remove.txt" },
                overrideFiles: new (string, long, string, byte[]?)[]
                {
                    ("update.txt", updatePayload.LongLength, SoftReadyPayload.Hash(updatePayload), updatePayload)
                });

            var marked = CloudBytePlanReconciler.Reconcile(scanned, fixture, root);
            Assert.Equal(BytePlanKind.Update, marked.Items[update].BytePlan);
            Assert.Equal(BytePlanKind.Remove, marked.Items[remove].BytePlan);
            var addPath = Path.Combine(root, "nested", "cloud-only.txt");
            Assert.Equal(BytePlanKind.Add, marked.Items[addPath].BytePlan);

            var softFails = new List<string>();
            var applied = BytePlanApplier.Apply(marked, fixture, root, softFailures: softFails);

            Assert.Empty(softFails);
            Assert.True(File.Exists(addPath));
            Assert.Equal(addPayload, File.ReadAllBytes(addPath));
            Assert.Equal(BytePlanKind.None, applied.Items[addPath].BytePlan);
            Assert.Equal(addPayload.LongLength, applied.Items[addPath].SizeBytes);
            Assert.Equal(SoftReadyPayload.Hash(addPayload), applied.Items[addPath].ContentHash);

            Assert.Equal(updatePayload, File.ReadAllBytes(update));
            Assert.Equal(BytePlanKind.None, applied.Items[update].BytePlan);
            Assert.Equal(SoftReadyPayload.Hash(updatePayload), applied.Items[update].ContentHash);

            Assert.False(File.Exists(remove));
            Assert.False(applied.Items.ContainsKey(remove));

            Assert.Equal(BytePlanKind.None, applied.Items[keep].BytePlan);
            Assert.Equal(SpikeChromeKind.Mapped, applied.Items[addPath].Chrome);
            Assert.Equal(SpikeChromeKind.Mapped, applied.Items[update].Chrome);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Apply_soft_fails_missing_payload_and_continues_other_plans()
    {
        var root = Path.Combine(Path.GetTempPath(), "lbs1-soft-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var update = Path.Combine(root, "update.txt");
        var remove = Path.Combine(root, "remove.txt");
        File.WriteAllBytes(update, Encoding.UTF8.GetBytes("old"));
        File.WriteAllBytes(remove, Encoding.UTF8.GetBytes("gone"));

        try
        {
            var scanned = LocalSpikeScanner.Scan(new[] { root });
            var updatePayload = SoftReadyPayload.IntentionalUpdate;
            // Add row without payload → soft-fail; Update + Remove still apply.
            var fixture = CloudBytePlanReconciler.BuildMatchingFixture(
                scanned,
                root,
                extraCloudOnly: new[]
                {
                    new CloudFileSnapshot
                    {
                        RelativePath = "no-payload.txt",
                        SizeBytes = 1,
                        ContentHash = "x",
                        Payload = null
                    }
                },
                omitLocalRelativePaths: new[] { "remove.txt" },
                overrideFiles: new (string, long, string, byte[]?)[]
                {
                    ("update.txt", updatePayload.LongLength, SoftReadyPayload.Hash(updatePayload), updatePayload)
                });

            var marked = CloudBytePlanReconciler.Reconcile(scanned, fixture, root);
            var softFails = new List<string>();
            var applied = BytePlanApplier.Apply(marked, fixture, root, softFailures: softFails);

            var addPath = Path.Combine(root, "no-payload.txt");
            Assert.Contains(softFails, s => s.Contains("Add", StringComparison.Ordinal) && s.Contains("payload", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(BytePlanKind.Add, applied.Items[addPath].BytePlan);
            Assert.False(File.Exists(addPath));

            Assert.Equal(BytePlanKind.None, applied.Items[update].BytePlan);
            Assert.True(File.Exists(update));
            Assert.False(File.Exists(remove));
            Assert.False(applied.Items.ContainsKey(remove));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Apply_Remove_missing_file_soft_fails_and_drops_row()
    {
        var root = Path.Combine(Path.GetTempPath(), "lbs1-rm-miss-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var ghost = Path.Combine(root, "already-gone.txt");
            var doc = new LocalSpikeStateDocument
            {
                RootPaths = { root },
                Items =
                {
                    [root] = new LocalItemRecord
                    {
                        FullPath = root,
                        Name = Path.GetFileName(root),
                        IsDirectory = true,
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        BytePlan = BytePlanKind.None,
                        StateUpdatedAt = DateTimeOffset.UtcNow
                    },
                    [ghost] = new LocalItemRecord
                    {
                        FullPath = ghost,
                        Name = "already-gone.txt",
                        IsDirectory = false,
                        SizeBytes = 1,
                        ContentHash = "h",
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        BytePlan = BytePlanKind.Remove,
                        StateUpdatedAt = DateTimeOffset.UtcNow
                    }
                }
            };

            var softFails = new List<string>();
            var applied = BytePlanApplier.Apply(doc, Array.Empty<CloudFileSnapshot>(), root, softFailures: softFails);

            Assert.Contains(softFails, s => s.Contains("FileNotFound", StringComparison.Ordinal));
            Assert.False(applied.Items.ContainsKey(ghost));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

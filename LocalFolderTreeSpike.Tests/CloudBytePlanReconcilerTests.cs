using System.IO;
using System.Text;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class CloudBytePlanReconcilerTests
{
    [Fact]
    public void Reconcile_marks_Add_Update_Remove()
    {
        var root = Path.Combine(Path.GetTempPath(), "lfs1-bytes-" + Guid.NewGuid().ToString("N"));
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
            var fixture = CloudBytePlanReconciler.BuildMatchingFixture(
                scanned,
                root,
                extraCloudOnly: new[]
                {
                    SoftReadyPayload.File("cloud-only.txt", SoftReadyPayload.CloudOnly)
                },
                omitLocalRelativePaths: new[] { "remove.txt" },
                overrideFiles: new (string, long, string, byte[]?)[]
                {
                    ("update.txt", updatePayload.LongLength, SoftReadyPayload.Hash(updatePayload), updatePayload)
                });

            var next = CloudBytePlanReconciler.Reconcile(scanned, fixture, root);

            Assert.Equal(BytePlanKind.None, next.Items[keep].BytePlan);
            Assert.Equal(BytePlanKind.Update, next.Items[update].BytePlan);
            Assert.Equal(BytePlanKind.Remove, next.Items[remove].BytePlan);

            var addPath = Path.Combine(root, "cloud-only.txt");
            Assert.True(next.Items.ContainsKey(addPath));
            Assert.Equal(BytePlanKind.Add, next.Items[addPath].BytePlan);
            Assert.Equal(SpikeChromeKind.Cloud, next.Items[addPath].Chrome);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

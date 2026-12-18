using System.IO;
using System.Text;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class CloudInventorySelectorTests
{
    [Fact]
    public void Choose_live_when_login_and_mapping_exist()
    {
        Assert.Equal(CloudInventoryKind.Live, CloudInventorySelector.Choose(loginAvailable: true, mappingFound: true));
        Assert.False(CloudInventorySelector.ShouldApplyBytePlans(CloudInventoryKind.Live));
    }

    [Fact]
    public void Choose_fixture_when_login_or_mapping_missing()
    {
        Assert.Equal(CloudInventoryKind.Fixture, CloudInventorySelector.Choose(loginAvailable: false, mappingFound: true));
        Assert.Equal(CloudInventoryKind.Fixture, CloudInventorySelector.Choose(loginAvailable: true, mappingFound: false));
        Assert.True(CloudInventorySelector.ShouldApplyBytePlans(CloudInventoryKind.Fixture));
    }

    [Fact]
    public void MappingResolver_covers_exact_and_nested_subtree()
    {
        var maps = new[]
        {
            new CloudSyncMapping
            {
                CloudFolderId = Guid.Parse("ae7c01a2-f94d-4c49-a146-5ae355534c08"),
                LocalPath = @"D:\- Projects\Protolink.ru",
                CloudFolderName = "Protolink.ru"
            }
        };

        Assert.True(CloudMappingResolver.TryResolve(maps, @"D:\- Projects\Protolink.ru", out var exact, out var exactPrefix));
        Assert.Equal("", exactPrefix);
        Assert.NotNull(exact);
        Assert.Equal("Protolink.ru", exact.CloudFolderName);

        Assert.True(CloudMappingResolver.TryResolve(maps, @"D:\- Projects\Protolink.ru\Deploy", out _, out var nested));
        Assert.Equal("Deploy", nested);

        Assert.False(CloudMappingResolver.TryResolve(maps, @"D:\Cloud\User_Test_1", out _, out _));
    }

    [Fact]
    public void Scan_missing_root_soft_fails_and_keeps_root()
    {
        var missing = Path.Combine(Path.GetTempPath(), "tha1-missing-" + Guid.NewGuid().ToString("N"));
        var fails = new List<string>();
        var scanned = LocalSpikeScanner.Scan(new[] { missing }, softFailures: fails);

        Assert.Contains(missing, scanned.RootPaths, StringComparer.OrdinalIgnoreCase);
        Assert.True(scanned.Items.ContainsKey(Path.GetFullPath(missing)));
        Assert.Contains(fails, f => f.Contains("Missing local root", StringComparison.OrdinalIgnoreCase));
        Assert.False(scanned.Items[Path.GetFullPath(missing)].ChildrenMetaKnown);
    }

    [Fact]
    public void Compare_detects_local_only_and_match()
    {
        var root = Path.Combine(Path.GetTempPath(), "tha1-cmp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var payload = Encoding.UTF8.GetBytes("hello");
        File.WriteAllBytes(Path.Combine(root, "a.txt"), payload);
        File.WriteAllBytes(Path.Combine(root, "local-only.txt"), payload);
        try
        {
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
            var report = SpikeInventoryCompare.Compare(
                root,
                new[]
                {
                    new CloudFileSnapshot { RelativePath = "a.txt", SizeBytes = payload.LongLength, ContentHash = hash }
                });

            Assert.Equal(1, report.MatchCount);
            Assert.Contains("local-only.txt", report.LocalOnly);
            Assert.False(report.InventoriesMatch);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Cloud_look_projects_live_cloud_size_and_hash()
    {
        var stamp = DateTimeOffset.Parse("2026-12-18T13:00:00Z");
        var file = Path.Combine(Path.GetTempPath(), "tha1-cloud-look.txt");
        var rows = ChildrenProjector.ProjectRecords(
            new[]
            {
                new LocalItemRecord
                {
                    FullPath = file,
                    Name = "tha1-cloud-look.txt",
                    IsDirectory = false,
                    SizeBytes = 3,
                    ContentHash = "localhash",
                    CloudMetaKnown = true,
                    CloudSizeBytes = 9,
                    CloudContentHash = "cloudhash",
                    BytePlan = BytePlanKind.Update,
                    StateUpdatedAt = stamp
                }
            },
            LookMode.Cloud);

        Assert.Single(rows);
        Assert.Equal("9", rows[0].SizeDisplay);
        Assert.Equal("cloudhash", rows[0].HashDisplay);
    }
}

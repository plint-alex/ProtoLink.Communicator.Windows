using System.IO;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class LocalSpikeScannerTests
{
    [Fact]
    public void Scan_builds_file_hash_and_preserves_stateUpdatedAt_when_unchanged()
    {
        var root = Path.Combine(Path.GetTempPath(), "lss1-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "child"));
        var filePath = Path.Combine(root, "hello.txt");
        var payload = Encoding.UTF8.GetBytes("hello");
        File.WriteAllBytes(filePath, payload);

        try
        {
            var firstStamp = DateTimeOffset.Parse("2026-12-17T09:00:00Z");
            var first = LocalSpikeScanner.Scan(new[] { root }, previous: null, now: firstStamp);
            Assert.True(first.Items.ContainsKey(filePath));
            Assert.Equal(firstStamp, first.Items[filePath].StateUpdatedAt);

            var expectedHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            Assert.Equal(expectedHash, first.Items[filePath].ContentHash);

            var secondStamp = DateTimeOffset.Parse("2026-12-17T10:00:00Z");
            var second = LocalSpikeScanner.Scan(new[] { root }, previous: first, now: secondStamp);
            Assert.Equal(firstStamp, second.Items[filePath].StateUpdatedAt);

            File.WriteAllBytes(filePath, Encoding.UTF8.GetBytes("hello!"));
            var thirdStamp = DateTimeOffset.Parse("2026-12-17T11:00:00Z");
            var third = LocalSpikeScanner.Scan(new[] { root }, previous: second, now: thirdStamp);
            Assert.Equal(thirdStamp, third.Items[filePath].StateUpdatedAt);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

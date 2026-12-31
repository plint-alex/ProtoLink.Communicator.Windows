using System.Diagnostics;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>SLK1: mapped byte IO sleeps 250/500/1000 ms and retries a locked file (4 I/O attempts).</summary>
[Trait("Category", "Offline")]
public class MappedFolderIoGateLockRetryTests
{
    [Fact]
    public void SharingViolation_IsNotMissingPath()
    {
        Assert.False(SyncMissingLocalPath.IsMissing(new IOException("sharing violation")));
        Assert.False(SyncMissingLocalPath.IsMissing(new UnauthorizedAccessException()));
    }

    [Fact]
    public async Task OpenUploadStreamAsync_MissingPath_ThrowsWithoutLockSleep()
    {
        var missing = Path.Combine(
            Path.GetTempPath(),
            "pl-slk1-miss-" + Guid.NewGuid().ToString("N"),
            "gone.bin");
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<Exception>(
            () => MappedFolderIoGate.OpenUploadStreamAsync(missing));
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 200, "missing path must not sleep-retry as a lock");
    }

    [Fact]
    public async Task WriteAllBytesAsync_LockedThenReleased_RetriesAndWrites()
    {
        var root = NewRoot("write-release");
        var path = Path.Combine(root, "locked.bin");
        File.WriteAllBytes(path, new byte[] { 0 });
        try
        {
            var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var release = Task.Run(async () =>
            {
                await Task.Delay(320);
                hold.Dispose();
            });

            var sw = Stopwatch.StartNew();
            await MappedFolderIoGate.WriteAllBytesAsync(path, new byte[] { 9, 8, 7 });
            sw.Stop();
            await release;
            Assert.True(sw.ElapsedMilliseconds >= 200, "locked write must sleep before retry");
            Assert.Equal(new byte[] { 9, 8, 7 }, File.ReadAllBytes(path));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task OpenUploadStreamAsync_LockedThenReleased_RetriesAndReads()
    {
        var root = NewRoot("read-release");
        var path = Path.Combine(root, "locked.bin");
        File.WriteAllBytes(path, new byte[] { 4, 5, 6 });
        try
        {
            var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var release = Task.Run(async () =>
            {
                await Task.Delay(320);
                hold.Dispose();
            });

            var sw = Stopwatch.StartNew();
            await using var stream = await MappedFolderIoGate.OpenUploadStreamAsync(path);
            sw.Stop();
            await release;
            Assert.True(sw.ElapsedMilliseconds >= 200, "locked upload must sleep before retry");
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            Assert.Equal(new byte[] { 4, 5, 6 }, copy.ToArray());
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task WriteAllBytesAsync_StillLockedAfterBound_ThrowsAfterFourAttempts()
    {
        var root = NewRoot("write-bound");
        var path = Path.Combine(root, "locked.bin");
        File.WriteAllBytes(path, new byte[] { 1 });
        try
        {
            using var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var sw = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<Exception>(
                () => MappedFolderIoGate.WriteAllBytesAsync(path, new byte[] { 2, 2 }));
            sw.Stop();
            Assert.True(
                sw.ElapsedMilliseconds >= 1600,
                "still-locked write must use sleeps 250+500+1000 ms (4 I/O attempts), not skip immediately");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TrySha256HexFile_ExclusiveLock_StillLocked_SleepsFourAttempts()
    {
        var root = NewRoot("hash-bound");
        var path = Path.Combine(root, "locked.bin");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        try
        {
            using var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var sw = Stopwatch.StartNew();
            Assert.ThrowsAny<Exception>(() => ContentHashUtil.TrySha256HexFile(path));
            sw.Stop();
            Assert.True(
                sw.ElapsedMilliseconds >= 1600,
                "exclusive upload hash must use sleeps 250+500+1000 ms (4 I/O attempts), not throw on the first lock");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task TrySha256HexFile_ExclusiveLock_ReleasedWithinBound_Hashes()
    {
        var root = NewRoot("hash-release");
        var path = Path.Combine(root, "locked.bin");
        var bytes = new byte[] { 4, 5, 6 };
        File.WriteAllBytes(path, bytes);
        try
        {
            var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var release = Task.Run(async () =>
            {
                await Task.Delay(320);
                hold.Dispose();
            });

            var sw = Stopwatch.StartNew();
            var hash = ContentHashUtil.TrySha256HexFile(path);
            sw.Stop();
            await release;
            Assert.True(sw.ElapsedMilliseconds >= 200, "locked hash must sleep before retry");
            Assert.Equal(ContentHashUtil.Sha256Hex(bytes), hash);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TrySha256HexFile_MissingPath_DoesNotSleepAsLock()
    {
        var missing = Path.Combine(
            Path.GetTempPath(),
            "pl-slk1-hash-miss-" + Guid.NewGuid().ToString("N"),
            "gone.bin");
        var sw = Stopwatch.StartNew();
        Assert.Null(ContentHashUtil.TrySha256HexFile(missing));
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 200, "missing path hash must not sleep-retry as a lock");
    }

    [Fact]
    public void FormatStatus_LockedWait_KeepsSps1LineAndNamesFile()
    {
        var live = new MappedSyncLiveStatus(
            "User_Test_1",
            MappedSyncPipelineStep.FileBytes,
            "index.html",
            MappedSyncByteDirection.Download,
            "films",
            "index.html");
        Assert.Equal(
            "Syncing User_Test_1 · films · file bytes · download · index.html · locked · index.html",
            MappedSyncStatusFormat.FormatStatus(live));
        Assert.StartsWith("Syncing", MappedSyncStatusFormat.FormatStatus(live));
    }

    private static string NewRoot(string tag)
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-slk1-" + tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDelete(string root)
    {
        try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
    }
}

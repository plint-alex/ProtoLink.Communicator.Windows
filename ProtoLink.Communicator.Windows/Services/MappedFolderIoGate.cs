using System.IO;
using ProtoLink.Communicator.Windows.Services.Sync;

namespace ProtoLink.Communicator.Windows.Services;

/// <summary>
/// Serializes writes to files under mapped Notes/Cloud folders so note save and sync
/// never write the same file concurrently (Windows exclusive locks).
/// Only disk operations run under the gate — never network calls — so opening a note
/// never waits for a cloud sync to finish.
/// SLK1: mapped byte read/write retries a sharing lock with sleeps 250/500/1000 ms.
/// </summary>
public static class MappedFolderIoGate
{
    /// <summary>Upload sources up to this size are snapshotted to memory so no disk handle stays open during the POST.</summary>
    private const long UploadSnapshotLimitBytes = 8L * 1024 * 1024;

    /// <summary>SLK1: sleeps between the 4 I/O attempts (max wait 1750 ms per locked file per pass).</summary>
    internal static readonly int[] LockSleepsMs = { 250, 500, 1000 };

    private static readonly SemaphoreSlim Mutex = new(1, 1);
    private static readonly AsyncLocal<Action<string, int>?> LockedWaitHookLocal = new();

    /// <summary>SLK1: SyncEngine sets this for the current pass so status/log name the locked file.</summary>
    internal static Action<string, int>? LockedWaitHook
    {
        get => LockedWaitHookLocal.Value;
        set => LockedWaitHookLocal.Value = value;
    }

    public static async Task RunAsync(Func<Task> work)
    {
        await Mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            await work().ConfigureAwait(false);
        }
        finally
        {
            Mutex.Release();
        }
    }

    public static async Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        await Mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            Mutex.Release();
        }
    }

    public static async Task RunSyncAsync(Action work)
    {
        await Mutex.WaitAsync().ConfigureAwait(false);
        try
        {
            work();
        }
        finally
        {
            Mutex.Release();
        }
    }

    public static Task WriteAllBytesAsync(string fullPath, byte[] bytes, CancellationToken ct = default) =>
        RetryLockedAsync(fullPath, ct, () =>
            RunAsync(async () =>
            {
                EnsureParentDirectory(fullPath);
                await File.WriteAllBytesAsync(fullPath, bytes, ct).ConfigureAwait(false);
            }));

    /// <summary>Copy a remote stream onto disk; the gate covers the write only for as long as the copy runs.</summary>
    public static async Task WriteStreamAsync(string fullPath, Stream content, CancellationToken ct = default)
    {
        if (!content.CanSeek)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, ct).ConfigureAwait(false);
            await WriteAllBytesAsync(fullPath, buffer.ToArray(), ct).ConfigureAwait(false);
            return;
        }

        await RetryLockedAsync(fullPath, ct, () =>
            RunAsync(async () =>
            {
                content.Position = 0;
                EnsureParentDirectory(fullPath);
                await using var fs = File.Create(fullPath);
                await content.CopyToAsync(fs, ct).ConfigureAwait(false);
            })).ConfigureAwait(false);
    }

    public static Task MoveFileAsync(string fromPath, string toPath) =>
        RunSyncAsync(() =>
        {
            EnsureParentDirectory(toPath);
            if (File.Exists(toPath)) File.Delete(toPath);
            File.Move(fromPath, toPath);
        });

    public static Task MoveDirectoryAsync(string fromPath, string toPath) =>
        RunSyncAsync(() =>
        {
            EnsureParentDirectory(toPath);
            if (Directory.Exists(toPath)) Directory.Delete(toPath, recursive: true);
            Directory.Move(fromPath, toPath);
        });

    public static Task DeleteFileAsync(string fullPath) =>
        RunSyncAsync(() => { if (File.Exists(fullPath)) File.Delete(fullPath); });

    public static Task DeleteDirectoryAsync(string fullPath) =>
        RunSyncAsync(() => { if (Directory.Exists(fullPath)) Directory.Delete(fullPath, recursive: true); });

    /// <summary>
    /// Content stream for an upload. Small files are copied to memory under the gate so the
    /// network POST holds no file handle; large files stream from disk with shared access.
    /// </summary>
    public static async Task<Stream> OpenUploadStreamAsync(string fullPath, CancellationToken ct = default)
    {
        var length = await RetryLockedAsync(fullPath, ct, () =>
            Task.FromResult(new FileInfo(fullPath).Length)).ConfigureAwait(false);
        if (length <= UploadSnapshotLimitBytes)
        {
            var bytes = await RetryLockedAsync(fullPath, ct, () =>
                RunAsync(async () =>
                    await File.ReadAllBytesAsync(fullPath, ct).ConfigureAwait(false))).ConfigureAwait(false);
            return new MemoryStream(bytes, writable: false);
        }

        return await RetryLockedAsync(fullPath, ct, () =>
            Task.FromResult<Stream>(OpenSharedRead(fullPath))).ConfigureAwait(false);
    }

    /// <summary>Read handle that never blocks (or is blocked by) a concurrent note save.</summary>
    public static FileStream OpenSharedRead(string fullPath) =>
        new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>
    /// SLK1: mapped hash/read uses the same 4-attempt lock bound as upload/download.
    /// Exclusive FileShare.None throws sharing on the first OpenSharedRead.
    /// </summary>
    public static FileStream OpenSharedReadWithLockRetry(string fullPath) =>
        RetryLockedAsync(fullPath, CancellationToken.None, () =>
            Task.FromResult(OpenSharedRead(fullPath))).GetAwaiter().GetResult();

    /// <summary>
    /// Retry sharing-lock IO outside the mapped mutex so Notes save is not blocked during the sleep.
    /// Missing-path and non-lock failures throw immediately.
    /// </summary>
    private static async Task RetryLockedAsync(string fullPath, CancellationToken ct, Func<Task> io)
    {
        await RetryLockedAsync(fullPath, ct, async () =>
        {
            await io().ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    private static async Task<T> RetryLockedAsync<T>(string fullPath, CancellationToken ct, Func<Task<T>> io)
    {
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await io().ConfigureAwait(false);
            }
            catch (Exception ex) when (SyncLockedFile.IsLocked(ex) && attempt < LockSleepsMs.Length)
            {
                var sleepMs = LockSleepsMs[attempt];
                SyncLockedFile.LogWait(fullPath, sleepMs);
                LockedWaitHook?.Invoke(fullPath, sleepMs);
                await Task.Delay(sleepMs, ct).ConfigureAwait(false);
            }
        }
    }

    private static void EnsureParentDirectory(string fullPath)
    {
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }
}

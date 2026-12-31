using System.IO;

namespace ProtoLink.Communicator.Windows.Services.Sync;

public sealed partial class SyncEngine
{
    private readonly HashSet<string> _deferredLocked = new(StringComparer.Ordinal);
    private MappedSyncLiveStatus _lastLiveStatus;
    private bool _hasLastLiveStatus;

    /// <summary>SLK1: Sync log note <c>locked deferred {file}</c>.</summary>
    internal Action<string>? OnLockedDeferred { get; set; }

    private async Task RunWithLockedIoHooksAsync(Func<Task> work)
    {
        var previous = MappedFolderIoGate.LockedWaitHook;
        MappedFolderIoGate.LockedWaitHook = OnMappedLockWait;
        _deferredLocked.Clear();
        try
        {
            await work().ConfigureAwait(false);
        }
        finally
        {
            MappedFolderIoGate.LockedWaitHook = previous;
        }
    }

    private async Task<T> RunWithLockedIoHooksAsync<T>(Func<Task<T>> work)
    {
        var previous = MappedFolderIoGate.LockedWaitHook;
        MappedFolderIoGate.LockedWaitHook = OnMappedLockWait;
        _deferredLocked.Clear();
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            MappedFolderIoGate.LockedWaitHook = previous;
        }
    }

    private void OnMappedLockWait(string fullPath, int sleepMs)
    {
        _ = sleepMs;
        var name = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(name))
            name = fullPath;
        if (_hasLastLiveStatus)
        {
            PublishLive(_lastLiveStatus with { LockedFileName = name });
            return;
        }

        if (_activityMapping == null)
            return;
        PublishLive(new MappedSyncLiveStatus(
            MappedSyncStatusFormat.FolderLabel(_activityMapping),
            MappedSyncPipelineStep.FileBytes,
            name,
            MappedSyncByteDirection.None,
            "",
            name));
    }

    private bool HasDeferredLockedBytes() => _deferredLocked.Count > 0;

    private void DeferLockedMappedFile(string phase, string relativePath, string fullPath, Exception ex)
    {
        var path = SyncPathUtil.Normalize(relativePath);
        if (!string.IsNullOrEmpty(path))
            _deferredLocked.Add(path);
        else
            _deferredLocked.Add(fullPath);
        SyncLockedFile.LogDeferred(phase, relativePath, fullPath, ex);
        var name = Path.GetFileName(string.IsNullOrWhiteSpace(relativePath) ? fullPath : relativePath);
        try
        {
            OnLockedDeferred?.Invoke(name);
        }
        catch (Exception cb) when (cb is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine(
                $"SLK1 deferred note: {cb.GetType().Name}: {cb.Message}");
        }
    }

    /// <summary>Handle missing-path or deferred lock on mapped byte IO. Other exceptions stay with the caller.</summary>
    private bool TrySoftFailMappedByteIo(string phase, string relativePath, string fullPath, Exception ex)
    {
        if (SyncMissingLocalPath.IsMissing(ex))
        {
            SyncMissingLocalPath.Log(phase, relativePath, fullPath, ex);
            return true;
        }

        if (SyncLockedFile.IsLocked(ex))
        {
            DeferLockedMappedFile(phase, relativePath, fullPath, ex);
            return true;
        }

        return false;
    }
}

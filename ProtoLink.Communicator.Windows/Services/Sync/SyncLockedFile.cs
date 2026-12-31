using System.Diagnostics;
using System.IO;

namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// SLK1: mapped Sync byte lock / in-use / access-denied. Distinct from NFR-SYNC-1 missing-path.
/// </summary>
public static class SyncLockedFile
{
    public static bool IsLocked(Exception ex) =>
        !SyncMissingLocalPath.IsMissing(ex)
        && ex is IOException or UnauthorizedAccessException;

    public static void LogWait(string fullPath, int sleepMs)
    {
        var name = Path.GetFileName(fullPath);
        Trace.WriteLine($"[SyncEngine] locked wait {sleepMs}ms: {name} full={fullPath}");
    }

    public static void LogDeferred(string phase, string relativePath, string fullPath, Exception ex)
    {
        var name = Path.GetFileName(string.IsNullOrWhiteSpace(relativePath) ? fullPath : relativePath);
        Trace.WriteLine(
            $"[SyncEngine] locked deferred {name} ({phase}): relative={relativePath} full={fullPath} — {ex.GetType().Name}: {ex.Message}");
    }
}

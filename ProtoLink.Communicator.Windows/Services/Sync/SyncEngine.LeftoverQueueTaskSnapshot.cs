using System.IO;

namespace ProtoLink.Communicator.Windows.Services.Sync;

public sealed partial class SyncEngine
{
    /// <summary>
    /// Live 1.2.123: leftover bind SnapshotMappedFs walked leftover live-verify/bin native
    /// before nested evidence uploaded. Snapshot queue-task trees only and skip deferred
    /// bin/obj so leftover ApplyLocal can bind evidence without that native walk.
    /// Missing/IO refuse soft-fails per item and continues (NFR-SYNC-1).
    /// </summary>
    private List<FsEntry> SnapshotLeftoverQueueTaskFs(string rootPath)
    {
        var result = new List<FsEntry>();
        if (!Directory.Exists(rootPath))
            return result;

        foreach (var taskRel in AgentsRoleQueuePaths.EnumerateLocalQueueTaskFolders(rootPath))
        {
            CollectLeftoverQueueTaskTree(rootPath, taskRel, result);
        }

        return result;
    }

    private void CollectLeftoverQueueTaskTree(string rootPath, string relativeFolder, List<FsEntry> result)
    {
        if (AgentsRoleQueuePaths.IsDeferredLeftoverBuildOutput(relativeFolder))
            return;

        var full = ToFull(rootPath, relativeFolder);
        if (!Directory.Exists(full))
        {
            SyncMissingLocalPath.Log("SnapshotLeftoverQueueTaskFs", relativeFolder, full);
            return;
        }

        EmitWalkFolder(relativeFolder);
        long folderSize = 0;

        string[] files;
        try
        {
            files = Directory.GetFiles(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SyncMissingLocalPath.Log("SnapshotLeftoverQueueTaskFs", relativeFolder, full, ex);
            files = Array.Empty<string>();
        }

        foreach (var file in files)
        {
            var rel = SyncPathUtil.Join(relativeFolder, Path.GetFileName(file));
            if (AgentsRoleQueuePaths.IsDeferredLeftoverBuildOutput(rel))
                continue;
            try
            {
                if (!File.Exists(file))
                {
                    SyncMissingLocalPath.Log("SnapshotLeftoverQueueTaskFs", rel, file);
                    continue;
                }

                var len = new FileInfo(file).Length;
                folderSize += len;
                result.Add(new FsEntry
                {
                    RelativePath = rel,
                    IsFolder = false,
                    SizeBytes = len,
                    ContentHash = ""
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SyncMissingLocalPath.Log("SnapshotLeftoverQueueTaskFs", rel, file, ex);
            }
        }

        string[] dirs;
        try
        {
            dirs = Directory.GetDirectories(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SyncMissingLocalPath.Log("SnapshotLeftoverQueueTaskFs", relativeFolder, full, ex);
            dirs = Array.Empty<string>();
        }

        foreach (var dir in dirs)
        {
            var childRel = SyncPathUtil.Join(relativeFolder, Path.GetFileName(dir));
            if (AgentsRoleQueuePaths.IsDeferredLeftoverBuildOutput(childRel))
                continue;
            var before = result.Count;
            CollectLeftoverQueueTaskTree(rootPath, childRel, result);
            var childFolder = result.Skip(before).FirstOrDefault(e =>
                e.IsFolder
                && SyncPathUtil.Normalize(e.RelativePath) == SyncPathUtil.Normalize(childRel));
            if (childFolder != null)
                folderSize += childFolder.SizeBytes;
        }

        result.Add(new FsEntry
        {
            RelativePath = relativeFolder,
            IsFolder = true,
            SizeBytes = folderSize
        });
    }
}

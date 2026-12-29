using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;

namespace ProtoLink.Communicator.Windows.ViewModels;

public static class CloudMappingMirrorPaths
{
    /// <summary>True if <paramref name="cloudFolderId"/> is a mapped root, or appears in the breadcrumb under a mapped root; outputs that root and the local directory for the cloud folder.</summary>
    public static bool TryGetSyncedMirror(
        Guid cloudFolderId,
        IReadOnlyList<CloudBreadcrumbEntry> breadcrumbPath,
        IEnumerable<CloudSyncMapping> syncMappings,
        out CloudSyncMapping rootMapping,
        out string localDirectory)
    {
        rootMapping = null!;
        localDirectory = null!;
        // Mapped root: resolve LocalPath by folder id even when breadcrumb lags (Android parity).
        var selfMap = syncMappings.FirstOrDefault(
            x => x.CloudFolderId == cloudFolderId && !string.IsNullOrWhiteSpace(x.LocalPath));
        if (selfMap != null)
        {
            rootMapping = selfMap;
            localDirectory = selfMap.LocalPath;
            return true;
        }

        var idx = -1;
        for (var i = 0; i < breadcrumbPath.Count; i++)
        {
            if (breadcrumbPath[i].Id == cloudFolderId)
            {
                idx = i;
                break;
            }
        }

        if (idx < 0) return false;

        CloudSyncMapping? mapping = null;
        var mapIndex = -1;
        for (var i = idx; i >= 0; i--)
        {
            var m = syncMappings.FirstOrDefault(x => x.CloudFolderId == breadcrumbPath[i].Id);
            if (m != null && !string.IsNullOrWhiteSpace(m.LocalPath))
            {
                mapping = m;
                mapIndex = i;
                break;
            }
        }

        if (mapping == null) return false;

        rootMapping = mapping;
        var segments = new List<string> { mapping.LocalPath };
        for (var j = mapIndex + 1; j <= idx; j++)
            segments.Add(breadcrumbPath[j].Name);
        localDirectory = Path.Combine(segments.ToArray());
        return true;
    }

    /// <summary>
    /// FTD2: Notes path covered by a SyncMapping LocalPath opens as that mapped Cloud folder
    /// so Combined/Local/Cloud looks union disk + listing-cache kids.
    /// Prefers the longest matching LocalPath (deepest map wins).
    /// </summary>
    public static bool TryFindMappingCoveringLocalPath(
        string? localPath,
        IEnumerable<CloudSyncMapping>? syncMappings,
        out CloudSyncMapping mapping)
    {
        mapping = null!;
        var full = LocalPathCoverage.TryNormalizeFull(localPath);
        if (full == null || syncMappings == null)
            return false;

        CloudSyncMapping? best = null;
        var bestLen = -1;
        foreach (var candidate in syncMappings)
        {
            if (candidate == null
                || candidate.CloudFolderId == Guid.Empty
                || string.IsNullOrWhiteSpace(candidate.LocalPath))
                continue;
            var root = LocalPathCoverage.TryNormalizeFull(candidate.LocalPath);
            if (root == null || !LocalPathCoverage.IsUnderOrEqual(full, root))
                continue;
            if (root.Length <= bestLen)
                continue;
            best = candidate;
            bestLen = root.Length;
        }

        if (best == null)
            return false;
        mapping = best;
        return true;
    }

    /// <summary>
    /// FTD2: recover a CML1 provisional LastOpen folder by hashing relative paths under live maps.
    /// Cold start has no tree-stamped local directory, so listing/union would otherwise stay empty.
    /// NFR-SYNC-1: missing/locked map paths soft-fail and continue the next map.
    /// </summary>
    public static bool TryFindProvisionalMirror(
        Guid provisionalId,
        IEnumerable<CloudSyncMapping>? syncMappings,
        out CloudSyncMapping mapping,
        out string localDirectory,
        out string relativePath)
    {
        mapping = null!;
        localDirectory = null!;
        relativePath = "";
        if (!CloudInteractiveListing.IsProvisionalLocalId(provisionalId) || syncMappings == null)
            return false;

        const int maxVisited = 2000;
        const int maxDepth = 12;
        var visited = 0;
        foreach (var candidate in syncMappings)
        {
            if (candidate is null
                || candidate.CloudFolderId == Guid.Empty
                || string.IsNullOrWhiteSpace(candidate.LocalPath))
                continue;

            var root = LocalPathCoverage.TryNormalizeFull(candidate.LocalPath);
            if (root == null)
                continue;

            try
            {
                if (!Directory.Exists(root))
                    continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var queue = new Queue<(string Dir, string Rel, int Depth)>();
            queue.Enqueue((root, "", 0));
            while (queue.Count > 0 && visited < maxVisited)
            {
                var (dir, rel, depth) = queue.Dequeue();
                visited++;
                IEnumerable<string> children;
                try
                {
                    children = Directory.EnumerateDirectories(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var child in children)
                {
                    string leaf;
                    try
                    {
                        leaf = Path.GetFileName(child.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(leaf))
                        continue;

                    var childRel = string.IsNullOrEmpty(rel) ? leaf : rel + "/" + leaf;
                    if (CloudInteractiveListing.ProvisionalLocalId(childRel) == provisionalId)
                    {
                        mapping = candidate;
                        localDirectory = child;
                        relativePath = childRel.Replace('\\', '/');
                        return true;
                    }

                    if (depth + 1 < maxDepth)
                        queue.Enqueue((child, childRel, depth + 1));
                }
            }
        }

        return false;
    }

    /// <summary>Parent cloud folder must be the current breadcrumb tip. Child is a direct subfolder (e.g. row in the list).</summary>
    public static bool TryGetSyncedMirrorForChildFolder(
        Guid parentCloudFolderId,
        string childFolderName,
        IReadOnlyList<CloudBreadcrumbEntry> breadcrumbPath,
        IEnumerable<CloudSyncMapping> syncMappings,
        out CloudSyncMapping rootMapping,
        out string localDirectoryForChild)
    {
        rootMapping = null!;
        localDirectoryForChild = null!;
        if (breadcrumbPath.Count == 0 || breadcrumbPath[^1].Id != parentCloudFolderId) return false;
        if (!TryGetSyncedMirror(parentCloudFolderId, breadcrumbPath, syncMappings, out rootMapping, out var parentLocal))
            return false;
        localDirectoryForChild = Path.Combine(parentLocal, childFolderName);
        return true;
    }

    public static string? GetLocalPathForCloudItem(
        CloudItemViewModel item,
        IReadOnlyList<CloudBreadcrumbEntry> breadcrumbPath,
        IEnumerable<CloudSyncMapping> syncMappings)
    {
        // Mapped root deleted from a parent list (breadcrumb tip is not the mapped folder):
        // resolve LocalPath from item.Id itself — AT-CFD-6.
        var selfMapping = syncMappings.FirstOrDefault(
            x => x.CloudFolderId == item.Id && !string.IsNullOrWhiteSpace(x.LocalPath));
        if (selfMapping != null)
            return selfMapping.LocalPath;

        CloudSyncMapping? mapping = null;
        var mapIndex = -1;
        for (var i = breadcrumbPath.Count - 1; i >= 0; i--)
        {
            var m = syncMappings.FirstOrDefault(x => x.CloudFolderId == breadcrumbPath[i].Id);
            if (m != null && !string.IsNullOrWhiteSpace(m.LocalPath))
            {
                mapping = m;
                mapIndex = i;
                break;
            }
        }

        if (mapping == null) return null;
        var segments = new List<string> { mapping.LocalPath };
        for (var j = mapIndex + 1; j < breadcrumbPath.Count; j++)
            segments.Add(breadcrumbPath[j].Name);
        segments.Add(item.Name);
        return Path.Combine(segments.ToArray());
    }

    /// <summary>
    /// Removes the local mirror path when present. Missing path is a no-op.
    /// NFR-SYNC-1: IO failures soft-fail (log + return false) so Cloud delete is not aborted.
    /// Retries briefly — Sync may still hold shared handles under a parent map (AT-CFD-6).
    /// </summary>
    /// <returns>True when nothing to do or delete succeeded; false on soft-failed IO.</returns>
    public static bool DeleteLocalMirror(CloudItemViewModel item, string? fullPath, int attempts = 5)
    {
        if (string.IsNullOrEmpty(fullPath)) return true;
        if (attempts < 1) attempts = 1;
        Exception? last = null;
        for (var i = 0; i < attempts; i++)
        {
            try
            {
                if (item.IsFolder)
                {
                    if (!Directory.Exists(fullPath)) return true;
                    ClearReadOnlyRecursive(fullPath);
                    Directory.Delete(fullPath, recursive: true);
                }
                else
                {
                    if (!File.Exists(fullPath)) return true;
                    var fi = new FileInfo(fullPath);
                    if (fi.Exists && fi.IsReadOnly) fi.IsReadOnly = false;
                    File.Delete(fullPath);
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                if (i < attempts - 1)
                    System.Threading.Thread.Sleep(40 * (i + 1));
            }
        }

        System.Diagnostics.Debug.WriteLine(
            $"DeleteLocalMirror soft-fail: {last?.GetType().Name}: {last?.Message} path={fullPath}");
        return false;
    }

    private static void ClearReadOnlyRecursive(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try
            {
                var fi = new FileInfo(file);
                if (fi.IsReadOnly) fi.IsReadOnly = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort; Directory.Delete will soft-fail if still locked.
            }
        }
    }
}

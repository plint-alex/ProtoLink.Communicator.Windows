using System.IO;

namespace LocalFolderTreeSpike;

/// <summary>
/// LBS1: execute Soft Ready BytePlan Add/Update/Remove as real local byte ops.
/// Soft-fail per item and continue (NFR-SYNC-1 spirit). Caller holds <see cref="SerialUpdateGuard"/>.
/// </summary>
public static class BytePlanApplier
{
    public static LocalSpikeStateDocument Apply(
        LocalSpikeStateDocument local,
        IReadOnlyList<CloudFileSnapshot> cloudFiles,
        string rootPath,
        DateTimeOffset? now = null,
        ICollection<string>? softFailures = null)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(cloudFiles);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        var stamp = now ?? DateTimeOffset.UtcNow;
        var fullRoot = Path.GetFullPath(rootPath);
        var next = Clone(local);
        var cloudByRel = new Dictionary<string, CloudFileSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var cloud in cloudFiles)
        {
            if (string.IsNullOrWhiteSpace(cloud.RelativePath))
            {
                continue;
            }

            cloudByRel[NormalizeRel(cloud.RelativePath)] = cloud;
        }

        foreach (var item in next.Items.Values
                     .Where(i => !i.IsDirectory && IsUnderRoot(fullRoot, i.FullPath))
                     .ToArray())
        {
            if (item.BytePlan == BytePlanKind.None)
            {
                continue;
            }

            try
            {
                switch (item.BytePlan)
                {
                    case BytePlanKind.Add:
                        ApplyAdd(next, item, cloudByRel, fullRoot, stamp, softFailures);
                        break;
                    case BytePlanKind.Update:
                        ApplyUpdate(next, item, cloudByRel, fullRoot, stamp, softFailures);
                        break;
                    case BytePlanKind.Remove:
                        ApplyRemove(next, item, softFailures);
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                softFailures?.Add($"{item.BytePlan} {item.FullPath}: {ex.GetType().Name}");
            }
        }

        SpikeStatusChrome.ApplyAll(next);
        return next;
    }

    private static void ApplyAdd(
        LocalSpikeStateDocument next,
        LocalItemRecord item,
        IReadOnlyDictionary<string, CloudFileSnapshot> cloudByRel,
        string fullRoot,
        DateTimeOffset stamp,
        ICollection<string>? softFailures)
    {
        var rel = ToRelative(fullRoot, item.FullPath);
        if (!cloudByRel.TryGetValue(rel, out var cloud) || cloud.Payload is null)
        {
            softFailures?.Add($"Add {item.FullPath}: missing Soft Ready payload");
            return;
        }

        var parent = Path.GetDirectoryName(item.FullPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllBytes(item.FullPath, cloud.Payload);
        var hash = ContentHasher.HashFileOrNull(item.FullPath) ?? cloud.ContentHash;
        next.Items[item.FullPath] = item with
        {
            SizeBytes = cloud.SizeBytes,
            ContentHash = string.IsNullOrEmpty(cloud.ContentHash) ? hash : cloud.ContentHash,
            CloudSizeBytes = cloud.SizeBytes,
            CloudContentHash = cloud.ContentHash,
            CloudMetaKnown = true,
            ChildrenMetaKnown = true,
            BytePlan = BytePlanKind.None,
            StateUpdatedAt = stamp
        };
    }

    private static void ApplyUpdate(
        LocalSpikeStateDocument next,
        LocalItemRecord item,
        IReadOnlyDictionary<string, CloudFileSnapshot> cloudByRel,
        string fullRoot,
        DateTimeOffset stamp,
        ICollection<string>? softFailures)
    {
        var rel = ToRelative(fullRoot, item.FullPath);
        if (!cloudByRel.TryGetValue(rel, out var cloud) || cloud.Payload is null)
        {
            softFailures?.Add($"Update {item.FullPath}: missing Soft Ready payload");
            return;
        }

        var parent = Path.GetDirectoryName(item.FullPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllBytes(item.FullPath, cloud.Payload);
        var hash = ContentHasher.HashFileOrNull(item.FullPath) ?? cloud.ContentHash;
        next.Items[item.FullPath] = item with
        {
            SizeBytes = cloud.SizeBytes,
            ContentHash = string.IsNullOrEmpty(cloud.ContentHash) ? hash : cloud.ContentHash,
            CloudSizeBytes = cloud.SizeBytes,
            CloudContentHash = cloud.ContentHash,
            CloudMetaKnown = true,
            BytePlan = BytePlanKind.None,
            StateUpdatedAt = stamp
        };
    }

    private static void ApplyRemove(
        LocalSpikeStateDocument next,
        LocalItemRecord item,
        ICollection<string>? softFailures)
    {
        if (!File.Exists(item.FullPath))
        {
            softFailures?.Add($"Remove {item.FullPath}: FileNotFound (continue)");
            next.Items.Remove(item.FullPath);
            return;
        }

        try
        {
            File.Delete(item.FullPath);
            next.Items.Remove(item.FullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            softFailures?.Add($"Remove {item.FullPath}: {ex.GetType().Name}");
            // Keep inventory + Remove plan so Combined honesty remains until next pass.
        }
    }

    private static LocalSpikeStateDocument Clone(LocalSpikeStateDocument source) =>
        new()
        {
            Version = source.Version,
            RootPaths = source.RootPaths.ToList(),
            Items = source.Items.ToDictionary(
                p => p.Key,
                p => p.Value,
                StringComparer.OrdinalIgnoreCase),
            LastPaintPhase = source.LastPaintPhase,
            PhaseLog = source.PhaseLog.ToList()
        };

    private static bool IsUnderRoot(string root, string path)
    {
        var full = Path.GetFullPath(path);
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                     + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
               || string.Equals(full, root, StringComparison.OrdinalIgnoreCase);
    }

    private static string ToRelative(string root, string fullPath)
    {
        var rootFull = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(fullPath);
        if (full.Length <= rootFull.Length)
        {
            return "";
        }

        return NormalizeRel(full[(rootFull.Length + 1)..]);
    }

    private static string NormalizeRel(string rel) =>
        rel.Replace('/', Path.DirectorySeparatorChar)
            .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}

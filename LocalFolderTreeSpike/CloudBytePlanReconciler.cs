using System.IO;

namespace LocalFolderTreeSpike;

/// <summary>
/// After local paint/scan: reconcile Soft Ready cloud fixture into local store.
/// Marks file bytes Add / Update / Remove (LBS1 <see cref="BytePlanApplier"/> executes them).
/// Does not pull Communicator SyncEngine.
/// </summary>
public static class CloudBytePlanReconciler
{
    public static LocalSpikeStateDocument Reconcile(
        LocalSpikeStateDocument local,
        IReadOnlyList<CloudFileSnapshot> cloudFiles,
        string rootPath,
        DateTimeOffset? now = null)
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

        var localFilesUnderRoot = next.Items.Values
            .Where(i => !i.IsDirectory && IsUnderRoot(fullRoot, i.FullPath))
            .ToList();

        var seenCloudRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var localFile in localFilesUnderRoot)
        {
            var rel = ToRelative(fullRoot, localFile.FullPath);
            if (cloudByRel.TryGetValue(rel, out var cloud))
            {
                seenCloudRels.Add(rel);
                var same =
                    localFile.SizeBytes == cloud.SizeBytes
                    && string.Equals(
                        localFile.ContentHash ?? "",
                        cloud.ContentHash ?? "",
                        StringComparison.OrdinalIgnoreCase);
                next.Items[localFile.FullPath] = localFile with
                {
                    CloudMetaKnown = true,
                    CloudSizeBytes = cloud.SizeBytes,
                    CloudContentHash = cloud.ContentHash,
                    BytePlan = same ? BytePlanKind.None : BytePlanKind.Update,
                    StateUpdatedAt = stamp
                };
            }
            else
            {
                // Local only → plan Remove (cloud missing this file).
                next.Items[localFile.FullPath] = localFile with
                {
                    CloudMetaKnown = true,
                    CloudSizeBytes = null,
                    CloudContentHash = null,
                    BytePlan = BytePlanKind.Remove,
                    StateUpdatedAt = stamp
                };
            }
        }

        foreach (var (rel, cloud) in cloudByRel)
        {
            if (seenCloudRels.Contains(rel))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(Path.Combine(fullRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            next.Items[fullPath] = new LocalItemRecord
            {
                FullPath = fullPath,
                Name = Path.GetFileName(fullPath),
                IsDirectory = false,
                SizeBytes = null,
                ContentHash = null,
                CloudMetaKnown = true,
                ChildrenMetaKnown = true,
                CloudSizeBytes = cloud.SizeBytes,
                CloudContentHash = cloud.ContentHash,
                BytePlan = BytePlanKind.Add,
                Chrome = SpikeChromeKind.Cloud,
                StateUpdatedAt = stamp
            };
        }

        // Mark directories under root: children meta already from scan; cloud meta known after reconcile.
        foreach (var dir in next.Items.Values.Where(i => i.IsDirectory && IsUnderRoot(fullRoot, i.FullPath)).ToArray())
        {
            next.Items[dir.FullPath] = dir with
            {
                CloudMetaKnown = true,
                BytePlan = BytePlanKind.None,
                StateUpdatedAt = dir.StateUpdatedAt
            };
        }

        if (next.Items.TryGetValue(fullRoot, out var rootItem) && rootItem.IsDirectory)
        {
            next.Items[fullRoot] = rootItem with
            {
                CloudMetaKnown = true,
                ChildrenMetaKnown = true,
                BytePlan = BytePlanKind.None
            };
        }

        SpikeStatusChrome.ApplyAll(next);
        return next;
    }

    /// <summary>
    /// Soft Ready seed: cloud matches local files exactly (all Mapped after reconcile),
    /// unless <paramref name="intentionalDiffs"/> injects Add/Update/Remove cases.
    /// </summary>
    public static IReadOnlyList<CloudFileSnapshot> BuildMatchingFixture(
        LocalSpikeStateDocument local,
        string rootPath,
        IEnumerable<CloudFileSnapshot>? extraCloudOnly = null,
        IEnumerable<string>? omitLocalRelativePaths = null,
        IEnumerable<(string RelativePath, long SizeBytes, string ContentHash, byte[]? Payload)>? overrideFiles = null)
    {
        ArgumentNullException.ThrowIfNull(local);
        var fullRoot = Path.GetFullPath(rootPath);
        var omit = new HashSet<string>(
            (omitLocalRelativePaths ?? Array.Empty<string>()).Select(NormalizeRel),
            StringComparer.OrdinalIgnoreCase);
        var overrides = (overrideFiles ?? Array.Empty<(string, long, string, byte[]?)>())
            .ToDictionary(x => NormalizeRel(x.RelativePath), x => x, StringComparer.OrdinalIgnoreCase);

        var list = new List<CloudFileSnapshot>();
        foreach (var file in local.Items.Values.Where(i => !i.IsDirectory && IsUnderRoot(fullRoot, i.FullPath)))
        {
            var rel = ToRelative(fullRoot, file.FullPath);
            if (omit.Contains(rel))
            {
                continue;
            }

            if (overrides.TryGetValue(rel, out var ov))
            {
                list.Add(new CloudFileSnapshot
                {
                    RelativePath = rel,
                    SizeBytes = ov.SizeBytes,
                    ContentHash = ov.ContentHash,
                    Payload = ov.Payload
                });
            }
            else
            {
                list.Add(new CloudFileSnapshot
                {
                    RelativePath = rel,
                    SizeBytes = file.SizeBytes ?? 0,
                    ContentHash = file.ContentHash ?? ""
                });
            }
        }

        if (extraCloudOnly is not null)
        {
            list.AddRange(extraCloudOnly);
        }

        return list;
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

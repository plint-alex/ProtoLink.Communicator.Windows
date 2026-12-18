using System.IO;

namespace LocalFolderTreeSpike;

/// <summary>
/// Walks root folders on disk and builds/merges local state rows.
/// Soft-fails per item on IO/access errors; does not abort the pass.
/// After enumerate, ChildrenMetaKnown=true; CloudMetaKnown stays false until cloud phase (Incomplete gray).
/// </summary>
public static class LocalSpikeScanner
{
    public static LocalSpikeStateDocument Scan(
        IEnumerable<string> rootPaths,
        LocalSpikeStateDocument? previous = null,
        DateTimeOffset? now = null,
        ICollection<string>? softFailures = null)
    {
        ArgumentNullException.ThrowIfNull(rootPaths);

        var stamp = now ?? DateTimeOffset.UtcNow;
        var previousItems = previous?.Items ?? new Dictionary<string, LocalItemRecord>(StringComparer.OrdinalIgnoreCase);
        var nextItems = new Dictionary<string, LocalItemRecord>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<string>();

        foreach (var root in rootPaths)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            string fullRoot;
            try
            {
                fullRoot = Path.GetFullPath(root);
            }
            catch (Exception)
            {
                continue;
            }

            if (!roots.Any(r => string.Equals(r, fullRoot, StringComparison.OrdinalIgnoreCase)))
            {
                roots.Add(fullRoot);
            }

            if (!Directory.Exists(fullRoot))
            {
                // NFR-SYNC-1 spirit: missing mapped/local root soft-fails and stays in the store.
                softFailures?.Add($"Missing local root {fullRoot}");
                UpsertMissingRoot(fullRoot, previousItems, nextItems, stamp);
                continue;
            }

            UpsertDirectoryTree(fullRoot, previousItems, nextItems, stamp);
        }

        var doc = new LocalSpikeStateDocument
        {
            Version = 2,
            RootPaths = roots,
            Items = nextItems,
            LastPaintPhase = previous?.LastPaintPhase ?? "",
            PhaseLog = previous?.PhaseLog?.ToList() ?? new List<string>()
        };
        SpikeStatusChrome.ApplyAll(doc);
        return doc;
    }

    private static void UpsertMissingRoot(
        string fullRoot,
        IReadOnlyDictionary<string, LocalItemRecord> previous,
        Dictionary<string, LocalItemRecord> next,
        DateTimeOffset stamp)
    {
        var name = Path.GetFileName(fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(name))
        {
            name = fullRoot;
        }

        next[fullRoot] = Merge(
            previous,
            new LocalItemRecord
            {
                FullPath = fullRoot,
                Name = name,
                IsDirectory = true,
                ChildrenMetaKnown = false,
                CloudMetaKnown = false,
                Chrome = SpikeChromeKind.Incomplete,
                StateUpdatedAt = stamp
            },
            stamp);
    }

    private static void UpsertDirectoryTree(
        string folderPath,
        IReadOnlyDictionary<string, LocalItemRecord> previous,
        Dictionary<string, LocalItemRecord> next,
        DateTimeOffset stamp)
    {
        var name = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(name))
        {
            name = folderPath;
        }

        IReadOnlyList<string> subdirs;
        IReadOnlyList<string> files;
        var childrenKnown = true;
        try
        {
            subdirs = LocalFolderEnumerator.ListSubfolderPaths(folderPath);
            files = LocalFolderEnumerator.ListFilePaths(folderPath);
        }
        catch (UnauthorizedAccessException)
        {
            childrenKnown = false;
            subdirs = Array.Empty<string>();
            files = Array.Empty<string>();
        }
        catch (IOException)
        {
            childrenKnown = false;
            subdirs = Array.Empty<string>();
            files = Array.Empty<string>();
        }

        next[folderPath] = Merge(
            previous,
            new LocalItemRecord
            {
                FullPath = folderPath,
                Name = name,
                IsDirectory = true,
                SizeBytes = null,
                ContentHash = null,
                ChildrenMetaKnown = childrenKnown,
                CloudMetaKnown = false,
                BytePlan = BytePlanKind.None,
                Chrome = SpikeChromeKind.Incomplete,
                StateUpdatedAt = stamp
            },
            stamp);

        if (!childrenKnown)
        {
            return;
        }

        foreach (var filePath in files)
        {
            long? size = null;
            try
            {
                size = new FileInfo(filePath).Length;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            catch (IOException)
            {
                continue;
            }

            var hash = ContentHasher.HashFileOrNull(filePath);
            var fileName = Path.GetFileName(filePath);
            next[filePath] = Merge(
                previous,
                new LocalItemRecord
                {
                    FullPath = filePath,
                    Name = fileName,
                    IsDirectory = false,
                    SizeBytes = size,
                    ContentHash = hash,
                    ChildrenMetaKnown = true,
                    CloudMetaKnown = false,
                    BytePlan = BytePlanKind.None,
                    Chrome = SpikeChromeKind.Incomplete,
                    StateUpdatedAt = stamp
                },
                stamp);
        }

        foreach (var childDir in subdirs)
        {
            UpsertDirectoryTree(childDir, previous, next, stamp);
        }
    }

    private static LocalItemRecord Merge(
        IReadOnlyDictionary<string, LocalItemRecord> previous,
        LocalItemRecord scanned,
        DateTimeOffset stamp)
    {
        if (!previous.TryGetValue(scanned.FullPath, out var old))
        {
            return scanned with { StateUpdatedAt = stamp };
        }

        var unchanged =
            old.IsDirectory == scanned.IsDirectory
            && string.Equals(old.Name, scanned.Name, StringComparison.Ordinal)
            && old.SizeBytes == scanned.SizeBytes
            && string.Equals(old.ContentHash, scanned.ContentHash, StringComparison.OrdinalIgnoreCase)
            && old.ChildrenMetaKnown == scanned.ChildrenMetaKnown;

        if (unchanged)
        {
            // Local scan clears cloud-known until cloud phase; keep stamp if local payload same.
            return old with
            {
                FullPath = scanned.FullPath,
                Name = scanned.Name,
                IsDirectory = scanned.IsDirectory,
                SizeBytes = scanned.SizeBytes,
                ContentHash = scanned.ContentHash,
                ChildrenMetaKnown = scanned.ChildrenMetaKnown,
                CloudMetaKnown = false,
                CloudSizeBytes = null,
                CloudContentHash = null,
                BytePlan = BytePlanKind.None,
                Chrome = SpikeChromeKind.Incomplete
            };
        }

        return scanned with { StateUpdatedAt = stamp };
    }
}

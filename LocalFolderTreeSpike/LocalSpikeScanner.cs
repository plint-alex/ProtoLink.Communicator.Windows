using System.IO;

namespace LocalFolderTreeSpike;

/// <summary>
/// Walks root folders on disk and builds/merges local state rows (name/size/hash/stateUpdatedAt).
/// Soft-fails per item on IO/access errors; does not abort the pass.
/// </summary>
public static class LocalSpikeScanner
{
    public static LocalSpikeStateDocument Scan(
        IEnumerable<string> rootPaths,
        LocalSpikeStateDocument? previous = null,
        DateTimeOffset? now = null)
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

            if (!Directory.Exists(fullRoot))
            {
                continue;
            }

            if (!roots.Any(r => string.Equals(r, fullRoot, StringComparison.OrdinalIgnoreCase)))
            {
                roots.Add(fullRoot);
            }

            UpsertDirectoryTree(fullRoot, previousItems, nextItems, stamp);
        }

        return new LocalSpikeStateDocument
        {
            Version = 1,
            RootPaths = roots,
            Items = nextItems
        };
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

        next[folderPath] = Merge(
            previous,
            new LocalItemRecord
            {
                FullPath = folderPath,
                Name = name,
                IsDirectory = true,
                SizeBytes = null,
                ContentHash = null,
                StateUpdatedAt = stamp
            },
            stamp);

        IReadOnlyList<string> subdirs;
        IReadOnlyList<string> files;
        try
        {
            subdirs = LocalFolderEnumerator.ListSubfolderPaths(folderPath);
            files = LocalFolderEnumerator.ListFilePaths(folderPath);
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }
        catch (IOException)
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
            && string.Equals(old.ContentHash, scanned.ContentHash, StringComparison.OrdinalIgnoreCase);

        if (unchanged)
        {
            return old with
            {
                FullPath = scanned.FullPath,
                Name = scanned.Name,
                IsDirectory = scanned.IsDirectory,
                SizeBytes = scanned.SizeBytes,
                ContentHash = scanned.ContentHash
                // keep old.StateUpdatedAt
            };
        }

        return scanned with { StateUpdatedAt = stamp };
    }
}

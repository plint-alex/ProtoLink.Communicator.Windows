using System.IO;

namespace LocalFolderTreeSpike;

/// <summary>
/// Projects direct children of a folder from persisted local state for the right panel.
/// </summary>
public static class ChildrenProjector
{
    public static IReadOnlyList<ChildRow> ProjectDirectChildren(
        LocalSpikeStateDocument document,
        string folderPath,
        LookMode look = LookMode.Combined)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);

        var normalizedParent = NormalizePath(folderPath);
        var matches = new List<LocalItemRecord>();

        foreach (var item in document.Items.Values)
        {
            if (string.IsNullOrWhiteSpace(item.FullPath))
            {
                continue;
            }

            var parent = Path.GetDirectoryName(item.FullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (parent is null)
            {
                continue;
            }

            if (!string.Equals(NormalizePath(parent), normalizedParent, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matches.Add(item);
        }

        return ProjectRecords(matches, look);
    }

    /// <summary>Map DB/query rows (LDB1) into children panel rows, filtered by LCO1 look.</summary>
    public static IReadOnlyList<ChildRow> ProjectRecords(
        IEnumerable<LocalItemRecord> items,
        LookMode look = LookMode.Combined)
    {
        ArgumentNullException.ThrowIfNull(items);

        return items
            .Where(item => LookFilter.IsVisible(item, look))
            .Select(item => new ChildRow
            {
                Name = item.Name,
                FullPath = item.FullPath,
                IsDirectory = item.IsDirectory,
                SizeDisplay = SizeDisplayFor(item, look),
                HashDisplay = HashDisplayFor(item, look),
                StateUpdatedAt = item.StateUpdatedAt,
                Chrome = LookFilter.DisplayChrome(item, look),
                StatusDisplay = LookFilter.StatusDisplay(item, look),
                BytePlanDisplay = LookFilter.BytePlanDisplay(item, look)
            })
            .OrderByDescending(r => r.IsDirectory)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string SizeDisplayFor(LocalItemRecord item, LookMode look)
    {
        if (item.IsDirectory)
        {
            return "—";
        }

        if (look == LookMode.Cloud)
        {
            return item.CloudSizeBytes?.ToString() ?? "—";
        }

        return item.SizeBytes?.ToString() ?? "—";
    }

    private static string HashDisplayFor(LocalItemRecord item, LookMode look)
    {
        if (item.IsDirectory)
        {
            return "—";
        }

        if (look == LookMode.Cloud)
        {
            return string.IsNullOrEmpty(item.CloudContentHash) ? "—" : item.CloudContentHash;
        }

        return string.IsNullOrEmpty(item.ContentHash) ? "—" : item.ContentHash;
    }

    private static string NormalizePath(string path) =>
        Path.GetFullPath(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
}

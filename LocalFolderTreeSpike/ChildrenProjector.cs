using System.IO;

namespace LocalFolderTreeSpike;

/// <summary>
/// Projects direct children of a folder from persisted local state for the right panel.
/// </summary>
public static class ChildrenProjector
{
    public static IReadOnlyList<ChildRow> ProjectDirectChildren(
        LocalSpikeStateDocument document,
        string folderPath)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);

        var normalizedParent = NormalizePath(folderPath);
        var rows = new List<ChildRow>();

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

            rows.Add(new ChildRow
            {
                Name = item.Name,
                FullPath = item.FullPath,
                IsDirectory = item.IsDirectory,
                SizeDisplay = item.IsDirectory ? "—" : (item.SizeBytes?.ToString() ?? "—"),
                HashDisplay = item.IsDirectory ? "—" : (string.IsNullOrEmpty(item.ContentHash) ? "—" : item.ContentHash),
                StateUpdatedAt = item.StateUpdatedAt,
                Chrome = item.Chrome,
                StatusDisplay = SpikeStatusChrome.Label(item.Chrome),
                BytePlanDisplay = item.BytePlan == BytePlanKind.None ? "—" : item.BytePlan.ToString()
            });
        }

        return rows
            .OrderByDescending(r => r.IsDirectory)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string NormalizePath(string path) =>
        Path.GetFullPath(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
}

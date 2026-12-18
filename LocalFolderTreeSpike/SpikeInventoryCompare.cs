using System.IO;
using System.Text;
using System.Text.Json;

namespace LocalFolderTreeSpike;

/// <summary>Local vs live Cloud inventory compare for THA1 hypothesis evidence.</summary>
public static class SpikeInventoryCompare
{
    public static SpikeInventoryReport Compare(
        string localRoot,
        IReadOnlyList<CloudFileSnapshot> cloudFiles)
    {
        return Compare(localRoot, cloudFiles, hashLocal: true);
    }

    public static SpikeInventoryReport Compare(
        string localRoot,
        IReadOnlyList<CloudFileSnapshot> cloudFiles,
        bool hashLocal)
    {
        var local = new Dictionary<string, (long Size, string Hash)>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(localRoot))
        {
            foreach (var file in Directory.EnumerateFiles(localRoot, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(localRoot, file).Replace(Path.DirectorySeparatorChar, '/');
                long size = 0;
                try
                {
                    size = new FileInfo(file).Length;
                }
                catch (IOException)
                {
                }

                local[rel] = (size, hashLocal ? (ContentHasher.HashFileOrNull(file) ?? "") : "");
            }
        }

        var cloud = new Dictionary<string, CloudFileSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in cloudFiles)
        {
            if (string.IsNullOrWhiteSpace(file.RelativePath))
            {
                continue;
            }

            cloud[file.RelativePath.Replace('\\', '/')] = file;
        }

        var localOnly = local.Keys.Where(k => !cloud.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        var cloudOnly = cloud.Keys.Where(k => !local.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        var mismatch = new List<string>();
        var match = 0;
        foreach (var (rel, loc) in local)
        {
            if (!cloud.TryGetValue(rel, out var c))
            {
                continue;
            }

            var same = hashLocal
                ? loc.Size == c.SizeBytes
                  && string.Equals(loc.Hash, c.ContentHash, StringComparison.OrdinalIgnoreCase)
                : true;
            if (same)
            {
                match++;
            }
            else
            {
                mismatch.Add(rel);
            }
        }

        return new SpikeInventoryReport
        {
            LocalRoot = localRoot,
            LocalFileCount = local.Count,
            CloudFileCount = cloud.Count,
            MatchCount = match,
            LocalOnly = localOnly,
            CloudOnly = cloudOnly,
            HashOrSizeMismatch = mismatch
        };
    }

    public static string ToJson(SpikeInventoryReport report) =>
        JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
}

public sealed class SpikeInventoryReport
{
    public string LocalRoot { get; init; } = "";

    public int LocalFileCount { get; init; }

    public int CloudFileCount { get; init; }

    public int MatchCount { get; init; }

    public List<string> LocalOnly { get; init; } = new();

    public List<string> CloudOnly { get; init; } = new();

    public List<string> HashOrSizeMismatch { get; init; } = new();

    public bool InventoriesMatch =>
        LocalOnly.Count == 0 && CloudOnly.Count == 0 && HashOrSizeMismatch.Count == 0;
}

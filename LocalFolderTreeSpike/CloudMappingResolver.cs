using System.IO;

namespace LocalFolderTreeSpike;

/// <summary>Find the Communicator map that covers a spike local root (exact or nested subtree).</summary>
public static class CloudMappingResolver
{
    public static bool TryResolve(
        IReadOnlyList<CloudSyncMapping> mappings,
        string localRoot,
        out CloudSyncMapping? mapping,
        out string relativePrefix)
    {
        mapping = null;
        relativePrefix = "";
        if (mappings is null || string.IsNullOrWhiteSpace(localRoot))
        {
            return false;
        }

        string fullRoot;
        try
        {
            fullRoot = Path.GetFullPath(localRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception)
        {
            return false;
        }

        CloudSyncMapping? best = null;
        var bestLen = -1;
        foreach (var candidate in mappings)
        {
            if (candidate.CloudFolderId == Guid.Empty || string.IsNullOrWhiteSpace(candidate.LocalPath))
            {
                continue;
            }

            string mapped;
            try
            {
                mapped = Path.GetFullPath(candidate.LocalPath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception)
            {
                continue;
            }

            if (string.Equals(fullRoot, mapped, StringComparison.OrdinalIgnoreCase)
                || fullRoot.StartsWith(mapped + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                if (mapped.Length > bestLen)
                {
                    best = candidate;
                    bestLen = mapped.Length;
                }
            }
        }

        if (best is null)
        {
            return false;
        }

        mapping = best;
        var mappedFull = Path.GetFullPath(best.LocalPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        relativePrefix = string.Equals(fullRoot, mappedFull, StringComparison.OrdinalIgnoreCase)
            ? ""
            : fullRoot[(mappedFull.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
        return true;
    }
}

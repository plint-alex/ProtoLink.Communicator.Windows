using System.IO;
using System.Text;

namespace LocalFolderTreeSpike;

/// <summary>Headless live-Cloud inventory dump for THA1 evidence (WinExe still writes a file).</summary>
internal static class SpikeCli
{
    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0 || !string.Equals(args[0], "--inventory", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (args.Length < 3)
        {
            exitCode = 2;
            return true;
        }

        var namesOnly = args.Length > 1 && string.Equals(args[1], "--names-only", StringComparison.OrdinalIgnoreCase);
        var outPath = namesOnly ? args[2] : args[1];
        var roots = namesOnly ? args.Skip(3).ToArray() : args.Skip(2).ToArray();
        if (string.IsNullOrWhiteSpace(outPath) || roots.Length == 0)
        {
            exitCode = 2;
            return true;
        }
        try
        {
            var session = CommunicatorCloudSession.TryLoad()
                          ?? throw new InvalidOperationException("Cloud login not available");
            var sb = new StringBuilder();
            using var client = new LiveCloudInventoryClient(session);
            foreach (var root in roots)
            {
                if (!CloudMappingResolver.TryResolve(session.Mappings, root, out var mapping, out var prefix)
                    || mapping is null)
                {
                    sb.AppendLine($"UNMAPPED {root}");
                    continue;
                }

                IReadOnlyList<CloudFileSnapshot> cloud;
                if (namesOnly)
                {
                    var names = client.ListRelativeFilePathsAsync(mapping.CloudFolderId, prefix).GetAwaiter().GetResult();
                    cloud = names.Select(n => new CloudFileSnapshot { RelativePath = n }).ToList();
                }
                else
                {
                    cloud = client.ListFilesAsync(mapping.CloudFolderId, prefix).GetAwaiter().GetResult();
                }

                var report = SpikeInventoryCompare.Compare(root, cloud, hashLocal: !namesOnly);
                sb.AppendLine($"ROOT {root}");
                sb.AppendLine($"MAP {mapping.CloudFolderName} {mapping.CloudFolderId:D} prefix={prefix}");
                sb.AppendLine($"KIND live files local={report.LocalFileCount} cloud={report.CloudFileCount} match={report.MatchCount} inventoriesMatch={report.InventoriesMatch}");
                sb.AppendLine("LOCAL_ONLY " + string.Join(" | ", report.LocalOnly));
                sb.AppendLine("CLOUD_ONLY " + string.Join(" | ", report.CloudOnly));
                sb.AppendLine("MISMATCH " + string.Join(" | ", report.HashOrSizeMismatch));
                foreach (var fail in client.SoftFailures)
                {
                    sb.AppendLine("SOFTFAIL " + fail);
                }

                sb.AppendLine(SpikeInventoryCompare.ToJson(report));
            }

            File.WriteAllText(outPath, sb.ToString());
        }
        catch (Exception ex)
        {
            File.WriteAllText(outPath, "ERROR " + ex.Message);
            exitCode = 1;
        }

        return true;
    }
}

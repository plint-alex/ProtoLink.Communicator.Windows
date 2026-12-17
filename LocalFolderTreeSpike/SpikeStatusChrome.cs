using System.IO;

namespace LocalFolderTreeSpike;

/// <summary>
/// FTM1/MQI1 spirit for the spike: Incomplete gray; never invent Mapped green;
/// Mapped parent with Incomplete kids demotes to Incomplete; debt demotes to MappedNotSynced.
/// </summary>
public static class SpikeStatusChrome
{
    public const uint IncompleteArgb = 0xFF8E8E8E;
    public const uint LocalArgb = 0xFFF0C000;
    public const uint CloudArgb = 0xFF1E88E5;
    public const uint MappedArgb = 0xFF43A047;
    public const uint MappedNotSyncedArgb = 0xFFE53935;

    public static uint Argb(SpikeChromeKind chrome) => chrome switch
    {
        SpikeChromeKind.Local => LocalArgb,
        SpikeChromeKind.Cloud => CloudArgb,
        SpikeChromeKind.Mapped => MappedArgb,
        SpikeChromeKind.MappedNotSynced => MappedNotSyncedArgb,
        _ => IncompleteArgb
    };

    public static string Label(SpikeChromeKind chrome) => chrome switch
    {
        SpikeChromeKind.Local => "Local",
        SpikeChromeKind.Cloud => "Cloud",
        SpikeChromeKind.Mapped => "Mapped",
        SpikeChromeKind.MappedNotSynced => "MappedNotSynced",
        _ => "Incomplete"
    };

    /// <summary>
    /// Base chrome before rollup. Incomplete when children or cloud meta unknown.
    /// Mapped only when both known and byte plan is None (complete sync).
    /// </summary>
    public static SpikeChromeKind ResolveBase(
        bool isDirectory,
        bool childrenMetaKnown,
        bool cloudMetaKnown,
        BytePlanKind bytePlan)
    {
        if (isDirectory && !childrenMetaKnown)
        {
            return SpikeChromeKind.Incomplete;
        }

        if (!cloudMetaKnown)
        {
            return SpikeChromeKind.Incomplete;
        }

        return bytePlan switch
        {
            BytePlanKind.Add => SpikeChromeKind.Cloud,
            BytePlanKind.Remove => SpikeChromeKind.Local,
            BytePlanKind.Update => SpikeChromeKind.MappedNotSynced,
            _ => SpikeChromeKind.Mapped
        };
    }

    /// <summary>
    /// MQI1 spirit: Mapped + Incomplete kid → Incomplete; Mapped + debt → MappedNotSynced.
    /// </summary>
    public static SpikeChromeKind Rollup(
        SpikeChromeKind parent,
        IEnumerable<SpikeChromeKind> children)
    {
        if (parent != SpikeChromeKind.Mapped)
        {
            return parent;
        }

        var hasIncomplete = false;
        var hasDebt = false;
        foreach (var child in children)
        {
            if (child == SpikeChromeKind.Incomplete)
            {
                hasIncomplete = true;
            }
            else if (child is SpikeChromeKind.Local
                or SpikeChromeKind.Cloud
                or SpikeChromeKind.MappedNotSynced)
            {
                hasDebt = true;
            }

            if (hasIncomplete && hasDebt)
            {
                break;
            }
        }

        if (hasIncomplete)
        {
            return SpikeChromeKind.Incomplete;
        }

        if (hasDebt)
        {
            return SpikeChromeKind.MappedNotSynced;
        }

        return parent;
    }

    /// <summary>Apply base resolve + recursive rollup for all directory rows in the document.</summary>
    public static void ApplyAll(LocalSpikeStateDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        foreach (var key in document.Items.Keys.ToArray())
        {
            var item = document.Items[key];
            var baseChrome = ResolveBase(
                item.IsDirectory,
                item.ChildrenMetaKnown,
                item.CloudMetaKnown,
                item.BytePlan);
            document.Items[key] = item with { Chrome = baseChrome };
        }

        // Deepest paths first so parents see rolled children.
        foreach (var path in document.Items.Keys
                     .Where(p => document.Items[p].IsDirectory)
                     .OrderByDescending(p => p.Length))
        {
            var parent = document.Items[path];
            var kids = document.Items.Values
                .Where(i => IsDirectChild(path, i.FullPath))
                .Select(i => i.Chrome)
                .ToArray();
            var rolled = Rollup(parent.Chrome, kids);
            if (rolled != parent.Chrome)
            {
                document.Items[path] = parent with { Chrome = rolled };
            }
        }
    }

    private static bool IsDirectChild(string parentPath, string childPath)
    {
        if (string.IsNullOrWhiteSpace(childPath)
            || string.Equals(parentPath, childPath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var trimmedParent = parentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var trimmedChild = childPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var childDir = Path.GetDirectoryName(trimmedChild);
        return childDir is not null
               && string.Equals(childDir, trimmedParent, StringComparison.OrdinalIgnoreCase);
    }
}

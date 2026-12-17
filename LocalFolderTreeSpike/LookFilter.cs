namespace LocalFolderTreeSpike;

/// <summary>
/// LCO1 presence projection: Local omits cloud-only; Cloud omits local-only;
/// Combined keeps the full union. Sync-status chrome is Combined-only.
/// </summary>
public static class LookFilter
{
    /// <summary>
    /// Local-present = on disk / local scan (not BytePlan.Add cloud-only rows).
    /// Cloud-present = in cloud inventory (not BytePlan.Remove local-only rows).
    /// Combined = always visible.
    /// </summary>
    public static bool IsVisible(LocalItemRecord item, LookMode mode)
    {
        ArgumentNullException.ThrowIfNull(item);

        return mode switch
        {
            LookMode.Local => IsLocalPresent(item),
            LookMode.Cloud => IsCloudPresent(item),
            _ => true
        };
    }

    public static bool IsLocalPresent(LocalItemRecord item)
    {
        ArgumentNullException.ThrowIfNull(item);

        // Add = cloud-only placeholder (no local bytes).
        return item.BytePlan != BytePlanKind.Add;
    }

    public static bool IsCloudPresent(LocalItemRecord item)
    {
        ArgumentNullException.ThrowIfNull(item);

        // Remove = local-only (cloud missing). Until cloud meta is known, Cloud look stays empty for that row.
        if (!item.CloudMetaKnown)
        {
            return false;
        }

        return item.BytePlan != BytePlanKind.Remove;
    }

    /// <summary>
    /// Combined keeps real sync chrome. Local/Cloud looks do not invent Mapped/Local/Cloud sync statuses.
    /// </summary>
    public static bool ShowsSyncStatusChrome(LookMode mode) => mode == LookMode.Combined;

    public static SpikeChromeKind DisplayChrome(LocalItemRecord item, LookMode mode)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!ShowsSyncStatusChrome(mode))
        {
            return SpikeChromeKind.Incomplete;
        }

        return item.Chrome;
    }

    public static string StatusDisplay(LocalItemRecord item, LookMode mode)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!ShowsSyncStatusChrome(mode))
        {
            return "—";
        }

        return SpikeStatusChrome.Label(item.Chrome);
    }

    public static string BytePlanDisplay(LocalItemRecord item, LookMode mode)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!ShowsSyncStatusChrome(mode))
        {
            return "—";
        }

        return item.BytePlan == BytePlanKind.None ? "—" : item.BytePlan.ToString();
    }
}

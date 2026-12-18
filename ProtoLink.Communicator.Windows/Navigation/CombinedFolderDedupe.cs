namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// FTD2: Combined look paints one row when local and cloud copies are the same folder.
/// Drops QSL1 / CML1 local twins; never collapses two real Cloud same-name siblings.
/// Combined look stays identity over the coalesced set; Local/Cloud filters stay LCO2.
/// </summary>
public static class CombinedFolderDedupe
{
    public static bool IsLocalTwinId(Guid id) =>
        QuickStoreLocalRoot.IsLocalBrowseId(id)
        || Services.CloudInteractiveListing.IsProvisionalLocalId(id);

    /// <summary>
    /// Drop mapped QSL1 twins, then coalesce local-twin + Cloud same-leaf folder rows.
    /// Files and two Cloud Guids that share a leaf stay.
    /// </summary>
    public static IReadOnlyList<T> CoalesceCombinedSiblings<T>(
        IReadOnlyList<T>? rows,
        Func<T, Guid> idOf,
        Func<T, string> nameOf,
        Func<T, bool> isFolderOf,
        Func<Guid, bool>? shouldDropMappedLocalBrowse = null,
        bool coalesceLocalTwinSameLeaf = true)
    {
        if (rows == null || rows.Count == 0)
            return rows ?? Array.Empty<T>();

        var kept = new List<T>(rows.Count);
        foreach (var row in rows)
        {
            var id = idOf(row);
            if (shouldDropMappedLocalBrowse != null && shouldDropMappedLocalBrowse(id))
                continue;
            kept.Add(row);
        }

        if (!coalesceLocalTwinSameLeaf || kept.Count <= 1)
            return kept;

        var cloudLeaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in kept)
        {
            if (!isFolderOf(row))
                continue;
            var id = idOf(row);
            if (id == Guid.Empty || IsLocalTwinId(id))
                continue;
            var leaf = (nameOf(row) ?? "").Trim();
            if (leaf.Length > 0)
                cloudLeaves.Add(leaf);
        }

        if (cloudLeaves.Count == 0)
            return kept;

        var coalesced = new List<T>(kept.Count);
        foreach (var row in kept)
        {
            if (!isFolderOf(row))
            {
                coalesced.Add(row);
                continue;
            }

            var id = idOf(row);
            if (!IsLocalTwinId(id))
            {
                coalesced.Add(row);
                continue;
            }

            var leaf = (nameOf(row) ?? "").Trim();
            if (leaf.Length > 0 && cloudLeaves.Contains(leaf))
                continue;

            coalesced.Add(row);
        }

        return coalesced;
    }

    public static IReadOnlyList<CloudFolderTree.Node> CoalesceCombinedFolderKids(
        IReadOnlyList<CloudFolderTree.Node>? kids,
        Func<Guid, bool>? shouldDropMappedLocalBrowse = null,
        bool coalesceLocalTwinSameLeaf = true) =>
        CoalesceCombinedSiblings(
            kids,
            n => n.Id,
            n => n.Name,
            _ => true,
            shouldDropMappedLocalBrowse,
            coalesceLocalTwinSameLeaf);
}

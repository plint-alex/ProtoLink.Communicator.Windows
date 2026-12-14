using ProtoLink.Communicator.Windows.Core;

namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// Extra CloudRoot discovery when kind-parent + under-user miss the healthy My Cloud
/// (Android AT-FPI1-5 residual after tip 1.2.19: ghost-only kind-parent).
/// </summary>
public static class CloudRootDiscovery
{
    public const int OwnedFolderAnchorMax = 30;

    public static IReadOnlyList<Guid> MappingAnchorIds(IEnumerable<Guid> mappingCloudFolderIds)
    {
        var seen = new HashSet<Guid>();
        var list = new List<Guid>();
        foreach (var id in mappingCloudFolderIds)
        {
            if (id == Guid.Empty || !seen.Add(id)) continue;
            list.Add(id);
        }
        return list;
    }

    public static bool ShouldClimbOwnedFolderAnchors(IReadOnlyList<CloudRootSelection.Candidate> roots)
    {
        if (roots == null || roots.Count == 0) return true;
        return roots.All(r => !CloudRootSelection.IsNonSelfParentedCloudRoot(r.Id, r.MainParentId));
    }

    public static IReadOnlyList<Guid> ClimbSeedIds(
        IEnumerable<Guid> entityIds,
        IReadOnlyDictionary<Guid, Guid?>? mainParentIdByEntityId = null)
    {
        var outIds = new List<Guid>();
        var seen = new HashSet<Guid>();
        foreach (var id in entityIds)
        {
            if (id == Guid.Empty || !seen.Add(id)) continue;
            outIds.Add(id);
            if (mainParentIdByEntityId != null &&
                mainParentIdByEntityId.TryGetValue(id, out var mp) &&
                mp is { } parent &&
                parent != Guid.Empty &&
                seen.Add(parent))
            {
                outIds.Add(parent);
            }
            if (outIds.Count >= OwnedFolderAnchorMax) break;
        }
        return outIds;
    }
}

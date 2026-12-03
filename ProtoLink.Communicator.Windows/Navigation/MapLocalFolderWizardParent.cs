namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// Pure parent pick for E6 create-then-map. Canonical My Cloud (richness) wins over a mutable
/// LastOpen / listed folder under a secondary Drive CloudRoot — Gap #map-local-empty-cloud-no-mapping.
/// </summary>
public static class MapLocalFolderWizardParent
{
    /// <summary>
    /// True when <paramref name="listedFolderId"/>, its optional parent, or breadcrumb trail sits
    /// under a known CloudRoot that is not the canonical My Cloud create parent.
    /// </summary>
    public static bool IsListedUnderNonCanonicalCloudRoot(
        Guid listedFolderId,
        IEnumerable<Guid>? breadcrumbIds,
        Guid canonicalMyCloudRootId,
        IReadOnlySet<Guid>? knownCloudRootIds,
        Guid? listedParentId = null)
    {
        if (canonicalMyCloudRootId == Guid.Empty)
            return false;
        if (knownCloudRootIds == null || knownCloudRootIds.Count == 0)
            return false;

        if (knownCloudRootIds.Contains(listedFolderId) && listedFolderId != canonicalMyCloudRootId)
            return true;

        if (listedParentId is { } parent
            && parent != Guid.Empty
            && knownCloudRootIds.Contains(parent)
            && parent != canonicalMyCloudRootId)
            return true;

        if (breadcrumbIds == null)
            return false;

        foreach (var id in breadcrumbIds)
        {
            if (id == Guid.Empty) continue;
            if (knownCloudRootIds.Contains(id) && id != canonicalMyCloudRootId)
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when UI / fetch already proves listed sits on canonical My Cloud (keep writable listed).
    /// </summary>
    public static bool HasCanonicalMyCloudEvidence(
        Guid listedFolderId,
        IEnumerable<Guid>? breadcrumbIds,
        Guid canonicalMyCloudRootId,
        Guid? listedParentId = null)
    {
        if (canonicalMyCloudRootId == Guid.Empty)
            return false;
        if (listedFolderId == canonicalMyCloudRootId)
            return true;
        if (listedParentId is { } parent
            && parent != Guid.Empty
            && parent == canonicalMyCloudRootId)
            return true;
        if (breadcrumbIds == null)
            return false;
        foreach (var id in breadcrumbIds)
        {
            if (id == canonicalMyCloudRootId)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Prefer Api / cache MainParentId over sparse or lied UI ParentId for lineage checks.
    /// </summary>
    public static Guid? PreferFetchedListedParent(Guid? uiListedParentId, Guid? fetchedMainParentId)
    {
        if (fetchedMainParentId is { } fetched
            && fetched != Guid.Empty)
            return fetched;
        if (uiListedParentId is { } ui && ui != Guid.Empty)
            return ui;
        return null;
    }

    /// <summary>
    /// Wizard lineage after MainParentId fetch: verified parent wins; fetch miss drops UI parent/crumbs
    /// so offline LastOpen paint under My Cloud cannot keep a Drive-child as create parent
    /// (tip 1.1.21 live AT-MAP-2 residual).
    /// </summary>
    public static (Guid? ListedParentId, IEnumerable<Guid>? BreadcrumbIds) PreferVerifiedLineage(
        Guid? uiListedParentId,
        IEnumerable<Guid>? uiBreadcrumbIds,
        Guid? fetchedMainParentId)
    {
        if (fetchedMainParentId is { } fetched && fetched != Guid.Empty)
            return (fetched, uiBreadcrumbIds);
        return (null, null);
    }

    /// <summary>
    /// Parent folder id for wizard create-new / candidate listing.
    /// Hub, mapped tree, CloudRoot listing, or Drive/non-canonical lineage → canonical My Cloud.
    /// Mutable listed under proven My Cloud lineage stays listed (current writable parent).
    /// Ambiguous / sparse LastOpen (any known-root count, including lied UI cleared after fetch miss)
    /// → My Cloud (do not nest under LastOpen).
    /// Explicit Location picker (future) can bypass by not calling this with listed under Drive.
    /// </summary>
    public static Guid Resolve(
        Guid myCloudRootId,
        Guid? listedFolderId,
        bool canMutateListedFolder,
        bool isCloudHubListing,
        bool isInsideMappedTree,
        bool listedIsForbiddenCloudRoot,
        IEnumerable<Guid>? breadcrumbIds,
        IReadOnlySet<Guid>? knownCloudRootIds,
        Guid? listedParentId = null)
    {
        if (isCloudHubListing
            || isInsideMappedTree
            || listedIsForbiddenCloudRoot)
            return myCloudRootId;

        if (canMutateListedFolder && listedFolderId is { } listed && listed != Guid.Empty)
        {
            if (IsListedUnderNonCanonicalCloudRoot(
                    listed, breadcrumbIds, myCloudRootId, knownCloudRootIds, listedParentId))
                return myCloudRootId;

            if (HasCanonicalMyCloudEvidence(listed, breadcrumbIds, myCloudRootId, listedParentId))
                return listed;

            // No proven My Cloud lineage — richness My Cloud (never ambiguous LastOpen).
            return myCloudRootId;
        }

        return myCloudRootId;
    }
}

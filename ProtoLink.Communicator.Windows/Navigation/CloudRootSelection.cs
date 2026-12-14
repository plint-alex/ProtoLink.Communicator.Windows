using System.IO;
using ProtoLink.Communicator.Windows.Core;

namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// Pure helpers for multi-CloudRoot accounts: pick a healthy My Cloud root, refuse mapping onto CloudRoot,
/// and recover LastOpen / listing failures away from a bloated alternate root (Drive-style duplicate).
/// </summary>
public static class CloudRootSelection
{
    /// <param name="MainParentId">
    /// Api MainParentId when known. User-owned private roots have MainParentId = owning user;
    /// Drive-style duplicates often self-parent (MainParentId = Id) — wizard create prefers non-self.
    /// </param>
    public readonly record struct Candidate(Guid Id, DateTime CreationTime, Guid? MainParentId = null);

    /// <summary>
    /// True when <paramref name="mainParentId"/> names a real parent other than the root itself
    /// (canonical My Cloud under the user — not a self-parented Drive/ghost twin).
    /// </summary>
    public static bool IsNonSelfParentedCloudRoot(Guid rootId, Guid? mainParentId) =>
        mainParentId is { } mp && mp != Guid.Empty && mp != rootId;

    /// <summary>
    /// Prefer a CloudRoot that is not a sync-mapping target; then earliest <see cref="Candidate.CreationTime"/>;
    /// then Id. When <paramref name="preferredId"/> is among the preferred pool, keep it
    /// (LastOpen / prior My Cloud — required when mappings are empty so earliest CreationTime does not
    /// crown a bloated Drive-style root).
    /// </summary>
    public static Guid? PickCanonical(
        IReadOnlyList<Candidate> roots,
        IReadOnlySet<Guid>? mappedCloudFolderIds = null,
        Guid? preferredId = null)
    {
        if (roots == null || roots.Count == 0) return null;
        mappedCloudFolderIds ??= new HashSet<Guid>();

        var nonMapped = roots.Where(r => !mappedCloudFolderIds.Contains(r.Id)).ToList();
        var pool = nonMapped.Count > 0 ? nonMapped : roots;

        if (preferredId is { } pref && pref != Guid.Empty && pool.Any(c => c.Id == pref))
            return pref;

        return pool
            .OrderBy(c => c.CreationTime)
            .ThenBy(c => c.Id)
            .First()
            .Id;
    }

    /// <summary>Ready/Soft Ready heal treats this many folder kids as sparse (AT-FPI1-5 twin).</summary>
    public const int SparseCloudRootChildMax = 3;

    /// <summary>
    /// Same pool as <see cref="PickCanonical"/>, but empty/sparse preferred/LastOpen loses to a
    /// strictly richer CloudRoot (folder-child counts). Android Soft Ready / AT-FPI1-5 cousin.
    /// Incomplete probes (sibling omitted from the count map) must not treat missing as 0 and
    /// keep a sparse LastOpen — Android tip 1.2.16 residual after heal tip.
    /// </summary>
    public static Guid? PickCanonicalPreferringRichness(
        IReadOnlyList<Candidate> roots,
        IReadOnlySet<Guid>? mappedCloudFolderIds = null,
        Guid? preferredId = null,
        IReadOnlyDictionary<Guid, int>? folderChildCountByRemoteId = null)
    {
        if (roots == null || roots.Count == 0) return null;
        mappedCloudFolderIds ??= new HashSet<Guid>();
        folderChildCountByRemoteId ??= new Dictionary<Guid, int>();

        var nonMapped = roots.Where(r => !mappedCloudFolderIds.Contains(r.Id)).ToList();
        var pool = nonMapped.Count > 0 ? nonMapped : roots.ToList();

        bool HasMeasured(Guid id) => folderChildCountByRemoteId.ContainsKey(id);
        int CountOf(Guid id) =>
            folderChildCountByRemoteId.TryGetValue(id, out var n) ? Math.Max(0, n) : 0;
        var hasCounts = folderChildCountByRemoteId.Count > 0;
        var countsComplete = hasCounts && pool.All(c => HasMeasured(c.Id));

        Guid PreferNonSelfThenEarliest(Guid? retainPreferred)
        {
            var owned = pool.Where(c => IsNonSelfParentedCloudRoot(c.Id, c.MainParentId)).ToList();
            var use = owned.Count > 0 ? owned : pool;
            if (retainPreferred is { } rp &&
                rp != Guid.Empty &&
                use.Any(c => c.Id == rp) &&
                (owned.Count == 0 || IsNonSelfParentedCloudRoot(rp, use.First(c => c.Id == rp).MainParentId)))
            {
                return rp;
            }

            return use.OrderBy(c => c.CreationTime).ThenBy(c => c.Id).First().Id;
        }

        if (preferredId is { } pref && pref != Guid.Empty && pool.Any(c => c.Id == pref))
        {
            if (!countsComplete)
            {
                var prefCount = CountOf(pref);
                var dropSparsePreferred = !hasCounts || prefCount <= SparseCloudRootChildMax;
                return PreferNonSelfThenEarliest(dropSparsePreferred ? null : pref);
            }

            var prefCountComplete = CountOf(pref);
            var richer = pool
                .Select(c => (c.Id, Count: CountOf(c.Id)))
                .Where(x => x.Id != pref && x.Count > prefCountComplete)
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Id)
                .FirstOrDefault();
            // Empty or sparse LastOpen loses to a strictly richer sibling (AT-FPI1-5 parity).
            if (richer.Id != Guid.Empty)
                return richer.Id;
            if (prefCountComplete > 0)
                return pref;
            return PreferNonSelfThenEarliest(pref);
        }

        if (!countsComplete)
            return PreferNonSelfThenEarliest(null);

        return pool
            .OrderByDescending(c => CountOf(c.Id))
            .ThenByDescending(c => IsNonSelfParentedCloudRoot(c.Id, c.MainParentId))
            .ThenBy(c => c.CreationTime)
            .ThenBy(c => c.Id)
            .First()
            .Id;
    }

    /// <summary>
    /// Preferred My Cloud id: LastOpen when it is itself a known CloudRoot (ops/healthy root),
    /// else the current in-memory My Cloud id when still under the user.
    /// </summary>
    public static Guid? ResolvePreferredCloudRootId(
        IReadOnlySet<Guid>? knownCloudRootIds,
        Guid? lastOpenCloudEntityId,
        Guid currentMyCloudRootId)
    {
        if (knownCloudRootIds == null || knownCloudRootIds.Count == 0)
            return null;
        if (lastOpenCloudEntityId is { } lo && lo != Guid.Empty && knownCloudRootIds.Contains(lo))
            return lo;
        if (currentMyCloudRootId != Guid.Empty && knownCloudRootIds.Contains(currentMyCloudRootId))
            return currentMyCloudRootId;
        return null;
    }

    /// <summary>
    /// EnsureWizardCloudRootAsync may skip Api only after a prior Api root discovery this session.
    /// Offline LastOpen Soft Ready can crown a nested Drive-child as the sole "known root"
    /// (tip 1.1.22 live AT-MAP-2: edbcd1ad…) — that must not fast-path past richness heal.
    /// </summary>
    public static bool CanUseWizardCloudRootFastPath(
        Guid myCloudRootId,
        int knownCloudRootCount,
        bool knownContainsMyCloud,
        bool myCloudIsMapped,
        bool cloudRootsProvenFromApi)
    {
        if (!cloudRootsProvenFromApi)
            return false;
        return myCloudRootId != Guid.Empty
            && knownCloudRootCount == 1
            && knownContainsMyCloud
            && !myCloudIsMapped;
    }

    /// <summary>
    /// Parent CloudRoot for E6 create-then-map. Does <strong>not</strong> use LastOpen.
    /// When any candidate is non-self-parented (MainParentId set and ≠ Id — live My Cloud
    /// <c>8aec679c…</c> under the user), restrict to that pool so self-parented Drive/ghost twins
    /// cannot win on earliest CreationTime or sparse kid counts (tip 1.1.25 live AT-MAP-2:
    /// Drive <c>3e5a2d6e…</c> CreationTime Feb-2026 + kids=2 beat empty My Cloud Sep-2026 while
    /// units invented the opposite times). Then richness, then earliest. <paramref name="retainedCanonicalId"/>
    /// is ignored when ownership evidence exists (LastOpen resolve must not keep Drive).
    /// </summary>
    public static Guid? PickWizardCreateParentRoot(
        IReadOnlyList<Candidate> roots,
        IReadOnlySet<Guid>? mappedCloudFolderIds = null,
        IReadOnlyDictionary<Guid, int>? folderChildCountByRemoteId = null,
        Guid? retainedCanonicalId = null)
    {
        if (roots == null || roots.Count == 0) return null;
        mappedCloudFolderIds ??= new HashSet<Guid>();
        folderChildCountByRemoteId ??= new Dictionary<Guid, int>();
        var nonMapped = roots.Where(r => !mappedCloudFolderIds.Contains(r.Id)).ToList();
        var pool = nonMapped.Count > 0 ? nonMapped : roots.ToList();

        var owned = pool
            .Where(c => IsNonSelfParentedCloudRoot(c.Id, c.MainParentId))
            .ToList();
        if (owned.Count > 0)
            pool = owned;

        int CountOf(Guid id) =>
            folderChildCountByRemoteId.TryGetValue(id, out var n) ? Math.Max(0, n) : 0;

        // Ownership pool already dropped Drive/ghosts — ignore retained LastOpen crown.
        if (owned.Count > 0)
        {
            return pool
                .OrderByDescending(c => CountOf(c.Id))
                .ThenBy(c => c.CreationTime)
                .ThenBy(c => c.Id)
                .First()
                .Id;
        }

        // Legacy: no MainParentId on candidates — keep earliest-sticky heal for Drive-retained.
        bool HasMeasuredCount(Guid id) => folderChildCountByRemoteId.ContainsKey(id);
        var earliest = pool.OrderBy(c => c.CreationTime).ThenBy(c => c.Id).First().Id;
        var retained = retainedCanonicalId is { } prior
            && prior != Guid.Empty
            && pool.Any(c => c.Id == prior)
            ? prior
            : earliest;

        if (retained == earliest)
            return earliest;
        if (!HasMeasuredCount(earliest))
            return earliest;
        var earliestCount = CountOf(earliest);
        if (earliestCount == 0)
            return earliest;
        if (HasMeasuredCount(retained) && CountOf(retained) > earliestCount)
            return retained;
        return earliest;
    }

    /// <summary>E6 / notes-and-cloud-sync: map targets a CloudFolder under My Cloud — never a CloudRoot entity.</summary>
    public static bool IsCloudRootCode(string? cloudEntityCode) =>
        string.Equals(cloudEntityCode, CloudEntityCodes.CloudRoot, StringComparison.Ordinal);

    /// <summary>True when <paramref name="cloudFolderId"/> is any known user CloudRoot.</summary>
    public static bool IsKnownCloudRoot(Guid cloudFolderId, IReadOnlySet<Guid>? knownCloudRootIds) =>
        knownCloudRootIds != null && knownCloudRootIds.Contains(cloudFolderId);

    /// <summary>
    /// Refuse Map onto a CloudRoot (by code or known id). Mapping NotesRoot onto a second/bloated CloudRoot
    /// starves interactive GetEntities and surfaces “Waiting for network…”.
    /// </summary>
    public static bool ShouldRefuseMapping(
        string? cloudEntityCode,
        Guid cloudFolderId,
        IReadOnlySet<Guid>? knownCloudRootIds = null) =>
        IsCloudRootCode(cloudEntityCode) || IsKnownCloudRoot(cloudFolderId, knownCloudRootIds);

    /// <summary>
    /// Cold-start LastOpen: do not restore onto a non-canonical CloudRoot when the account has duplicates.
    /// Code=name roots: pass <paramref name="entityIsKnownCloudRoot"/> when Code is no longer CloudRoot.
    /// </summary>
    public static bool ShouldSkipLastOpenCloudRoot(
        string? entityCode,
        Guid entityId,
        Guid? canonicalCloudRootId,
        int cloudRootCountUnderUser,
        bool entityIsKnownCloudRoot = false) =>
        cloudRootCountUnderUser > 1
        && (IsCloudRootCode(entityCode) || entityIsKnownCloudRoot)
        && canonicalCloudRootId is { } c
        && c != Guid.Empty
        && entityId != c;

    /// <summary>
    /// After a listing timeout/failure on a CloudRoot row, fall back to the Cloud hub so the banner can clear.
    /// </summary>
    public static bool ShouldFallbackToHubAfterListingFailure(
        Guid listedFolderId,
        IReadOnlySet<Guid>? knownCloudRootIds) =>
        IsKnownCloudRoot(listedFolderId, knownCloudRootIds);

    /// <summary>True when localPath equals NotesRoot after full-path normalize.</summary>
    public static bool IsNotesRootPath(string? localPath, string? notesRootPath)
    {
        if (string.IsNullOrWhiteSpace(localPath) || string.IsNullOrWhiteSpace(notesRootPath))
            return false;
        try
        {
            var a = Path.GetFullPath(localPath.Trim())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var b = Path.GetFullPath(notesRootPath.Trim())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when localPath equals any configured Notes root (E11 multi-root).</summary>
    public static bool IsNotesRootPath(string? localPath, IEnumerable<string?>? notesRootPaths)
    {
        if (notesRootPaths == null) return false;
        foreach (var root in notesRootPaths)
        {
            if (IsNotesRootPath(localPath, root))
                return true;
        }

        return false;
    }
}

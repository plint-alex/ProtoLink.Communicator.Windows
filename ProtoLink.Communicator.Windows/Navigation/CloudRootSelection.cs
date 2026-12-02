using System.IO;
using ProtoLink.Communicator.Windows.Core;

namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// Pure helpers for multi-CloudRoot accounts: pick a healthy My Cloud root, refuse mapping onto CloudRoot,
/// and recover LastOpen / listing failures away from a bloated alternate root (Drive-style duplicate).
/// </summary>
public static class CloudRootSelection
{
    public readonly record struct Candidate(Guid Id, DateTime CreationTime);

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

    /// <summary>
    /// Same pool as <see cref="PickCanonical"/>, but empty preferred/LastOpen loses to a richer
    /// CloudRoot (folder-child counts). Android Soft Ready empty-listing cousin.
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

        int CountOf(Guid id) =>
            folderChildCountByRemoteId.TryGetValue(id, out var n) ? Math.Max(0, n) : 0;

        if (preferredId is { } pref && pref != Guid.Empty && pool.Any(c => c.Id == pref))
        {
            var prefCount = CountOf(pref);
            var richer = pool
                .Select(c => (c.Id, Count: CountOf(c.Id)))
                .Where(x => x.Id != pref && x.Count > prefCount)
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Id)
                .FirstOrDefault();
            if (prefCount > 0 || richer.Id == Guid.Empty)
                return pref;
            return richer.Id;
        }

        return pool
            .OrderByDescending(c => CountOf(c.Id))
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
    /// Parent CloudRoot for E6 create-then-map: among non-mapped roots prefer the
    /// <em>earliest</em> CreationTime (canonical My Cloud / E9f / WCWP1). Does <strong>not</strong>
    /// use LastOpen. When <paramref name="retainedCanonicalId"/> is empty / not in the Api pool
    /// (Soft Ready no-crown), seed earliest. When retained is a non-earliest twin (online LastOpen
    /// resolve crowned Drive — tip 1.1.23–1.1.24 live AT-MAP-2 → mainParentId=3e5a2d6e…), heal to
    /// earliest unless that twin is strictly richer <em>and</em> earliest itself has measured
    /// content (sparse Drive LastOpen kid must not beat empty/hung My Cloud).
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

        bool HasMeasuredCount(Guid id) => folderChildCountByRemoteId.ContainsKey(id);
        int CountOf(Guid id) =>
            folderChildCountByRemoteId.TryGetValue(id, out var n) ? Math.Max(0, n) : 0;

        var earliest = pool.OrderBy(c => c.CreationTime).ThenBy(c => c.Id).First().Id;
        // Soft Ready no-crown / nested LastOpen child: prior may be Empty or not in Api pool.
        var retained = retainedCanonicalId is { } prior
            && prior != Guid.Empty
            && pool.Any(c => c.Id == prior)
            ? prior
            : earliest;

        // Earliest canonical is sticky for wizard create-parent (never crown newer sparse Drive).
        if (retained == earliest)
            return earliest;

        // Non-earliest retained (Drive crowned by LastOpen resolve): heal to earliest unless
        // retained clearly dominates a non-empty measured earliest. Failed My Cloud listings omit
        // the key — treat that as keep earliest (do not write fake 0).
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

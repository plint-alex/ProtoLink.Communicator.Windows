using System.IO;

namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>Pure helpers for Communicator Cloud/Photos persistent folder tree (AT-PC1 / AT-PC8 / E9b).</summary>
public static class CloudFolderTree
{
    public const int DefaultMaxFolders = 200;
    public const int DefaultMaxDepth = 12;

    /// <summary>
    /// CTS1: temporary depth-0 row under E9g My Cloud when Soft Ready / disk / mappings
    /// have not yet painted real folder kids (explicit Loading chrome — never silent blank).
    /// </summary>
    public static readonly Guid StartupLoadingPlaceholderId =
        Guid.Parse("00000000-0000-4000-8000-00000000c751");

    public static bool IsStartupLoadingPlaceholder(Guid id) =>
        id == StartupLoadingPlaceholderId;

    public sealed record Node(Guid Id, string Name);

    public sealed record FlatRow(Guid Id, string Name, int Depth, bool Selected);

    /// <summary>Visible tree row with expand state (E9b / AT-CE9…CE11).</summary>
    public sealed record VisibleRow(
        Guid Id,
        string Name,
        int Depth,
        bool Selected,
        bool IsExpanded,
        bool CanExpand,
        bool IsLoading);

    public static bool IsFolderTreeCode(string? code) =>
        Core.CloudEntityClassify.IsFolder(typeEntityId: null, code);

    /// <summary>Folder-tree row when TypeEntityId and/or legacy Code is available.</summary>
    public static bool IsFolderTreeEntity(Guid? typeEntityId, string? code) =>
        Core.CloudEntityClassify.IsFolder(typeEntityId, code);

    /// <summary>
    /// Tree root from breadcrumb: prefer CloudRoot id when present; else first non-virtual crumb;
    /// when <paramref name="photosLibraryId"/> is on the trail, prefer that (Photos chrome).
    /// </summary>
    public static Guid? PickTreeRootId(
        IReadOnlyList<(Guid Id, string? Code)> crumbs,
        Guid? photosLibraryId,
        Func<Guid, bool> isVirtual)
    {
        if (crumbs == null || crumbs.Count == 0) return null;

        if (photosLibraryId is { } lib && lib != Guid.Empty)
        {
            foreach (var c in crumbs)
            {
                if (c.Id == lib) return lib;
            }
        }

        foreach (var c in crumbs)
        {
            if (isVirtual(c.Id)) continue;
            if (string.Equals(c.Code, Core.CloudEntityCodes.CloudRoot, StringComparison.Ordinal))
                return c.Id;
        }

        foreach (var c in crumbs)
        {
            if (!isVirtual(c.Id)) return c.Id;
        }

        return null;
    }

    /// <summary>
    /// E9g durable Folders root: when canonical My Cloud is known and the trail is not Photos
    /// chrome, keep the tree rooted at My Cloud so LastOpen nested/provisional folders cannot
    /// flip <see cref="OmitBrowseParentWrapper"/> false via a drifted pick or a crumb that
    /// omitted My Cloud. Android <c>resolveFoldersTreeRootId</c> parity.
    /// </summary>
    public static Guid? ResolveFoldersTreeRootId(
        IReadOnlyList<(Guid Id, string? Code)> crumbs,
        Guid? photosLibraryId,
        Guid myCloudRootId,
        Func<Guid, bool> isVirtual)
    {
        var onPhotos = photosLibraryId is { } lib && lib != Guid.Empty
            && crumbs != null
            && crumbs.Any(c => c.Id == lib);
        if (myCloudRootId != Guid.Empty && !onPhotos)
            return myCloudRootId;

        return PickTreeRootId(crumbs ?? Array.Empty<(Guid, string?)>(), photosLibraryId, isVirtual);
    }

    /// <summary>
    /// Listing-catch first paint: prefer breadcrumb tree root; else My Cloud root; else listed folder.
    /// Used when GetEntities soft-fails before <c>RefreshFolderTreeAsync</c> can run.
    /// </summary>
    public static Guid? ResolveListingSoftFailStubRootId(
        IReadOnlyList<(Guid Id, string? Code)> crumbs,
        Guid? photosLibraryId,
        Guid? listedFolderId,
        Guid myCloudRootId,
        Func<Guid, bool> isVirtual)
    {
        // FTD2: nested/provisional LastOpen must keep My Cloud as Folders root so empty kids
        // cannot hide hub mapped roots (omit-wrapper + zero kids → ShowFolderTree=false).
        var pinned = ResolveFoldersTreeRootId(
            crumbs ?? Array.Empty<(Guid, string?)>(),
            photosLibraryId,
            myCloudRootId,
            isVirtual);
        if (pinned is { } pinnedRoot && pinnedRoot != Guid.Empty)
            return pinnedRoot;

        if (myCloudRootId != Guid.Empty
            && (listedFolderId is null || !isVirtual(listedFolderId.Value)))
            return myCloudRootId;

        if (listedFolderId is { } listed && listed != Guid.Empty && !isVirtual(listed))
            return listed;

        return null;
    }

    /// <summary>Highlight id: file mode uses containing folder; folder uses open entity.</summary>
    public static Guid? SelectedFolderId(bool isFileOpen, Guid? openEntityId, Guid? parentFolderId) =>
        isFileOpen ? parentFolderId : openEntityId;

    /// <summary>
    /// FVS1: breadcrumb ids that must be expanded so <paramref name="selectedFolderId"/> becomes
    /// visible under <see cref="ProjectVisible"/>. Stops at the selected id (does not expand it).
    /// Soft: empty / missing selected → empty; does not invent siblings.
    /// </summary>
    public static IReadOnlyList<Guid> AncestorIdsToExpandForReveal(
        IReadOnlyList<Guid> breadcrumbTrail,
        Guid selectedFolderId)
    {
        if (breadcrumbTrail == null || breadcrumbTrail.Count == 0 || selectedFolderId == Guid.Empty)
            return Array.Empty<Guid>();

        var result = new List<Guid>();
        foreach (var id in breadcrumbTrail)
        {
            if (id == Guid.Empty) continue;
            if (id == selectedFolderId) break;
            result.Add(id);
        }

        return result;
    }

    /// <summary>
    /// FVS1: walk the children map upward from <paramref name="selectedFolderId"/> to collect
    /// parent ids that must be expanded for ProjectVisible reveal (stop at root / missing parent).
    /// </summary>
    public static IReadOnlyList<Guid> CollectAncestorIdsFromChildrenMap(
        IReadOnlyDictionary<Guid, IReadOnlyList<Node>> childrenByParent,
        Guid selectedFolderId,
        Guid? stopAtRootId = null)
    {
        if (childrenByParent == null || selectedFolderId == Guid.Empty)
            return Array.Empty<Guid>();

        var parentOf = new Dictionary<Guid, Guid>();
        foreach (var (parent, kids) in childrenByParent)
        {
            if (kids == null) continue;
            foreach (var kid in kids)
            {
                if (kid.Id == Guid.Empty || kid.Id == parent) continue;
                // First parent wins (stable); do not overwrite with later twins.
                parentOf.TryAdd(kid.Id, parent);
            }
        }

        var result = new List<Guid>();
        var seen = new HashSet<Guid>();
        var current = selectedFolderId;
        while (parentOf.TryGetValue(current, out var parent)
               && parent != Guid.Empty
               && seen.Add(parent))
        {
            result.Add(parent);
            if (stopAtRootId is { } stop && stop != Guid.Empty && parent == stop)
                break;
            current = parent;
        }

        return result;
    }

    /// <summary>
    /// FVS1 offline: union breadcrumb + children-map ancestors into an expand set so a nested
    /// selected folder becomes visible (parent expanded + child selected after ProjectVisible).
    /// </summary>
    public static HashSet<Guid> ExpandSetForSelectedReveal(
        IReadOnlyList<Guid>? breadcrumbTrail,
        IReadOnlyDictionary<Guid, IReadOnlyList<Node>>? childrenByParent,
        Guid selectedFolderId,
        Guid? treeRootId = null)
    {
        var set = new HashSet<Guid>();
        if (selectedFolderId == Guid.Empty)
            return set;

        if (breadcrumbTrail != null)
        {
            foreach (var id in AncestorIdsToExpandForReveal(breadcrumbTrail, selectedFolderId))
                set.Add(id);
        }

        if (childrenByParent != null)
        {
            foreach (var id in CollectAncestorIdsFromChildrenMap(
                         childrenByParent, selectedFolderId, treeRootId))
                set.Add(id);
        }

        if (treeRootId is { } root && root != Guid.Empty)
            set.Add(root);
        return set;
    }

    /// <summary>
    /// Full DFS flatten (legacy / tests). Prefer <see cref="ProjectVisible"/> for E9b UI.
    /// </summary>
    public static IReadOnlyList<FlatRow> Flatten(
        Node? root,
        IReadOnlyDictionary<Guid, IReadOnlyList<Node>> childrenByParent,
        Guid? selectedId,
        int maxDepth = DefaultMaxDepth)
    {
        if (root == null || root.Id == Guid.Empty) return Array.Empty<FlatRow>();
        var outRows = new List<FlatRow>();
        Walk(root.Id, root.Name, 0);
        return outRows;

        void Walk(Guid id, string name, int depth)
        {
            if (depth > maxDepth) return;
            outRows.Add(new FlatRow(id, name, depth, selectedId is { } s && s == id));
            if (depth >= maxDepth) return;
            if (!childrenByParent.TryGetValue(id, out var kids) || kids == null) return;
            foreach (var k in kids)
                Walk(k.Id, k.Name, depth + 1);
        }
    }

    /// <summary>
    /// Project only expanded paths. FNE1: chevron only when folder-kids are known non-empty;
    /// known-empty (dict stamp or loaded) is a leaf. FNU1: completely unknown unloaded is
    /// pessimistic (no lasting ▸ / CanExpand=false) until kids are known.
    /// </summary>
    public static IReadOnlyList<VisibleRow> ProjectVisible(
        Node? root,
        IReadOnlyDictionary<Guid, IReadOnlyList<Node>> childrenByParent,
        IReadOnlySet<Guid> expandedIds,
        IReadOnlySet<Guid> loadedParentIds,
        Guid? selectedId,
        IReadOnlySet<Guid>? loadingIds = null,
        int maxDepth = DefaultMaxDepth)
    {
        if (root == null || root.Id == Guid.Empty) return Array.Empty<VisibleRow>();
        expandedIds ??= new HashSet<Guid>();
        loadedParentIds ??= new HashSet<Guid>();
        loadingIds ??= new HashSet<Guid>();
        var outRows = new List<VisibleRow>();
        Walk(root.Id, root.Name, 0);
        return outRows;

        void Walk(Guid id, string name, int depth)
        {
            if (depth > maxDepth) return;
            var loaded = loadedParentIds.Contains(id);
            IReadOnlyList<Node>? kids = null;
            var hasKids = false;
            var kidsKnown = false;
            if (childrenByParent.TryGetValue(id, out var listed) && listed != null)
            {
                kids = listed;
                hasKids = listed.Count > 0;
                kidsKnown = true;
            }

            // FNE1 leaf honesty + FNU1: lasting ▸ only for known ≥1 child folders; unknown → false.
            var canExpand = (kidsKnown || loaded) ? hasKids : false;
            var isExpanded = canExpand && expandedIds.Contains(id);
            var isLoading = loadingIds.Contains(id);
            outRows.Add(new VisibleRow(
                id,
                name,
                depth,
                selectedId is { } s && s == id,
                isExpanded,
                canExpand,
                isLoading));

            if (!isExpanded || depth >= maxDepth || kids == null) return;
            foreach (var k in kids)
                Walk(k.Id, k.Name, depth + 1);
        }
    }

    /// <summary>
    /// E9g: omit browse-parent wrapper row; project its immediate folder children as sequential
    /// depth-0 stacked trees (Notes E11a feel). Empty / unloaded children → no rows (no lone stub).
    /// Skips self-child / browse-parent echo so a CloudRoot cannot paint as its own stacked root.
    /// </summary>
    public static IReadOnlyList<VisibleRow> ProjectVisibleStackedChildren(
        Guid browseParentId,
        IReadOnlyDictionary<Guid, IReadOnlyList<Node>> childrenByParent,
        IReadOnlySet<Guid> expandedIds,
        IReadOnlySet<Guid> loadedParentIds,
        Guid? selectedId,
        IReadOnlySet<Guid>? loadingIds = null,
        int maxDepth = DefaultMaxDepth)
    {
        if (browseParentId == Guid.Empty) return Array.Empty<VisibleRow>();
        if (childrenByParent == null
            || !childrenByParent.TryGetValue(browseParentId, out var stackedRoots)
            || stackedRoots == null
            || stackedRoots.Count == 0)
            return Array.Empty<VisibleRow>();

        var outRows = new List<VisibleRow>();
        foreach (var stacked in stackedRoots)
        {
            // Never paint the browse parent as a stacked root (self-child / API echo).
            if (stacked.Id == Guid.Empty || stacked.Id == browseParentId) continue;
            outRows.AddRange(ProjectVisible(
                stacked,
                childrenByParent,
                expandedIds,
                loadedParentIds,
                selectedId,
                loadingIds,
                maxDepth));
        }

        return outRows;
    }

    /// <summary>
    /// E9g Drive-twin orphan paint: union folder kids from twin/non-canonical CloudRoots into the
    /// canonical browse-parent stacked list so mapped folders ER+MP under a self-rooted Drive
    /// remain depth-0 roots. Skips empty ids, browse parent, known CloudRoot ids, and duplicates.
    /// Does not invent Delete — paint-only merge (heal stays Prefer Api / BE MainParent↔ER).
    /// </summary>
    public static IReadOnlyList<Node> MergeStackedFolderRoots(
        IReadOnlyList<Node>? canonicalKids,
        IEnumerable<Node>? twinOrphanKids,
        Guid browseParentId,
        IReadOnlySet<Guid>? knownCloudRootIds = null)
    {
        var merged = new List<Node>();
        var seen = new HashSet<Guid>();

        void TryAdd(Node n)
        {
            if (n.Id == Guid.Empty || n.Id == browseParentId) return;
            if (knownCloudRootIds != null && knownCloudRootIds.Contains(n.Id)) return;
            if (!seen.Add(n.Id)) return;
            merged.Add(n);
        }

        if (canonicalKids != null)
        {
            foreach (var n in canonicalKids)
                TryAdd(n);
        }

        if (twinOrphanKids != null)
        {
            foreach (var n in twinOrphanKids)
                TryAdd(n);
        }

        return merged
            .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Id)
            .ToList();
    }

    /// <summary>
    /// Twin CloudRoot ids whose folder children should be merged into the E9g My Cloud stack
    /// (every known root except the canonical browse parent).
    /// </summary>
    public static IReadOnlyList<Guid> TwinCloudRootIdsForStackedMerge(
        Guid browseParentId,
        IReadOnlySet<Guid>? knownCloudRootIds)
    {
        if (browseParentId == Guid.Empty
            || knownCloudRootIds == null
            || knownCloudRootIds.Count == 0)
            return Array.Empty<Guid>();

        return knownCloudRootIds
            .Where(id => id != Guid.Empty && id != browseParentId)
            .OrderBy(id => id)
            .ToList();
    }

    /// <summary>
    /// E9g / CFL1: Folders left panel omits the My Cloud / CloudRoot wrapper when it is the tree root.
    /// Matches Android: id match, CloudRoot code, known CloudRoot set, or EN/RU My Cloud label
    /// (cold/early paint before canonical <paramref name="myCloudRootId"/> is set — no lone wrapper flash).
    /// </summary>
    public static bool OmitBrowseParentWrapper(
        Guid treeRootId,
        Guid myCloudRootId,
        bool treeRootIsCloudRoot = false,
        IReadOnlyCollection<Guid>? knownCloudRootIds = null,
        string? treeRootName = null)
    {
        if (treeRootId == Guid.Empty) return false;
        // QSR1: synthetic Quick store hub (unsigned / no My Cloud yet).
        if (QuickStoreLocalRoot.IsBrowseHubId(treeRootId)) return true;
        if (myCloudRootId != Guid.Empty && treeRootId == myCloudRootId) return true;
        if (treeRootIsCloudRoot) return true;
        if (knownCloudRootIds != null && knownCloudRootIds.Contains(treeRootId)) return true;
        // CFL1: Soft Ready / listing-disk open labels the browse parent "My Cloud" before ApplyCanonical.
        return IsMyCloudDisplayLabel(treeRootName);
    }

    /// <summary>
    /// QSE1: first paint / new-root expand set — only the browse hub (so kids can load).
    /// Stacked depth-0 roots stay collapsed until the user expands (E9 persist keeps later expands).
    /// </summary>
    public static HashSet<Guid> ExpandSetForCollapsedFirstPaint(Guid treeRootId)
    {
        if (treeRootId == Guid.Empty)
            return new HashSet<Guid>();
        return new HashSet<Guid> { treeRootId };
    }

    /// <summary>EN/RU My Cloud labels used when canonical root id is still unresolved (CBR1/CIT1/CFL1).</summary>
    public static bool IsMyCloudDisplayLabel(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && (name.Equals("My Cloud", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Моё облако", StringComparison.Ordinal));

    /// <summary>
    /// CTS1: folder Nodes for ASAP Folders paint from listing / Soft Ready rows (folders only).
    /// Skips empty ids, virtual entries, and the startup Loading placeholder.
    /// </summary>
    public static IReadOnlyList<Node> BuildFolderNodesFromListingRows(
        IEnumerable<(Guid Id, string Name, bool IsFolder)> rows)
    {
        if (rows == null) return Array.Empty<Node>();
        var nodes = new List<Node>();
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
        {
            if (!row.IsFolder || row.Id == Guid.Empty || IsStartupLoadingPlaceholder(row.Id))
                continue;
            if (!seen.Add(row.Id)) continue;
            var name = string.IsNullOrWhiteSpace(row.Name) ? row.Id.ToString("N")[..8] : row.Name.Trim();
            nodes.Add(new Node(row.Id, name));
        }

        return nodes
            .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Id)
            .ToList();
    }

    /// <summary>True when visible rows are only the CTS1 Loading placeholder (no real folders yet).</summary>
    public static bool IsOnlyStartupLoadingChrome(IEnumerable<Guid> visibleIds)
    {
        if (visibleIds == null) return false;
        var any = false;
        foreach (var id in visibleIds)
        {
            any = true;
            if (!IsStartupLoadingPlaceholder(id))
                return false;
        }

        return any;
    }

    /// <summary>
    /// FTV1 / AT-FTV1-1: empty projection must not wipe already-painted Folders chrome mid Sync /
    /// Soft Ready refresh (wide ShowFolderTree=false ⇒ contents-only + no ←). Lasting folder rows
    /// always retain; Loading-only retains while refresh/busy is still in flight. Genuine E9d
    /// empty collapse only when prior was empty or Loading settled with no kids.
    /// </summary>
    public static bool ShouldRetainPaintedFolderTreeRows(
        IEnumerable<Guid>? priorPaintedIds,
        int newVisibleCount,
        bool refreshOrBusyInFlight)
    {
        if (newVisibleCount > 0 || priorPaintedIds == null)
            return false;

        var any = false;
        var lasting = false;
        foreach (var id in priorPaintedIds)
        {
            any = true;
            if (!IsStartupLoadingPlaceholder(id))
                lasting = true;
        }

        if (!any) return false;
        if (lasting) return true;
        return refreshOrBusyInFlight;
    }

    /// <summary>
    /// QSN1: append extra folder roots (e.g. unmapped NotesRootPaths) onto an ASAP / Soft Ready
    /// seed without duplicates. Does not drop Loading placeholders — caller merges via
    /// <see cref="ApplyFolderTreeSeedNodes"/> / PreferIncoming as needed.
    /// </summary>
    public static IReadOnlyList<Node> MergeAdditionalFolderRoots(
        IReadOnlyList<Node>? baseKids,
        IEnumerable<(Guid Id, string Name)> additional)
    {
        var merged = baseKids?.ToList() ?? new List<Node>();
        var seen = new HashSet<Guid>(merged.Select(n => n.Id));
        if (additional == null)
            return merged;

        foreach (var row in additional)
        {
            if (row.Id == Guid.Empty || IsStartupLoadingPlaceholder(row.Id) || !seen.Add(row.Id))
                continue;
            var name = string.IsNullOrWhiteSpace(row.Name)
                ? row.Id.ToString("N")[..8]
                : row.Name.Trim();
            merged.Add(new Node(row.Id, name));
        }

        return merged;
    }

    /// <summary>
    /// CTF1 / CTS1: Soft Ready / disk / mappings may seed the Folders tree only when chrome is
    /// empty or Loading-only. Re-seeding after real rows already painted injects mapping Soft Ready
    /// orphans (e.g. MyNotesFolder) that Api Refresh then drops — appear→disappear flicker on click.
    /// </summary>
    public static bool ShouldSeedFolderTreeAsap(IEnumerable<Guid>? visibleIds)
    {
        if (visibleIds == null) return true;
        foreach (var id in visibleIds)
        {
            if (!IsStartupLoadingPlaceholder(id))
                return false;
        }

        return true; // empty or Loading-only
    }

    /// <summary>Remove <paramref name="folderId"/> and all known descendants from the expanded set.</summary>
    public static void CollapseBranch(
        Guid folderId,
        IReadOnlyDictionary<Guid, IReadOnlyList<Node>> childrenByParent,
        ISet<Guid> expandedIds)
    {
        if (!expandedIds.Remove(folderId)) return;
        if (!childrenByParent.TryGetValue(folderId, out var kids) || kids == null) return;
        foreach (var k in kids)
            CollapseBranch(k.Id, childrenByParent, expandedIds);
    }

    /// <summary>
    /// Mid-session listing refresh: keep prior expands when the tree root is unchanged (E9 persist).
    /// First paint / new root → QSE1 collapsed-first: only the browse hub (stacked roots stay collapsed).
    /// </summary>
    public static HashSet<Guid> ExpandSetForRefresh(
        Guid? previousRootId,
        Guid newRootId,
        IReadOnlyCollection<Guid>? previousExpanded)
    {
        if (newRootId == Guid.Empty)
            return new HashSet<Guid>();

        if (previousRootId == newRootId && previousExpanded is { Count: > 0 })
        {
            var kept = new HashSet<Guid>(previousExpanded);
            kept.Add(newRootId);
            return kept;
        }

        return ExpandSetForCollapsedFirstPaint(newRootId);
    }

    /// <summary>
    /// Same-root mid-session refresh must keep prior children/names in the cache so
    /// <see cref="ProjectVisible"/> stays populated while Loaded is cleared and Ensure re-fetches.
    /// Clearing children first (1.0.102) made any mid-await Rebuild paint root-only wipe.
    /// </summary>
    public static bool KeepChildrenAcrossRefresh(Guid? previousRootId, Guid newRootId) =>
        previousRootId is { } prev && prev != Guid.Empty && prev == newRootId;

    /// <summary>
    /// CTD1: empty Api/Soft Ready refresh must not wipe last-good <em>real</em> folder kids.
    /// E9g stacked projection of empty kids → zero rows → E9d collapses the Folders panel mid-sync.
    /// Loading-only prior may yield to empty (caller re-paints Loading / Soft Ready, or genuine E9d).
    /// Non-empty incoming always wins (CTF1 Api drop of mapping Soft Ready orphans).
    /// </summary>
    public static IReadOnlyList<Node> PreferIncomingFolderKidsOrKeepPrior(
        IReadOnlyList<Node>? priorKids,
        IReadOnlyList<Node>? incomingKids)
    {
        var incoming = incomingKids ?? Array.Empty<Node>();
        if (incoming.Count > 0)
            return incoming;

        if (priorKids == null || priorKids.Count == 0)
            return incoming;

        foreach (var n in priorKids)
        {
            if (n.Id != Guid.Empty && !IsStartupLoadingPlaceholder(n.Id))
                return priorKids;
        }

        return incoming;
    }

    /// <summary>
    /// MLC1: global folder cap must not blank a mapped under-map expand while disk may still
    /// have kids. Unmapped / non-under-map parents may still early-empty at the cap.
    /// </summary>
    public static bool ShouldBlankExpandForFolderCap(
        int folderCount,
        int maxFolders,
        bool parentUnderMap) =>
        folderCount >= maxFolders && !parentUnderMap;

    /// <summary>
    /// Soft Ready Soft Only FIC1 / nested LastOpen: when Folders tree root is pinned to My Cloud
    /// (FSC1) but Soft Ready listing parent is a SyncMapping leaf (UT1 LastOpen), callers must
    /// still stamp listing folders + disk expand onto that listed parent — seed-only Soft Ready
    /// stamp of SyncMapping roots is not enough for PreferIncoming Mapped Guid ▸ paint.
    /// </summary>
    public static bool ShouldStampSoftReadyListingExpandForNestedLastOpen(
        Guid listedFolderId,
        Guid treeRootId) =>
        listedFolderId != Guid.Empty
        && treeRootId != Guid.Empty
        && listedFolderId != treeRootId;

    /// <summary>
    /// Soft Only Soft Ready live UT1 FIC1 contents-aligned: after under-map Ensure PreferIncoming
    /// (EagerPrefetch) replaces Soft Ready siblings, callers must re-run leaf-dedupe + disk
    /// expand ForceStamp onto Mapped Guids. SoftReadyStamp ForceStamp alone is insufficient when
    /// Ensure later keeps a provisional Expand twin (tester best Expand dY≈56 vs contents Y).
    /// </summary>
    public static bool ShouldRestampSoftReadyExpandAfterUnderMapEnsure(bool parentUnderMap) =>
        parentUnderMap;

    /// <summary>
    /// Soft Only Soft Ready FIC1 Folder· Expand bind (dY≤16): values-light Ensure ResolveRowName
    /// may return CSF1 placeholder / folder-{guid} and overwrite Soft Ready human leaf names.
    /// MergeMappedLocalUnion then fails name-match → LocalOnly provisional twin keeps ▸ while
    /// contents-aligned Mapped Guid Folder· stays leaf (tester BestExpand dY=19). Keep prior
    /// human name when incoming is synthetic/placeholder.
    /// </summary>
    public static string PreferHumanFolderTreeName(
        string? priorName,
        string? incomingName,
        Guid folderId,
        Func<Guid, string?, bool> isSyntheticFolderUiLabel,
        Func<Guid, string?, bool> isUnresolvedFolderPlaceholder)
    {
        var incoming = (incomingName ?? "").Trim();
        var prior = (priorName ?? "").Trim();
        if (folderId == Guid.Empty)
            return incoming.Length > 0 ? incoming : prior;

        var incomingBad = incoming.Length == 0
            || (isSyntheticFolderUiLabel?.Invoke(folderId, incoming) ?? false)
            || (isUnresolvedFolderPlaceholder?.Invoke(folderId, incoming) ?? false);
        if (incomingBad)
        {
            var priorOk = prior.Length > 0
                && !(isSyntheticFolderUiLabel?.Invoke(folderId, prior) ?? false)
                && !(isUnresolvedFolderPlaceholder?.Invoke(folderId, prior) ?? false);
            if (priorOk)
                return prior;
        }

        return incoming.Length > 0 ? incoming : prior;
    }

    /// <summary>
    /// Soft Only Soft Ready FIC1 Folder· row Expand bind: always resolve Mapped child mirror as
    /// <c>parentLocal/leaf</c>. Stale <paramref name="cachedChildLocal"/> pointing outside that
    /// leaf (or at the map root) made ForceStamp miss disk kids on the contents-aligned Guid.
    /// </summary>
    public static string ResolveSoftReadyMappedChildLocalDirectory(
        string parentLocalDirectory,
        string leafName,
        string? cachedChildLocal = null)
    {
        var parent = (parentLocalDirectory ?? "").Trim();
        var leaf = (leafName ?? "").Trim();
        if (parent.Length == 0 || leaf.Length == 0)
            return (cachedChildLocal ?? "").Trim();

        var expected = Path.Combine(parent, leaf);
        var cached = (cachedChildLocal ?? "").Trim();
        if (cached.Length == 0)
            return expected;

        // Accept cache only when it already targets this leaf under the parent (or equals expected).
        if (string.Equals(cached, expected, StringComparison.OrdinalIgnoreCase))
            return expected;

        try
        {
            var parentFull = Path.GetFullPath(parent);
            var cachedFull = Path.GetFullPath(cached);
            var expectedFull = Path.GetFullPath(expected);
            if (string.Equals(cachedFull, expectedFull, StringComparison.OrdinalIgnoreCase))
                return expected;

            var cachedLeaf = Path.GetFileName(
                cachedFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.Equals(cachedLeaf, leaf, StringComparison.OrdinalIgnoreCase)
                && cachedFull.StartsWith(
                    parentFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
            {
                return cached;
            }
        }
        catch (Exception)
        {
            // NFR-SYNC-1: bad path → fall through to parent/leaf.
        }

        return expected;
    }

    /// <summary>
    /// Soft Ready Soft Only FIC1: under-map listing merge kept provisional + Soft Ready Guid
    /// same-leaf twins (merge-by-id). Painted PreferIncoming Mapped Guid row then lacks Expand
    /// while the provisional twin neighbor holds ▸ (tester dY≈55). Prefer non-provisional Guid
    /// per leaf (FTD1); first wins among same class.
    /// </summary>
    public static IReadOnlyList<Node> DedupeFolderKidsPreferNonProvisionalByLeaf(
        IReadOnlyList<Node>? kids,
        Func<Guid, bool> isProvisionalLocalId)
    {
        if (kids == null || kids.Count == 0 || isProvisionalLocalId == null)
            return kids ?? Array.Empty<Node>();

        var comparer = StringComparer.OrdinalIgnoreCase;
        var byLeaf = new Dictionary<string, Node>(comparer);
        var order = new List<string>();
        var passthrough = new List<Node>();
        var droppedDuplicate = false;
        foreach (var n in kids)
        {
            if (n.Id == Guid.Empty || IsStartupLoadingPlaceholder(n.Id))
            {
                passthrough.Add(n);
                continue;
            }

            var leaf = (n.Name ?? "").Trim();
            if (leaf.Length == 0)
            {
                passthrough.Add(n);
                continue;
            }

            if (!byLeaf.TryGetValue(leaf, out var existing))
            {
                byLeaf[leaf] = n;
                order.Add(leaf);
                continue;
            }

            droppedDuplicate = true;
            // Prefer Soft Ready/Api Guid over provisional twin for the same leaf.
            if (isProvisionalLocalId(existing.Id) && !isProvisionalLocalId(n.Id))
                byLeaf[leaf] = n;
        }

        if (!droppedDuplicate)
            return kids;

        var result = new List<Node>(order.Count + passthrough.Count);
        result.AddRange(passthrough);
        foreach (var leaf in order)
            result.Add(byLeaf[leaf]);
        return result;
    }

    /// <summary>
    /// Soft Ready Soft Only FIC1: Soft Ready PreferIncoming already owns a Mapped cloud Guid leaf
    /// while SoftReadyLocalExpandKids only invents provisional same-leaf twins. Merge-by-leaf keeps
    /// the cloud Guid and drops the provisional — nested disk kids must stamp onto the canonical
    /// Mapped id or CanExpand stays false on the painted Soft Only Soft Ready row (tester Expand
    /// dY≫0 after 1.2.57 rehome when provisional never held kids).
    /// Returns (canonicalId, leafName) for Soft Ready/non-provisional siblings that match an expand
    /// leaf and do not yet have real expand kids.
    /// </summary>
    public static IReadOnlyList<(Guid CanonicalId, string LeafName)> FindSoftReadyMappedLeavesForLocalExpandStamp(
        IReadOnlyList<Node>? siblings,
        IReadOnlyList<(Guid Id, string Name, string RelPath)>? expandKids,
        Func<Guid, bool> isProvisionalLocalId,
        Func<Guid, IReadOnlyList<Node>?> kidsOf)
    {
        if (siblings == null || siblings.Count == 0
            || expandKids == null || expandKids.Count == 0
            || isProvisionalLocalId == null
            || kidsOf == null)
        {
            return Array.Empty<(Guid, string)>();
        }

        var canonicalByLeaf = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in siblings)
        {
            if (n.Id == Guid.Empty || IsStartupLoadingPlaceholder(n.Id)) continue;
            if (isProvisionalLocalId(n.Id)) continue;
            var leaf = (n.Name ?? "").Trim();
            if (leaf.Length == 0) continue;
            canonicalByLeaf.TryAdd(leaf, n.Id);
        }

        if (canonicalByLeaf.Count == 0)
            return Array.Empty<(Guid, string)>();

        var result = new List<(Guid, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kid in expandKids)
        {
            var leaf = (kid.Name ?? "").Trim();
            if (leaf.Length == 0 || !seen.Add(leaf)) continue;
            if (!canonicalByLeaf.TryGetValue(leaf, out var canonical)) continue;

            var existing = kidsOf(canonical);
            if (existing != null && existing.Count > 0)
            {
                var hasReal = false;
                foreach (var k in existing)
                {
                    if (k.Id != Guid.Empty && !IsStartupLoadingPlaceholder(k.Id))
                    {
                        hasReal = true;
                        break;
                    }
                }

                if (hasReal) continue;
            }

            result.Add((canonical, leaf));
        }

        return result;
    }

    /// <summary>
    /// Soft Ready Soft Only FIC1: Soft Ready/Api PreferIncoming keeps the cloud Guid for a leaf
    /// (FTD1) and drops the provisional twin — but expand-kids stamped under the provisional id
    /// must move onto the canonical Mapped row or CanExpand stays false (tester Expand dY≫0).
    /// Returns (donorProvisionalId, canonicalId) pairs where donor has known kids and canonical
    /// does not yet.
    /// </summary>
    public static IReadOnlyList<(Guid DonorProvisionalId, Guid CanonicalId)> FindSoftReadyExpandKidsRehomes(
        IReadOnlyList<Node>? priorSiblings,
        IReadOnlyList<Node>? canonicalSiblings,
        Func<Guid, bool> isProvisionalLocalId,
        Func<Guid, IReadOnlyList<Node>?> kidsOf)
    {
        if (priorSiblings == null || priorSiblings.Count == 0
            || canonicalSiblings == null || canonicalSiblings.Count == 0
            || isProvisionalLocalId == null
            || kidsOf == null)
        {
            return Array.Empty<(Guid, Guid)>();
        }

        var provisionalByLeaf = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in priorSiblings)
        {
            if (n.Id == Guid.Empty || IsStartupLoadingPlaceholder(n.Id)) continue;
            if (!isProvisionalLocalId(n.Id)) continue;
            var leaf = (n.Name ?? "").Trim();
            if (leaf.Length == 0) continue;
            provisionalByLeaf.TryAdd(leaf, n.Id);
        }

        if (provisionalByLeaf.Count == 0)
            return Array.Empty<(Guid, Guid)>();

        var result = new List<(Guid, Guid)>();
        foreach (var n in canonicalSiblings)
        {
            if (n.Id == Guid.Empty || IsStartupLoadingPlaceholder(n.Id)) continue;
            if (isProvisionalLocalId(n.Id)) continue;
            var leaf = (n.Name ?? "").Trim();
            if (leaf.Length == 0) continue;
            if (!provisionalByLeaf.TryGetValue(leaf, out var donor) || donor == n.Id)
                continue;

            var donorKids = kidsOf(donor);
            if (donorKids == null || donorKids.Count == 0) continue;
            var hasRealDonorKid = false;
            foreach (var k in donorKids)
            {
                if (k.Id != Guid.Empty && !IsStartupLoadingPlaceholder(k.Id))
                {
                    hasRealDonorKid = true;
                    break;
                }
            }

            if (!hasRealDonorKid) continue;

            var canonicalKids = kidsOf(n.Id);
            if (canonicalKids != null && canonicalKids.Count > 0)
            {
                var hasRealCanonicalKid = false;
                foreach (var k in canonicalKids)
                {
                    if (k.Id != Guid.Empty && !IsStartupLoadingPlaceholder(k.Id))
                    {
                        hasRealCanonicalKid = true;
                        break;
                    }
                }

                if (hasRealCanonicalKid) continue;
            }

            result.Add((donor, n.Id));
        }

        return result;
    }

    /// <summary>
    /// Soft Ready Soft Only FIC1: merge expand-only local folder nodes into an existing Soft Ready
    /// kid list by leaf — Soft Ready/Api Guid wins same leaf; missing local leaves are appended.
    /// PreferIncoming(expandOnly) would wipe Soft Ready cloud kids when expandOnly is non-empty.
    /// </summary>
    public static IReadOnlyList<Node> MergeSoftReadyExpandKidsByLeaf(
        IReadOnlyList<Node>? existingKids,
        IReadOnlyList<Node>? expandKids)
    {
        var existing = existingKids ?? Array.Empty<Node>();
        var expand = expandKids ?? Array.Empty<Node>();
        if (expand.Count == 0)
            return existing;
        if (existing.Count == 0)
            return expand;

        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<Node>(existing.Count + expand.Count);
        foreach (var n in existing)
        {
            if (n.Id == Guid.Empty || IsStartupLoadingPlaceholder(n.Id))
            {
                merged.Add(n);
                continue;
            }

            var leaf = (n.Name ?? "").Trim();
            if (leaf.Length > 0)
                seenNames.Add(leaf);
            merged.Add(n);
        }

        List<Node>? extra = null;
        foreach (var n in expand)
        {
            if (n.Id == Guid.Empty || IsStartupLoadingPlaceholder(n.Id)) continue;
            var leaf = (n.Name ?? "").Trim();
            if (leaf.Length == 0) continue;
            if (!seenNames.Add(leaf)) continue;
            extra ??= new List<Node>();
            extra.Add(n);
        }

        if (extra == null || extra.Count == 0)
            return existing;

        merged.AddRange(extra.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase));
        return merged;
    }

    /// <summary>
    /// MLC1 Soft Ready honesty: PreferIncoming drops prior provisional LocalOnly kids when
    /// Api/Soft Ready incoming is non-empty — reattach provisional ids still missing from
    /// incoming (disk union also re-adds them; this covers missing LocalPath soft-fail).
    /// FTD1: also skip reattach when incoming already has the same leaf name (or another
    /// provisional with that name) — Guid-only keep-prior double-painted LocalOnly+cloud twins.
    /// </summary>
    public static IReadOnlyList<Node> MergePriorProvisionalLocalOnlyKids(
        IReadOnlyList<Node>? priorKids,
        IReadOnlyList<Node>? incomingKids,
        Func<Guid, bool> isProvisionalLocalId)
    {
        var incoming = incomingKids ?? Array.Empty<Node>();
        if (priorKids == null || priorKids.Count == 0 || isProvisionalLocalId == null)
            return incoming;

        var seenIds = new HashSet<Guid>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in incoming)
        {
            seenIds.Add(n.Id);
            var leaf = (n.Name ?? "").Trim();
            if (leaf.Length > 0)
                seenNames.Add(leaf);
        }

        List<Node>? extra = null;
        foreach (var n in priorKids)
        {
            if (n.Id == Guid.Empty || IsStartupLoadingPlaceholder(n.Id)) continue;
            if (!isProvisionalLocalId(n.Id)) continue;
            if (!seenIds.Add(n.Id)) continue;
            var leaf = (n.Name ?? "").Trim();
            // FTD1: same leaf under parent already present (Api/Both/other provisional) → no twin.
            if (leaf.Length > 0 && !seenNames.Add(leaf)) continue;
            extra ??= new List<Node>();
            extra.Add(n);
        }

        if (extra == null || extra.Count == 0)
            return incoming;

        var merged = new List<Node>(incoming.Count + extra.Count);
        merged.AddRange(incoming);
        merged.AddRange(extra.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase));
        return merged;
    }

    /// <summary>
    /// Union a refresh baseline with expands committed while refresh awaited (lazy Toggle race).
    /// Same-root mid-session must not drop live expands that landed after the baseline snapshot.
    /// </summary>
    public static HashSet<Guid> UnionExpandSets(
        IReadOnlyCollection<Guid>? baseline,
        IReadOnlyCollection<Guid>? live,
        Guid rootId)
    {
        var set = new HashSet<Guid>();
        if (baseline != null)
        {
            foreach (var id in baseline)
                set.Add(id);
        }

        if (live != null)
        {
            foreach (var id in live)
                set.Add(id);
        }

        if (rootId != Guid.Empty)
            set.Add(rootId);
        return set;
    }

    /// <summary>
    /// After listing IncludeValues hydrate (or mapping Name resolve): replace synthetic
    /// <c>folder-{id}</c> labels in the values-light tree cache so Folders tree catches up
    /// without a wipe. Only updates ids already present in names or children.
    /// </summary>
    public static bool ApplyHumanNames(
        IDictionary<Guid, string> namesById,
        IDictionary<Guid, IReadOnlyList<Node>> childrenByParent,
        IEnumerable<(Guid Id, string Name)> humanNames)
    {
        if (namesById == null || childrenByParent == null || humanNames == null)
            return false;

        var map = new Dictionary<Guid, string>();
        foreach (var (id, name) in humanNames)
        {
            if (id == Guid.Empty || string.IsNullOrWhiteSpace(name)) continue;
            map[id] = name.Trim();
        }

        if (map.Count == 0) return false;

        var changed = false;
        foreach (var (id, name) in map)
        {
            var inNames = namesById.ContainsKey(id);
            var inChildren = false;
            if (!inNames)
            {
                foreach (var kids in childrenByParent.Values)
                {
                    if (kids == null) continue;
                    foreach (var k in kids)
                    {
                        if (k.Id != id) continue;
                        inChildren = true;
                        break;
                    }

                    if (inChildren) break;
                }
            }

            if (!inNames && !inChildren) continue;
            if (namesById.TryGetValue(id, out var cur) && string.Equals(cur, name, StringComparison.Ordinal))
                continue;
            namesById[id] = name;
            changed = true;
        }

        if (!changed) return false;

        foreach (var parentId in childrenByParent.Keys.ToList())
        {
            var kids = childrenByParent[parentId];
            if (kids == null || kids.Count == 0) continue;
            List<Node>? next = null;
            for (var i = 0; i < kids.Count; i++)
            {
                var k = kids[i];
                if (!map.TryGetValue(k.Id, out var n) || string.Equals(k.Name, n, StringComparison.Ordinal))
                    continue;
                next ??= kids.ToList();
                next[i] = k with { Name = n };
            }

            if (next != null)
                childrenByParent[parentId] = next;
        }

        return true;
    }
}

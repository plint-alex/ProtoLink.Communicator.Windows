using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows.Input;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel
{
    private Guid? _photosLibraryId;
    private Guid? _folderTreeRootId;
    private readonly Dictionary<Guid, string> _folderTreeCodes = new();
    private readonly Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>> _folderTreeChildren = new();
    private readonly Dictionary<Guid, string> _folderTreeNames = new();
    /// <summary>CTV1/FPI1: CML1 presence for Folders-tree rows (LocalOnly/CloudOnly/Both; QSL1 Local).</summary>
    private readonly Dictionary<Guid, CloudInteractiveListing.CloudPresenceKind> _folderTreePresence = new();
    /// <summary>FPI1: tree ids that sit under a SyncMapping (mapped chrome vs plain Local/Cloud).</summary>
    private readonly HashSet<Guid> _folderTreeUnderMap = new();
    /// <summary>UAM1: mapped folders with one or more LocalOnly-under-map files (file-debt).</summary>
    private readonly HashSet<Guid> _folderTreeFileDebt = new();
    /// <summary>CTV1: known local mirror directory for a tree folder id (mapped / provisional).</summary>
    private readonly Dictionary<Guid, string> _folderTreeLocalDirectory = new();
    /// <summary>CTV1: relative path under map root for provisional local-only tree ids.</summary>
    private readonly Dictionary<Guid, string> _folderTreeLocalRelPath = new();
    private readonly HashSet<Guid> _folderTreeExpanded = new();
    private readonly HashSet<Guid> _folderTreeLoaded = new();
    private readonly HashSet<Guid> _folderTreeLoading = new();
    // LFB1 content-kind cache lives in CloudViewModel.FolderTreeLocalFirst.cs
    private int _folderTreeFolderCount;
    private int _folderTreeRefreshGeneration;
    private bool _folderTreeRefreshRunning;
    private bool _folderTreeRefreshQueued;
    /// <summary>SMP1 Phase 2: serialize stamp+RebuildFolderTreeRows (cadenced status).</summary>
    private bool _folderTreeStatusBusy;
    private bool _folderTreeStatusQueued;

    public ObservableCollection<CloudFolderTreeRowViewModel> FolderTreeRows { get; } = new();

    public bool ShowFolderTree => FolderTreeRows.Count > 0;

    public ICommand OpenFolderTreeCommand { get; private set; } = null!;
    public ICommand ToggleFolderTreeExpandCommand { get; private set; } = null!;

    /// <summary>
    /// E9g / CFL1: omit My Cloud / CloudRoot wrapper using id, Code, known roots, or EN/RU label
    /// so cold/early paint before <see cref="_myCloudRootId"/> never shows a lone legacy root row.
    /// </summary>
    private bool ShouldOmitFolderTreeBrowseParent(Guid treeRoot)
    {
        if (treeRoot == Guid.Empty) return false;
        if (QuickStoreLocalRoot.IsBrowseHubId(treeRoot)) return true;
        _folderTreeCodes.TryGetValue(treeRoot, out var code);
        if (treeRoot == _myCloudRootId) code = CloudEntityCodes.CloudRoot;
        var name = _folderTreeNames.GetValueOrDefault(treeRoot)
                   ?? BreadcrumbPath.FirstOrDefault(b => b.Id == treeRoot)?.Name;
        return CloudFolderTree.OmitBrowseParentWrapper(
            treeRoot,
            _myCloudRootId,
            treeRootIsCloudRoot: string.Equals(code, CloudEntityCodes.CloudRoot, StringComparison.Ordinal),
            knownCloudRootIds: _knownCloudRootIds,
            treeRootName: name);
    }

    private void InitFolderTreeCommands()
    {
        OpenFolderTreeCommand = new RelayCommand(
            async p => await OpenFolderTreeRowAsync((CloudFolderTreeRowViewModel)p!),
            p => p is CloudFolderTreeRowViewModel);
        ToggleFolderTreeExpandCommand = new RelayCommand(
            async p => await ToggleFolderTreeExpandAsync((CloudFolderTreeRowViewModel)p!),
            p => p is CloudFolderTreeRowViewModel row && (row.CanExpand || row.IsLoading || row.IsExpanded));
    }

    private async Task EnsurePhotosLibraryIdAsync()
    {
        if (_photosLibraryId != null || _authService.CurrentToken == null) return;
        try
        {
            var userId = _authService.CurrentToken.UserId;
            // Values required: Photos host embeds library Guid in StringValues (not code alone).
            var kids = await _api.GetEntitiesAsync(new[] { userId }, includeValues: true);
            _photosLibraryId = PhotosLibrary.ResolveLibraryIdFromUserChildren(kids);
        }
        catch
        {
            // Best-effort; hub Photos row omitted when unresolved.
        }
    }

    private void ApplyOptimisticFolderTreeSelection(Guid? folderId)
    {
        if (FolderTreeRows.Count == 0) return;
        foreach (var r in FolderTreeRows)
            r.IsSelected = folderId is { } id && r.Id == id;
    }

    /// <summary>
    /// FVS1: expand ancestors of the selected folder (breadcrumb + children-map) so ProjectVisible
    /// can paint the row, then stamp selection. Soft: virtual / empty selected is a no-op expand.
    /// </summary>
    private void RevealSelectedFolderInTree(Guid? folderId)
    {
        if (folderId is not { } id || id == Guid.Empty || CloudVirtualNodes.IsVirtual(id))
        {
            ApplyOptimisticFolderTreeSelection(folderId);
            return;
        }

        var trail = BreadcrumbPath
            .Select(b => b.Id)
            .Where(x => x != Guid.Empty && !CloudVirtualNodes.IsVirtual(x))
            .ToList();
        var expand = CloudFolderTree.ExpandSetForSelectedReveal(
            trail,
            _folderTreeChildren,
            id,
            _folderTreeRootId);
        var touched = false;
        foreach (var ancestorId in expand)
        {
            if (_folderTreeExpanded.Add(ancestorId))
                touched = true;
        }

        if (touched || FolderTreeRows.Count == 0 || FolderTreeRows.All(r => r.Id != id))
            RebuildFolderTreeRows();
        ApplyOptimisticFolderTreeSelection(id);
    }

    /// <summary>
    /// FVS1: after sync expand, Ensure* kids for expanded ancestors when the selected row is still
    /// missing (collapsed parent never loaded). Soft-fail per Ensure* — do not wipe tree.
    /// </summary>
    private async Task EnsureSelectedFolderVisibleInTreeAsync(Guid? folderId)
    {
        RevealSelectedFolderInTree(folderId);
        if (folderId is not { } id || id == Guid.Empty || CloudVirtualNodes.IsVirtual(id))
            return;
        if (FolderTreeRows.Any(r => r.Id == id))
            return;
        if (_folderTreeRootId is not { } treeRoot || treeRoot == Guid.Empty)
            return;

        await EnsureExpandedFolderChildrenLoadedAsync(treeRoot).ConfigureAwait(true);
        RebuildFolderTreeRows();
        ApplyOptimisticFolderTreeSelection(id);
    }

    private async Task OpenFolderTreeRowAsync(CloudFolderTreeRowViewModel row)
    {
        // CTS1 Loading placeholder is chrome only — never navigate / GetEntities.
        if (CloudFolderTree.IsStartupLoadingPlaceholder(row.Id))
            return;

        // E9h: same-folder click on narrow still switches tree → contents (AT-CE26).
        if (CurrentEntity?.Id == row.Id)
        {
            if (IsCompactLayout)
                EnterCompactContents();
            return;
        }

        // Paint tree selection immediately — never wait on ancestry GetEntities first.
        ApplyOptimisticFolderTreeSelection(row.Id);
        HydrateFolderTreeChromeFromStore(row.Id);

        // QSL1: local-only root → same OpenLocalOnlyRootAsync path as Add (Explorer listing).
        if (QuickStoreLocalRoot.IsLocalRootId(row.Id)
            && _folderTreeLocalDirectory.TryGetValue(row.Id, out var localRoot)
            && !string.IsNullOrWhiteSpace(localRoot))
        {
            await OpenLocalOnlyRootAsync(localRoot).ConfigureAwait(true);
            EntityOpened?.Invoke();
            return;
        }

        var treeRows = FolderTreeRows.Select(r => (r.Id, r.Name, r.Depth)).ToList();
        var ancestors = CloudFolderNavigation.BuildAncestorTrail(treeRows, row.Id);
        // E9g: stacked rows omit My Cloud — prepend browse parent so crumbs/Up stay correct.
        if (ancestors.Count > 0
            && _folderTreeRootId is { } browseParent
            && browseParent != Guid.Empty
            && ShouldOmitFolderTreeBrowseParent(browseParent)
            && ancestors[0].Id != browseParent)
        {
            var myName = _folderTreeNames.GetValueOrDefault(browseParent)
                         ?? BreadcrumbPath.FirstOrDefault(b => b.Id == browseParent)?.Name
                         ?? "Cloud";
            ancestors = new List<(Guid Id, string Name)> { (browseParent, myName) }
                .Concat(ancestors)
                .ToList();
        }

        if (ancestors.Count > 0)
        {
            var composed = CloudFolderNavigation.ComposeBreadcrumb(
                BreadcrumbPath.Select(b => (b.Id, b.Name)).ToList(),
                ancestors);
            Guid? parentId = composed.Count >= 2 ? composed[^2].Id : null;
            var trail = composed
                .Select(c => new CloudBreadcrumbEntry { Id = c.Id, Name = c.Name })
                .ToList();
            await OpenAsync(
                new CloudEntityRef(row.Id, CloudEntityKind.Folder, row.Name, parentId),
                trail);
            EntityOpened?.Invoke();
            return;
        }

        BeginFolderListingLoad();
        await YieldForChromePaintAsync();
        if (await TryOpenEntityAsync(row.Id))
            EntityOpened?.Invoke();
    }

    private async Task ToggleFolderTreeExpandAsync(CloudFolderTreeRowViewModel row)
    {
        if (CloudFolderTree.IsStartupLoadingPlaceholder(row.Id))
            return;

        if (row.IsExpanded)
        {
            CloudFolderTree.CollapseBranch(row.Id, _folderTreeChildren, _folderTreeExpanded);
            _folderTreeLoading.Remove(row.Id);
            RebuildFolderTreeRows();
            return;
        }

        // FNE1: known leaves (incl. files-only / empty-of-folders) must not expand.
        if (!row.CanExpand)
            return;

        // Commit expand intent before await so overlapping RefreshFolderTreeAsync cannot
        // snapshot-wipe this row after load settles (1.0.97 expand→load→collapse regress).
        HydrateFolderTreeChromeFromStore(row.Id);
        _folderTreeLoading.Add(row.Id);
        _folderTreeExpanded.Add(row.Id);
        RebuildFolderTreeRows();
        await YieldForChromePaintAsync();

        try
        {
            if (!await TryEnsureFolderTreeChildrenLoadedAsync(row.Id))
            {
                _folderTreeExpanded.Remove(row.Id); // soft-fail: retry from collapsed
                return;
            }

            if (!_folderTreeChildren.TryGetValue(row.Id, out var kids) || kids.Count == 0)
                _folderTreeExpanded.Remove(row.Id); // leaf after load
        }
        finally
        {
            _folderTreeLoading.Remove(row.Id);
            RebuildFolderTreeRows();
        }
    }

    private async Task RefreshFolderTreeAsync()
    {
        // Coalesce overlapping listing-driven refreshes so a stale in-flight pass cannot
        // Rebuild with an expand snapshot taken before a concurrent Toggle committed.
        if (_folderTreeRefreshRunning)
        {
            _folderTreeRefreshQueued = true;
            return;
        }

        _folderTreeRefreshRunning = true;
        try
        {
            do
            {
                _folderTreeRefreshQueued = false;
                await RefreshFolderTreeCoreAsync().ConfigureAwait(true);
            } while (_folderTreeRefreshQueued);
        }
        finally
        {
            _folderTreeRefreshRunning = false;
        }
    }

    private async Task RefreshFolderTreeCoreAsync()
    {
        TryRecoverMyCloudRootFromListingCache();
        if (ListedFolderId is not { } listed || CloudVirtualNodes.IsVirtual(listed))
        {
            ClearFolderTree();
            return;
        }

        await EnsurePhotosLibraryIdAsync();
        var crumbMeta = BreadcrumbPath
            .Select(b =>
            {
                _folderTreeCodes.TryGetValue(b.Id, out var code);
                if (b.Id == _myCloudRootId) code = CloudEntityCodes.CloudRoot;
                return (b.Id, code);
            })
            .ToList();

        var rootId = CloudFolderTree.ResolveFoldersTreeRootId(
            crumbMeta,
            _photosLibraryId,
            _myCloudRootId,
            CloudVirtualNodes.IsVirtual);
        if ((rootId is not { } picked || picked == Guid.Empty)
            && _myCloudRootId != Guid.Empty)
            rootId = _myCloudRootId;
        if (rootId is not { } treeRoot || treeRoot == Guid.Empty)
        {
            ClearFolderTree();
            return;
        }

        // Snapshot before cache mutation so soft-fail can restore last-good chrome (not empty first paint).
        var priorHadChrome = FolderTreeRows.Count > 0;
        var cacheSnap = SnapshotFolderTreeCache();
        var priorRootId = _folderTreeRootId;
        var sameRoot = CloudFolderTree.KeepChildrenAcrossRefresh(priorRootId, treeRoot);
        var refreshGen = ++_folderTreeRefreshGeneration;

        try
        {
            // Same root → keep live expand set + prior children (re-fetch via cleared Loaded);
            // new root / first paint → E9b root-only via ExpandSetForRefresh + full Reset.
            var baselineExpanded = CloudFolderTree.ExpandSetForRefresh(
                _folderTreeRootId,
                treeRoot,
                _folderTreeExpanded);
            if (sameRoot)
            {
                // LFB1: keep Loaded kids so expand does not wait on GetEntities after Sync reload.
                _folderTreeLoading.Clear();
                _folderTreeExpanded.Add(treeRoot);
            }
            else
            {
                ResetFolderTreeCache();
                foreach (var id in baselineExpanded)
                    _folderTreeExpanded.Add(id);
            }

            var rootName = BreadcrumbPath.FirstOrDefault(b => b.Id == treeRoot)?.Name
                           ?? (_photosLibraryId == treeRoot
                               ? ShareSheetStrings.Photos(_settingsService.LoadSettings().UiLanguage)
                               : "Cloud");
            _folderTreeNames[treeRoot] = rootName;

            // CTD1: after Reset (new root) keep Folders panel painted with Loading until Api kids land.
            if (!sameRoot && FolderTreeRows.Count == 0)
                PaintFolderTreeLoadingPlaceholder(treeRoot);

            TryApplyFolderTreeChildrenFromLocalStore(treeRoot);
            if (!await TryEnsureFolderTreeChildrenLoadedAsync(treeRoot))
            {
                if (refreshGen != _folderTreeRefreshGeneration) return;
                ApplyFolderTreeSoftFailChrome(treeRoot, rootName, priorHadChrome, priorRootId, cacheSnap);
                return;
            }

            if (ListedFolderId is not { } still || CloudVirtualNodes.IsVirtual(still))
            {
                ClearFolderTree();
                return;
            }

            // Reload children for expands (incl. Toggle commits that landed during awaits).
            await EnsureExpandedFolderChildrenLoadedAsync(treeRoot).ConfigureAwait(true);
            if (refreshGen != _folderTreeRefreshGeneration) return;

            // Union again in case Toggle expanded while the load loop ran (never Clear live set).
            foreach (var id in CloudFolderTree.UnionExpandSets(
                         baselineExpanded,
                         _folderTreeExpanded,
                         treeRoot))
                _folderTreeExpanded.Add(id);
            await EnsureExpandedFolderChildrenLoadedAsync(treeRoot).ConfigureAwait(true);
            if (refreshGen != _folderTreeRefreshGeneration) return;

            // FTM1: eager recursive metadata fill (no visual expand) so parents paint ASAP.
            await EagerPrefetchFolderTreeMetadataAsync(treeRoot).ConfigureAwait(true);
            if (refreshGen != _folderTreeRefreshGeneration) return;

            _folderTreeRootId = treeRoot;
            RebuildFolderTreeRows();
        }
        catch (Exception ex) when (ApiExceptionHelper.IsExpectedConnectivityFailure(ex))
        {
            if (refreshGen != _folderTreeRefreshGeneration) return;
            System.Diagnostics.Debug.WriteLine(ex);
            var rootName = BreadcrumbPath.FirstOrDefault(b => b.Id == treeRoot)?.Name
                           ?? (_photosLibraryId == treeRoot
                               ? ShareSheetStrings.Photos(_settingsService.LoadSettings().UiLanguage)
                               : "Cloud");
            ApplyFolderTreeSoftFailChrome(treeRoot, rootName, priorHadChrome, priorRootId, cacheSnap);
        }
    }

    /// <summary>Load children for every expanded non-root id that is not yet loaded.</summary>
    private async Task EnsureExpandedFolderChildrenLoadedAsync(Guid treeRoot)
    {
        // Two passes: Toggle may add expands while the first pass awaits GetEntities.
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var id in _folderTreeExpanded.ToList())
            {
                if (id == treeRoot) continue;
                TryApplyFolderTreeChildrenFromLocalStore(id);
                if (_folderTreeLoaded.Contains(id)) continue;
                if (!await TryEnsureFolderTreeChildrenLoadedAsync(id))
                    continue; // soft-fail: leave unloaded; expand set stays for retry
            }
        }
    }

    /// <summary>
    /// FTM1 + SMP1 Phase 1: BFS Ensure* for lasting sync metadata without expanding visual rows.
    /// Parents rebuild after each load so complete chrome paints ASAP while descendants continue.
    /// Caps work to DefaultMaxFolders; NFR-SYNC-1 soft-fail leaves Incomplete gray per item.
    /// Cadenced via <see cref="RebuildFolderTreeRows"/> (SMP1 Phase 2).
    /// </summary>
    private async Task EagerPrefetchFolderTreeMetadataAsync(Guid treeRoot)
    {
        if (treeRoot == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(treeRoot))
            return;

        var queue = new Queue<Guid>();
        queue.Enqueue(treeRoot);
        var visited = 0;
        var maxNodes = CloudFolderTree.DefaultMaxFolders;
        while (queue.Count > 0 && visited < maxNodes)
        {
            var id = queue.Dequeue();
            if (CloudFolderTree.IsStartupLoadingPlaceholder(id)) continue;

            TryApplyFolderTreeChildrenFromLocalStore(id);
            if (!_folderTreeLoaded.Contains(id))
            {
                if (!await TryEnsureFolderTreeChildrenLoadedAsync(id).ConfigureAwait(true))
                    continue; // soft-fail: leave Incomplete; do not wipe tree
                visited++;
                // Parent rows may already be visible — refresh chrome as soon as this node completes.
                RebuildFolderTreeRows();
                await YieldForChromePaintAsync();
            }
            else
            {
                visited++;
            }

            if (!_folderTreeChildren.TryGetValue(id, out var kids) || kids == null)
                continue;
            foreach (var kid in kids)
            {
                if (CloudFolderTree.IsStartupLoadingPlaceholder(kid.Id)) continue;
                if (_folderTreeLoaded.Contains(kid.Id)) continue;
                queue.Enqueue(kid.Id);
            }
        }
    }

    /// <summary>
    /// After ResetFolderTreeCache + soft-fail: restore last-good cache/rows, or paint a root stub
    /// so ShowFolderTree stays true until the next successful listing refresh rebuilds.
    /// </summary>
    private void ApplyFolderTreeSoftFailChrome(
        Guid treeRoot,
        string rootName,
        bool priorHadChrome,
        Guid? priorRootId,
        FolderTreeCacheSnapshot cacheSnap)
    {
        if (priorHadChrome)
        {
            // Keep expands Toggle committed after the soft-fail snapshot was taken.
            var liveExpanded = new HashSet<Guid>(_folderTreeExpanded);
            RestoreFolderTreeCache(cacheSnap);
            foreach (var id in liveExpanded)
                _folderTreeExpanded.Add(id);
            _folderTreeRootId = priorRootId;
            // Mid-await Rebuild may have wiped rows while children were cleared — repaint from cache.
            RebuildFolderTreeRows();
            return;
        }

        // First paint / empty after listing Clear.
        // E9g / CFL1: My Cloud / CloudRoot as tree root must not paint a lone wrapper stub —
        // keep cache root id so Soft Ready can seed children, but Rebuild yields zero rows
        // (E9d collapse) until ASAP Loading / real kids land.
        ResetFolderTreeCache();
        _folderTreeNames[treeRoot] = rootName;
        _folderTreeRootId = treeRoot;
        if (ShouldOmitFolderTreeBrowseParent(treeRoot))
        {
            RebuildFolderTreeRows();
            return;
        }

        _folderTreeExpanded.Add(treeRoot);
        RebuildFolderTreeRows();
    }

    /// <summary>
    /// Listing catch: success-path RefreshFolderTreeAsync never runs when GetEntities fails first.
    /// Keep last-good rows; when empty, paint a root stub so ShowFolderTree is true under the banner.
    /// </summary>
    private void EnsureFolderTreeChromeOnListingSoftFail()
    {
        if (FolderTreeRows.Count > 0)
            return; // last-good chrome retained (no ClearFolderTree on catch)

        TryRecoverMyCloudRootFromListingCache();
        if (ListedFolderId is not { } listed || CloudVirtualNodes.IsVirtual(listed))
            return;

        var crumbMeta = BreadcrumbPath
            .Select(b =>
            {
                _folderTreeCodes.TryGetValue(b.Id, out var code);
                if (b.Id == _myCloudRootId) code = CloudEntityCodes.CloudRoot;
                return (b.Id, code);
            })
            .ToList();

        var treeRoot = CloudFolderTree.ResolveFoldersTreeRootId(
            crumbMeta,
            _photosLibraryId,
            _myCloudRootId,
            CloudVirtualNodes.IsVirtual);
        if ((treeRoot is not { } chromeRoot || chromeRoot == Guid.Empty)
            && _myCloudRootId != Guid.Empty)
            treeRoot = _myCloudRootId;
        if (treeRoot is not { } || treeRoot == Guid.Empty)
        {
            treeRoot = CloudFolderTree.ResolveListingSoftFailStubRootId(
                crumbMeta,
                _photosLibraryId,
                listed,
                _myCloudRootId,
                CloudVirtualNodes.IsVirtual);
        }
        if (treeRoot is not { } root || root == Guid.Empty)
            return;

        var rootName = BreadcrumbPath.FirstOrDefault(b => b.Id == root)?.Name
                       ?? (_photosLibraryId == root
                           ? ShareSheetStrings.Photos(_settingsService.LoadSettings().UiLanguage)
                           : "Cloud");
        ApplyFolderTreeSoftFailChrome(
            root,
            rootName,
            priorHadChrome: false,
            priorRootId: null,
            cacheSnap: SnapshotFolderTreeCache());
    }

    /// <summary>
    /// CTS1: paint Folders tree before GetEntities — Soft Ready / disk / mappings / Loading
    /// placeholder. Called from BeginFolderListingLoad (change-then-wait).
    /// FSC1 Soft Ready Soft Only: pin My Cloud Soft Ready from SyncMappings when nested LastOpen
    /// would leave Folders tree empty — lasting Mapped/Local tint before Ensure* (AT-FTM1 Soft Only).
    /// </summary>
    private void TryPaintFolderTreeAsap()
    {
        TryRecoverMyCloudRootFromListingCache();
        if (ListedFolderId is not { } listed || CloudVirtualNodes.IsVirtual(listed))
            return;

        EnsureFolderTreeChromeOnListingSoftFail();
        if (_folderTreeRootId is not { } root || root == Guid.Empty)
            return;

        // Soft Only remint2: Notes-first ASAP must still Soft Ready Soft Only merge SyncMapping roots.
        if (!CloudFolderTree.ShouldSeedFolderTreeAsap(FolderTreeRows.Select(r => r.Id)))
        {
            SoftReadyMergeMappedRootsIntoExistingTree(root);
            return;
        }

        // FSC1: nested LastOpen may resolve tree root to a mapped leaf — pin My Cloud Soft Ready.
        if (_myCloudRootId != Guid.Empty
            && CloudInteractiveListing.ShouldPinMyCloudForSoftReadyTreeSeed(
                root, _myCloudRootId, SyncMappings.Count))
        {
            _folderTreeRootId = _myCloudRootId;
            _folderTreeCodes[_myCloudRootId] = CloudEntityCodes.CloudRoot;
            if (!_folderTreeNames.ContainsKey(_myCloudRootId))
            {
                _folderTreeNames[_myCloudRootId] = ShareSheetStrings.MyCloud(
                    _settingsService.LoadSettings().UiLanguage);
            }
            _folderTreeExpanded.Add(_myCloudRootId);
            root = _myCloudRootId;
        }

        var seed = CollectLocalFolderTreeSeedItems(root, listed);
        if (seed.Count == 0)
        {
            var forcedKids = TryForceSoftReadyMappedTreeKids(root);
            if (forcedKids is { Count: > 0 })
                seed = forcedKids;
        }

        if (seed.Count > 0)
        {
            ApplyFolderTreeSeedNodes(root, seed);
            SoftReadyStampMappedRootsUnderMapKids(seed);
            return;
        }

        PaintFolderTreeLoadingPlaceholder(root);
    }

    /// <summary>
    /// Soft Ready / empty-Api paint: stub Folders chrome immediately and seed <em>tree root</em>
    /// children so TreeItems &gt; 0 before RefreshFolderTreeAsync GetEntities (1.0.117 FAIL / CTS1).
    /// CTF1: only when tree is empty or Loading-only — never re-seed Soft Ready/mappings over an
    /// already-painted Folders tree on nested navigate (MyNotesFolder appear→disappear).
    /// When listed ≠ root (nested LastOpen) and chrome still empty, seed My Cloud Soft Ready /
    /// disk / mappings — do not early-return (that left E9g Folders blank until Api).
    /// When Soft Ready already painted a Drive-twin mapped orphan under My Cloud, keep it in the
    /// stacked seed (do not drop before Api twin-merge refresh).
    /// </summary>
    private void SeedFolderTreeFromSoftReadyItems(
        Guid listedFolderId,
        IReadOnlyList<CloudItemViewModel> items)
    {
        EnsureFolderTreeChromeOnListingSoftFail();
        if (_folderTreeRootId is not { } root || root == Guid.Empty)
            return;

        IReadOnlyList<CloudFolderTree.Node> fromItems;
        if (listedFolderId == root)
        {
            fromItems = CloudFolderTree.BuildFolderNodesFromListingRows(
                items
                    .Where(i => !i.IsVirtualEntry)
                    .Select(i => (i.Id, i.Name, i.IsFolder)));
            // CTV1: Soft Ready/CML1 listing already carries presence + provisional ids — stamp tree cache.
            // SNL1: pass listing parent so map kids get UnderSyncMap before Ensure* union.
            StampFolderTreePresenceFromListingItems(items, listedFolderId);
            // QSN1: Soft Ready maps must not displace Notes roots until Api (merge ASAP).
            fromItems = MergeUnmappedLocalRootTreeNodes(root, fromItems);
        }
        else
        {
            // Nested LastOpen (empty/Loading chrome): seed tree root from Soft Ready / disk / mappings.
            fromItems = CollectLocalFolderTreeSeedItems(root, listedFolderId);
            // Soft Ready Soft Only FIC1: FSC1 pins My Cloud while LastOpen is UT1 SyncMapping —
            // still stamp Soft Ready listing folders + disk expand onto the listed Mapped parent
            // (seed SoftReadyStamp of map roots alone left PreferIncoming Guid CanExpand=false).
            if (CloudFolderTree.ShouldStampSoftReadyListingExpandForNestedLastOpen(
                    listedFolderId, root))
            {
                StampFolderTreePresenceFromListingItems(items, listedFolderId);
            }
        }

        if (fromItems.Count == 0)
        {
            var forcedKids = TryForceSoftReadyMappedTreeKids(root);
            if (forcedKids is { Count: > 0 })
                fromItems = forcedKids;
        }

        if (fromItems.Count == 0)
            return;

        // CTF1: full Soft Ready re-seed only when empty/Loading; else merge missing SyncMapping Soft Only.
        if (CloudFolderTree.ShouldSeedFolderTreeAsap(FolderTreeRows.Select(r => r.Id)))
        {
            ApplyFolderTreeSeedNodes(root, fromItems);
            SoftReadyStampMappedRootsUnderMapKids(fromItems);
            return;
        }

        MergeMissingCloudFolderTreeKids(root, fromItems);
        SoftReadyStampMappedRootsUnderMapKids(fromItems);
    }

    /// <summary>
    /// FTD2: empty hub kids must still paint SyncMapping Soft Ready roots so Folders tree +
    /// look tabs stay visible on LastOpen nested/provisional folders.
    /// </summary>
    private IReadOnlyList<CloudFolderTree.Node>? TryForceSoftReadyMappedTreeKids(Guid root)
    {
        if (root == Guid.Empty || SyncMappings.Count == 0)
            return null;
        var forced = TryBuildSoftReadyItems(root);
        if (forced is not { Count: > 0 })
            return null;
        StampFolderTreePresenceFromListingItems(forced, root);
        var kids = MergeUnmappedLocalRootTreeNodes(
            root,
            CloudFolderTree.BuildFolderNodesFromListingRows(
                forced.Where(i => !i.IsVirtualEntry)
                    .Select(i => (i.Id, i.Name, i.IsFolder))));
        return kids.Count == 0 ? null : kids;
    }

    /// <summary>
    /// Soft Only remint2: when Notes-first ASAP already painted, still Soft Ready Soft Only merge
    /// SyncMapping roots + Local browse so lasting Y+G / Folder · a11y paint before Ensure*.
    /// </summary>
    private void SoftReadyMergeMappedRootsIntoExistingTree(Guid root)
    {
        var seed = TryForceSoftReadyMappedTreeKids(root);
        if (seed is not { Count: > 0 }) return;
        MergeMissingCloudFolderTreeKids(root, seed);
        SoftReadyStampMappedRootsUnderMapKids(seed);
    }

    /// <summary>
    /// FPI1: when Folders tree already has Notes-only ASAP rows, merge Soft Ready cloud kids that
    /// are missing — without wiping Notes (Android mergeMissingCloudFolderTreeKids parity).
    /// </summary>
    private void MergeMissingCloudFolderTreeKids(
        Guid root,
        IReadOnlyList<CloudFolderTree.Node> incoming)
    {
        if (!_folderTreeChildren.TryGetValue(root, out var prior) || prior == null)
            return;

        var priorKeys = new HashSet<Guid>(prior.Select(n => n.Id));
        var missingCloud = incoming
            .Where(n =>
                n.Id != Guid.Empty
                && !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id)
                && !QuickStoreLocalRoot.IsLocalBrowseId(n.Id)
                && !priorKeys.Contains(n.Id))
            .ToList();
        // Also merge missing Local browse Soft Only roots (QSL1 yellow Soft Only).
        var missingLocal = incoming
            .Where(n =>
                QuickStoreLocalRoot.IsLocalBrowseId(n.Id)
                && !priorKeys.Contains(n.Id)
                && !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id))
            .ToList();
        if (missingCloud.Count == 0 && missingLocal.Count == 0)
            return;

        var merged = CoalesceCombinedFolderTreeKids(
            root,
            CloudFolderTree.MergeStackedFolderRoots(
                prior,
                missingLocal.Concat(missingCloud).ToList(),
                root,
                _knownCloudRootIds));
        foreach (var n in merged)
        {
            _folderTreeNames[n.Id] = n.Name;
            _folderTreeCodes.TryAdd(n.Id, CloudEntityCodes.CloudFolder);
            StampFolderTreePresenceForVisibleRow(n.Id);
        }

        _folderTreeChildren[root] = merged;
        _folderTreeFolderCount = Math.Max(
            _folderTreeFolderCount,
            merged.Count(n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id)));
        RebuildFolderTreeRows();
    }

    /// <summary>
    /// Soft Ready Soft Only FNE1/SMP1/FIC1: empty Soft Ready cloud must not invent LocalOnly chrome
    /// debt, but known local folder kids still stamp <see cref="_folderTreeChildren"/> so ▸ / icon
    /// toggle settle Soft Only Soft Ready (tester Expand=0 + glyph Open after Soft Ready Soft Only).
    /// Presence left Unknown (Incomplete gray) until Soft Ready/Api union — not LocalOnly red.
    /// </summary>
    private bool TryStampSoftReadyLocalExpandKidsWithoutPresenceDebt(
        Guid parentId,
        HashSet<Guid> enqueued,
        Queue<Guid> queue)
    {
        if (!IsFolderTreeParentUnderMap(parentId))
            return false;
        if (!TryGetFolderTreeLocalDirectory(parentId, out var localDir)
            || string.IsNullOrWhiteSpace(localDir))
            return false;

        var localKids = CloudInteractiveListing.TryListLocalChildren(localDir);
        var mapRelPrefix = BuildFolderTreeMapRelPrefix(parentId);
        var expandKids = CloudInteractiveListing.SoftReadyLocalExpandKidsWithoutPresenceDebt(
            localKids,
            mapRelPrefix);
        if (expandKids.Count == 0)
            return false;

        _folderTreeChildren.TryGetValue(parentId, out var prior);
        // Soft Ready Soft Only FIC1: PreferIncoming already painted Mapped cloud Guid for a leaf —
        // stamp nested disk expand kids onto that Guid (merge-by-leaf would drop provisional twin).
        var mappedLeaves = CloudFolderTree.FindSoftReadyMappedLeavesForLocalExpandStamp(
            prior,
            expandKids,
            CloudInteractiveListing.IsProvisionalLocalId,
            id => _folderTreeChildren.TryGetValue(id, out var kids) ? kids : null);
        var stampedMapped = false;
        var mappedLeafNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (canonical, leaf) in mappedLeaves)
        {
            mappedLeafNames.Add(leaf);
            var childLocal = Path.Combine(localDir, leaf);
            var childRel = string.IsNullOrEmpty(mapRelPrefix)
                ? leaf
                : mapRelPrefix.Trim('/') + "/" + leaf;
            _folderTreeNames[canonical] = leaf;
            _folderTreeCodes.TryAdd(canonical, CloudEntityCodes.CloudFolder);
            _folderTreeUnderMap.Add(canonical);
            _folderTreeLocalRelPath[canonical] = childRel;
            _folderTreeLocalDirectory[canonical] = childLocal;
            if (TryStampSoftReadyExpandKidsOntoMappedGuid(
                    canonical, childLocal, childRel, enqueued, queue))
                stampedMapped = true;
            else if (enqueued.Add(canonical))
                queue.Enqueue(canonical);
        }

        var nodes = new List<CloudFolderTree.Node>(expandKids.Count);
        foreach (var kid in expandKids)
        {
            // Soft Ready Guid already owns this leaf — do not invent a provisional twin sibling.
            if (mappedLeafNames.Contains(kid.Name)) continue;

            _folderTreeNames[kid.Id] = kid.Name;
            _folderTreeCodes.TryAdd(kid.Id, CloudEntityCodes.CloudFolder);
            // Do not stamp LocalOnly presence — FSC1 Soft Ready Soft Only Mapped green on parent.
            // Mark under-map (Unknown Incomplete) so Soft Ready BFS visits nested parents for ▸.
            _folderTreeUnderMap.Add(kid.Id);
            _folderTreeLocalRelPath[kid.Id] = kid.RelPath;
            _folderTreeLocalDirectory[kid.Id] = Path.Combine(localDir, kid.Name);
            nodes.Add(new CloudFolderTree.Node(kid.Id, kid.Name));
        }

        // Merge-by-leaf: PreferIncoming(expandOnly) would wipe Soft Ready cloud Guid kids.
        var merged = CloudFolderTree.MergeSoftReadyExpandKidsByLeaf(prior, nodes);
        _folderTreeChildren[parentId] = merged;

        foreach (var kid in merged)
        {
            if (kid.Id == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(kid.Id))
                continue;
            if (!enqueued.Add(kid.Id)) continue;
            queue.Enqueue(kid.Id);
        }

        return stampedMapped || merged.Count > 0;
    }

    /// <summary>
    /// Soft Ready Soft Only FIC1: stamp expand-only local folder kids onto an existing Soft Ready
    /// Mapped cloud Guid so CanExpand/▸ live on the painted PreferIncoming row.
    /// </summary>
    private bool TryStampSoftReadyExpandKidsOntoMappedGuid(
        Guid mappedId,
        string localDir,
        string mapRelPrefix,
        HashSet<Guid> enqueued,
        Queue<Guid> queue)
    {
        if (mappedId == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(mappedId))
            return false;
        if (string.IsNullOrWhiteSpace(localDir))
            return false;

        var localKids = CloudInteractiveListing.TryListLocalChildren(localDir);
        var expandKids = CloudInteractiveListing.SoftReadyLocalExpandKidsWithoutPresenceDebt(
            localKids,
            mapRelPrefix);
        if (expandKids.Count == 0)
            return false;

        var nodes = new List<CloudFolderTree.Node>(expandKids.Count);
        foreach (var kid in expandKids)
        {
            _folderTreeNames[kid.Id] = kid.Name;
            _folderTreeCodes.TryAdd(kid.Id, CloudEntityCodes.CloudFolder);
            _folderTreeUnderMap.Add(kid.Id);
            _folderTreeLocalRelPath[kid.Id] = kid.RelPath;
            _folderTreeLocalDirectory[kid.Id] = Path.Combine(localDir, kid.Name);
            nodes.Add(new CloudFolderTree.Node(kid.Id, kid.Name));
        }

        _folderTreeChildren.TryGetValue(mappedId, out var prior);
        var merged = CloudFolderTree.MergeSoftReadyExpandKidsByLeaf(prior, nodes);
        _folderTreeChildren[mappedId] = merged;

        foreach (var kid in merged)
        {
            if (kid.Id == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(kid.Id))
                continue;
            if (!enqueued.Add(kid.Id)) continue;
            queue.Enqueue(kid.Id);
        }

        return true;
    }

    /// <summary>
    /// Soft Ready Soft Only live UT1 FIC1: after PreferIncoming paints Soft Ready Mapped Guids,
    /// stamp nested disk folder kids onto each Guid that already has a local mirror directory.
    /// Covers Soft Only Soft Ready LastOpen when FindSoftReadyMappedLeaves prior/expand sets drift.
    /// </summary>
    private bool ForceStampSoftReadyExpandKidsOntoMappedSiblings(
        Guid parentId,
        IReadOnlyList<CloudFolderTree.Node>? siblings,
        HashSet<Guid> enqueued,
        Queue<Guid> queue)
    {
        if (siblings == null || siblings.Count == 0)
            return false;
        if (!TryGetFolderTreeLocalDirectory(parentId, out var parentLocal)
            || string.IsNullOrWhiteSpace(parentLocal))
            return false;

        var mapRelPrefix = BuildFolderTreeMapRelPrefix(parentId);
        var any = false;
        foreach (var n in siblings)
        {
            if (n.Id == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(n.Id))
                continue;
            if (CloudInteractiveListing.IsProvisionalLocalId(n.Id)) continue;
            var leaf = (n.Name ?? "").Trim();
            if (leaf.Length == 0) continue;

            // Soft Only Soft Ready FIC1 Folder· Expand bind (dY≤16): never trust stale cache that
            // points at map-root / wrong leaf — Path.Combine(parent, leaf) owns the mirror.
            _folderTreeLocalDirectory.TryGetValue(n.Id, out var cached);
            var childLocal = CloudFolderTree.ResolveSoftReadyMappedChildLocalDirectory(
                parentLocal, leaf, cached);
            _folderTreeLocalDirectory[n.Id] = childLocal;
            _folderTreeUnderMap.Add(n.Id);
            _folderTreeNames[n.Id] = leaf;
            _folderTreeCodes.TryAdd(n.Id, CloudEntityCodes.CloudFolder);

            var childRel = string.IsNullOrEmpty(mapRelPrefix)
                ? leaf
                : mapRelPrefix.Trim('/') + "/" + leaf;
            _folderTreeLocalRelPath.TryAdd(n.Id, childRel);

            if (TryStampSoftReadyExpandKidsOntoMappedGuid(
                    n.Id, childLocal, childRel, enqueued, queue))
                any = true;
        }

        return any;
    }

    /// <summary>
    /// Soft Ready Soft Only FIC1: when Soft Ready PreferIncoming keeps cloud Guid for a leaf,
    /// copy expand-kids cache from the dropped provisional twin onto the Mapped canonical id.
    /// </summary>
    private void RehomeSoftReadyExpandKidsFromProvisionalTwins(
        IReadOnlyList<CloudFolderTree.Node>? priorSiblings,
        IReadOnlyList<CloudFolderTree.Node>? canonicalSiblings,
        HashSet<Guid> enqueued,
        Queue<Guid> queue)
    {
        var rehomes = CloudFolderTree.FindSoftReadyExpandKidsRehomes(
            priorSiblings,
            canonicalSiblings,
            CloudInteractiveListing.IsProvisionalLocalId,
            id => _folderTreeChildren.TryGetValue(id, out var kids) ? kids : null);
        if (rehomes.Count == 0) return;

        foreach (var (donor, canonical) in rehomes)
        {
            if (!_folderTreeChildren.TryGetValue(donor, out var donorKids) || donorKids == null)
                continue;
            _folderTreeChildren.TryGetValue(canonical, out var priorCanonical);
            _folderTreeChildren[canonical] =
                CloudFolderTree.MergeSoftReadyExpandKidsByLeaf(priorCanonical, donorKids);

            if (_folderTreeLocalDirectory.TryGetValue(donor, out var donorDir)
                && !string.IsNullOrWhiteSpace(donorDir)
                && !_folderTreeLocalDirectory.ContainsKey(canonical))
            {
                _folderTreeLocalDirectory[canonical] = donorDir;
            }

            if (_folderTreeLocalRelPath.TryGetValue(donor, out var donorRel)
                && !string.IsNullOrWhiteSpace(donorRel)
                && !_folderTreeLocalRelPath.ContainsKey(canonical))
            {
                _folderTreeLocalRelPath[canonical] = donorRel;
            }

            _folderTreeUnderMap.Add(canonical);

            if (!enqueued.Add(canonical)) continue;
            queue.Enqueue(canonical);
        }
    }

    /// <summary>
    /// FSC1 Soft Ready Soft Only + SMP1 Phase 1: after Soft Ready seed, stamp Mapped green and
    /// BFS-fill Soft Ready folder/subfolder kids into the tree cache (no visual expand, no Loaded)
    /// so expand honesty + lasting colors settle without click. Union local disk kids only when
    /// Soft Ready meta cloud folders are known — empty Soft Ready cloud ∪ local invents false
    /// LocalOnly debt → MappedNotSynced red. Empty Soft Ready still stamps expand-only local kids
    /// via <see cref="TryStampSoftReadyLocalExpandKidsWithoutPresenceDebt"/>.
    /// </summary>
    private void SoftReadyStampMappedRootsUnderMapKids(IReadOnlyList<CloudFolderTree.Node> seed)
    {
        if (seed == null || seed.Count == 0) return;

        var queue = new Queue<Guid>();
        var enqueued = new HashSet<Guid>();
        foreach (var n in seed)
        {
            if (n.Id == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(n.Id))
                continue;
            if (!enqueued.Add(n.Id)) continue;
            queue.Enqueue(n.Id);
        }

        var any = false;
        var visited = 0;
        var maxNodes = CloudFolderTree.DefaultMaxFolders;
        while (queue.Count > 0 && visited < maxNodes)
        {
            var id = queue.Dequeue();
            visited++;
            // FIC1 Soft Only: provisional / under-map / cached local mirror must be visited for
            // nested ▸ (1.2.54 map-root; 1.2.56 provisional; 1.2.57 rehome; 1.2.58 Mapped Guid stamp).
            if (!CloudInteractiveListing.ShouldSoftReadyBfsVisitForExpandHonesty(
                    IsFolderSynced(id),
                    _folderTreeUnderMap.Contains(id),
                    CloudInteractiveListing.IsProvisionalLocalId(id),
                    _folderTreeLocalDirectory.ContainsKey(id)))
                continue;

            StampFolderTreePresenceForVisibleRow(id);
            any = true;

            var softFolderKids = TryBuildSoftReadyItems(id)
                ?.Where(i => i.IsFolder && !i.IsVirtualEntry)
                .ToList()
                ?? new List<CloudItemViewModel>();
            if (!CloudInteractiveListing.ShouldSoftReadyUnionLocalUnderMapKids(softFolderKids.Count))
            {
                // Soft Ready Soft Only unknown cloud inventory — keep SyncMapping Mapped green
                // (no LocalOnly ∪ debt). FNE1/SMP1/FIC1: still stamp known local folder kids for ▸.
                // Soft Only Soft Ready live UT1 contents-aligned: TryStamp alone can leave Expand on
                // a provisional neighbor (dY≈55) while PreferIncoming Mapped Guid stays leaf —
                // ForceStamp after TryStamp so contents-aligned Folder· Mapped gets ▸.
                if (TryStampSoftReadyLocalExpandKidsWithoutPresenceDebt(id, enqueued, queue))
                    any = true;
                if (_folderTreeChildren.TryGetValue(id, out var emptyCloudKids)
                    && ForceStampSoftReadyExpandKidsOntoMappedSiblings(
                        id, emptyCloudKids, enqueued, queue))
                    any = true;
                _folderTreeLoaded.Remove(id);
                continue;
            }

            var softNodes = softFolderKids
                .Select(i => new CloudFolderTree.Node(i.Id, i.Name))
                .ToList();
            var softLeafNames = softFolderKids.Select(i => i.Name).ToList();
            var underKids = ApplyMappedLocalUnionToFolderTreeKids(id, softNodes, softLeafNames);
            if (underKids.Count == 0)
            {
                // Soft Ready folders known — keep expand honesty even if union returned empty.
                underKids = softNodes;
            }

            if (underKids.Count == 0)
            {
                // Soft Ready Soft Only meta listed folders but union emptied — still stamp disk ▸.
                if (TryStampSoftReadyLocalExpandKidsWithoutPresenceDebt(id, enqueued, queue))
                    any = true;
                if (_folderTreeChildren.TryGetValue(id, out var unionEmptyKids)
                    && ForceStampSoftReadyExpandKidsOntoMappedSiblings(
                        id, unionEmptyKids, enqueued, queue))
                    any = true;
                _folderTreeLoaded.Remove(id);
                continue;
            }

            _folderTreeChildren.TryGetValue(id, out var prior);
            var preferred = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(prior, underKids);
            // Soft Ready Soft Only FIC1: PreferIncoming drops provisional same-leaf twins (FTD1)
            // without moving expand-kids — rehome onto Mapped cloud Guid before enqueue.
            // Also leaf-dedupe prior∪incoming leftovers so Guid (not provisional) is the painted row.
            preferred = CloudFolderTree.DedupeFolderKidsPreferNonProvisionalByLeaf(
                preferred,
                CloudInteractiveListing.IsProvisionalLocalId);
            preferred = CoalesceCombinedFolderTreeKids(id, preferred);
            RehomeSoftReadyExpandKidsFromProvisionalTwins(prior, preferred, enqueued, queue);
            _folderTreeChildren[id] = preferred;
            // Soft Ready Soft Only: do not mark Loaded — Ensure* still owns Api kids.
            _folderTreeLoaded.Remove(id);

            foreach (var kid in preferred)
            {
                if (kid.Id == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(kid.Id))
                    continue;
                if (!enqueued.Add(kid.Id)) continue;
                queue.Enqueue(kid.Id);
            }

            // Soft Ready Soft Only cloud kids known — still merge missing local folder leaves for ▸
            // (union soft-fail / PreferIncoming wipe left nested parents CanExpand=false).
            if (TryStampSoftReadyLocalExpandKidsWithoutPresenceDebt(id, enqueued, queue))
                any = true;
            // Soft Ready Soft Only live UT1: force nested disk expand onto every Mapped Guid
            // sibling that already has a local mirror (FindSoftReadyMappedLeaves alone missed
            // when expandKids/prior leaf sets drifted after PreferIncoming).
            if (ForceStampSoftReadyExpandKidsOntoMappedSiblings(id, preferred, enqueued, queue))
                any = true;
        }

        if (any)
            RebuildFolderTreeRows();
    }

    /// <summary>
    /// CTV1: copy CML1 presence / provisional local paths from contents rows into tree caches
    /// so Soft Ready seed shows Local-only folders with reason before Ensure* reloads.
    /// SNL1: when listing parent is under a SyncMapping, stamp kids UnderSyncMap (never Local).
    /// UAM1: stamp parent attention debt from LocalOnly files <em>or folders</em> in the listing;
    /// merge folder kids into the tree cache; always rebuild so collapsed ancestors bang (AT-UAM1-3/4).
    /// </summary>
    private void StampFolderTreePresenceFromListingItems(
        IReadOnlyList<CloudItemViewModel> items,
        Guid? listingParentId = null)
    {
        if (items == null || items.Count == 0) return;
        var parentUnderMap = listingParentId is { } pid && IsFolderTreeParentUnderMap(pid);
        foreach (var item in items)
        {
            if (item.IsVirtualEntry || !item.IsFolder) continue;
            var isLocal = QuickStoreLocalRoot.IsLocalBrowseId(item.Id);
            // UAM1 AT-UAM1-3: listing LocalOnly under map wins over Soft Ready CloudOnly/Both on the
            // tree cache — coalesce alone allowed Both to stick and kill NeedsSyncAttention self bang.
            if (!isLocal
                && item.Presence == CloudInteractiveListing.CloudPresenceKind.LocalOnly
                && (parentUnderMap
                    || item.IsLocalProvisional
                    || CloudInteractiveListing.IsProvisionalLocalId(item.Id)))
            {
                _folderTreePresence[item.Id] = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
                _folderTreeUnderMap.Add(item.Id);
            }
            else
            {
                _folderTreePresence.TryGetValue(item.Id, out var existing);
                var coalesced = CloudInteractiveListing.CoalesceFolderTreePresence(
                    existing, item.Presence, isLocal);
                if (coalesced != CloudInteractiveListing.CloudPresenceKind.Unknown)
                    _folderTreePresence[item.Id] = coalesced;
                if (isLocal)
                    _folderTreeUnderMap.Remove(item.Id);
                else if (parentUnderMap
                         || item.IsLocalProvisional
                         || CloudInteractiveListing.IsProvisionalLocalId(item.Id)
                         || IsFolderSynced(item.Id))
                    _folderTreeUnderMap.Add(item.Id);
            }
            if (item.IsLocalProvisional
                && !string.IsNullOrWhiteSpace(item.LocalRelativePath))
            {
                _folderTreeLocalRelPath[item.Id] = item.LocalRelativePath!;
            }
        }

        if (listingParentId is { } parentId && parentId != Guid.Empty)
        {
            if (parentUnderMap)
            {
                MergeUnderMapListingFoldersIntoTreeChildren(parentId, items);
                // Soft Ready Soft Only FIC1: Soft Ready PreferIncoming Mapped Guids merged from
                // listing must get expand kids on the painted cloud Guid (not only SoftReadyStamp BFS).
                var expandEnqueue = new HashSet<Guid>();
                var expandQueue = new Queue<Guid>();
                TryStampSoftReadyLocalExpandKidsWithoutPresenceDebt(
                    parentId, expandEnqueue, expandQueue);
                if (_folderTreeChildren.TryGetValue(parentId, out var stampedKids))
                {
                    ForceStampSoftReadyExpandKidsOntoMappedSiblings(
                        parentId, stampedKids, expandEnqueue, expandQueue);
                }
            }

            StampFolderTreeFileDebtFromListing(parentId, items);
        }

        // Nested Soft Ready seed often skips ApplyFolderTreeSeedNodes Rebuild when root kids
        // are unchanged — still refresh ShowSyncAttention after debt/presence stamps.
        if (_folderTreeRootId != null && FolderTreeRows.Count > 0)
            RebuildFolderTreeRows();
    }

    /// <summary>
    /// UAM1: keep under-map listing folders in <see cref="_folderTreeChildren"/> so expand/self bang
    /// and collapsed-descendant rollup see LocalOnly kids without waiting for Ensure* (AT-UAM1-3).
    /// Does not mark Loaded — Api Ensure* still owns canonical cloud kids.
    /// </summary>
    private void MergeUnderMapListingFoldersIntoTreeChildren(
        Guid parentId,
        IReadOnlyList<CloudItemViewModel> items)
    {
        var listingFolders = items
            .Where(i => !i.IsVirtualEntry && i.IsFolder)
            .Select(i => new CloudFolderTree.Node(i.Id, i.Name))
            .ToList();
        if (listingFolders.Count == 0) return;

        _folderTreeChildren.TryGetValue(parentId, out var prior);
        var byId = new Dictionary<Guid, CloudFolderTree.Node>();
        if (prior != null)
        {
            foreach (var n in prior)
            {
                if (CloudFolderTree.IsStartupLoadingPlaceholder(n.Id)) continue;
                byId[n.Id] = n;
            }
        }

        foreach (var n in listingFolders)
        {
            byId[n.Id] = n;
            _folderTreeNames[n.Id] = n.Name;
            _folderTreeCodes.TryAdd(n.Id, CloudEntityCodes.CloudFolder);
        }

        var merged = byId.Values
            .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Soft Ready Soft Only FIC1: merge-by-id kept provisional + Soft Ready Guid twins —
        // PreferIncoming Mapped Guid painted without ▸ while provisional neighbor held Expand.
        merged = CloudFolderTree.DedupeFolderKidsPreferNonProvisionalByLeaf(
                merged,
                CloudInteractiveListing.IsProvisionalLocalId)
            .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        merged = CoalesceCombinedFolderTreeKids(parentId, merged).ToList();

        // Soft Ready Soft Only live UT1: listing merge did not stamp local mirror paths —
        // TryStamp / nested SoftReady BFS then skipped Mapped Guids (no local-dir / under-map).
        if (TryGetFolderTreeLocalDirectory(parentId, out var parentLocal)
            && !string.IsNullOrWhiteSpace(parentLocal))
        {
            foreach (var n in merged)
            {
                if (n.Id == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(n.Id))
                    continue;
                if (CloudInteractiveListing.IsProvisionalLocalId(n.Id)) continue;
                var leaf = (n.Name ?? "").Trim();
                if (leaf.Length == 0) continue;
                _folderTreeUnderMap.Add(n.Id);
                if (!_folderTreeLocalDirectory.ContainsKey(n.Id))
                    _folderTreeLocalDirectory[n.Id] = Path.Combine(parentLocal, leaf);
            }
        }

        _folderTreeChildren[parentId] = merged;
        _folderTreeFolderCount = Math.Max(
            _folderTreeFolderCount,
            merged.Count(n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id)));
    }

    /// <summary>
    /// UAM1: parent has LocalOnly-under-map files <em>or folders</em> in the current contents listing.
    /// Folder-only debt must stamp the mapped parent — visible DFS rollup alone misses collapsed ancestors.
    /// Also stamp each LocalOnly <em>folder</em> id itself so visible tree self bang (AT-UAM1-3) does not
    /// depend solely on Presence surviving Soft Ready / Ensure* coalesces (ancestor debt alone left kids clear).
    /// </summary>
    private void StampFolderTreeFileDebtFromListing(
        Guid parentId,
        IReadOnlyList<CloudItemViewModel> items)
    {
        if (parentId == Guid.Empty || !IsFolderTreeParentUnderMap(parentId))
        {
            _folderTreeFileDebt.Remove(parentId);
            return;
        }

        var hasLocalOnlyFolder = false;
        foreach (var item in items)
        {
            if (item.IsVirtualEntry || !item.IsFolder || item.Id == Guid.Empty) continue;
            if (item.Presence == CloudInteractiveListing.CloudPresenceKind.LocalOnly)
            {
                _folderTreeFileDebt.Add(item.Id);
                hasLocalOnlyFolder = true;
            }
            else
                _folderTreeFileDebt.Remove(item.Id);
        }

        var hasAttentionDebt = hasLocalOnlyFolder
            || items.Any(i =>
                !i.IsVirtualEntry
                && !i.IsFolder
                && i.Presence == CloudInteractiveListing.CloudPresenceKind.LocalOnly);
        if (hasAttentionDebt)
            _folderTreeFileDebt.Add(parentId);
        else
            _folderTreeFileDebt.Remove(parentId);
    }

    /// <summary>
    /// UAM1: expand stamped debt ids to tree + breadcrumb under-map ancestors (AT-UAM1-4).
    /// Nested provisional debt may lack a tree-parent link until expand — breadcrumb covers that.
    /// </summary>
    private HashSet<Guid> ResolveFolderTreeSyncAttentionDebtIds()
    {
        var debt = new HashSet<Guid>(_folderTreeFileDebt);
        foreach (var id in _folderTreeFileDebt)
        {
            var walk = id;
            for (var guard = 0; guard < CloudFolderTree.DefaultMaxDepth; guard++)
            {
                if (!TryFindFolderTreeParent(walk, out var parent) || parent == Guid.Empty)
                    break;
                debt.Add(parent);
                walk = parent;
            }
        }

        var crumbs = BreadcrumbPath.ToList();
        for (var i = 0; i < crumbs.Count; i++)
        {
            var cid = crumbs[i].Id;
            if (cid == Guid.Empty || !debt.Contains(cid))
                continue;
            for (var j = 0; j < i; j++)
            {
                var ancestor = crumbs[j].Id;
                if (ancestor == Guid.Empty) continue;
                if (IsFolderTreeParentUnderMap(ancestor) || IsFolderSynced(ancestor))
                    debt.Add(ancestor);
            }
        }

        return debt;
    }

    /// <summary>UAM1: compare local files vs cloud leaf names under a mapped parent.</summary>
    private void StampFolderTreeFileDebt(
        Guid parentId,
        IReadOnlyList<CloudInteractiveListing.LocalDiskChild> localKids,
        IEnumerable<string>? cloudLeafNames)
    {
        if (parentId == Guid.Empty || !IsFolderTreeParentUnderMap(parentId))
        {
            _folderTreeFileDebt.Remove(parentId);
            return;
        }

        if (CloudInteractiveListing.HasLocalOnlyFileDebt(localKids, cloudLeafNames))
            _folderTreeFileDebt.Add(parentId);
        else
            _folderTreeFileDebt.Remove(parentId);
    }

    private IReadOnlyList<CloudFolderTree.Node> CollectLocalFolderTreeSeedItems(
        Guid treeRootId,
        Guid listedFolderId)
    {
        IReadOnlyList<CloudFolderTree.Node> seed;
        var soft = TryBuildSoftReadyItems(treeRootId);
        if (soft is { Count: > 0 })
        {
            seed = CloudFolderTree.BuildFolderNodesFromListingRows(
                soft.Where(i => !i.IsVirtualEntry).Select(i => (i.Id, i.Name, i.IsFolder)));
        }
        else
            seed = Array.Empty<CloudFolderTree.Node>();

        // LFB1: Soft Ready file-only / empty must not skip My Cloud listing-cache mapped roots.
        if (seed.Count == 0)
        {
            var fromDisk = TryBuildFolderNodesFromListingDisk(treeRootId);
            if (fromDisk.Count > 0)
                seed = fromDisk;
            else if (listedFolderId == treeRootId && Items.Count > 0)
            {
                seed = CloudFolderTree.BuildFolderNodesFromListingRows(
                    Items.Where(i => !i.IsVirtualEntry).Select(i => (i.Id, i.Name, i.IsFolder)));
            }
        }

        // QSN1: NotesRootPaths (unmapped) join ASAP seed — never wait for GetEntities / status.
        return MergeUnmappedLocalRootTreeNodes(treeRootId, seed);
    }

    private IReadOnlyList<CloudFolderTree.Node> TryBuildFolderNodesFromListingDisk(Guid folderId)
    {
        if (CloudVirtualNodes.IsVirtual(folderId)) return Array.Empty<CloudFolderTree.Node>();
        var cached = _listingDiskCache.TryLoad(folderId);
        if (!PreferOnlineUiCache.ShouldPaintCacheBeforeOnline(cached.Count > 0))
            return Array.Empty<CloudFolderTree.Node>();

        return CloudFolderTree.BuildFolderNodesFromListingRows(
            cached
                .Where(c => !_deletedRemoteIds.Contains(c.Id))
                .Select(c => (c.Id, c.Name, c.IsFolder)));
    }

    private void ApplyFolderTreeSeedNodes(Guid root, IReadOnlyList<CloudFolderTree.Node> fromItems)
    {
        IReadOnlyList<CloudFolderTree.Node>? priorKids = null;
        _folderTreeChildren.TryGetValue(root, out priorKids);
        // Drop CTS1 Loading placeholder from prior so Soft Ready can replace it.
        if (priorKids != null
            && priorKids.Any(n => CloudFolderTree.IsStartupLoadingPlaceholder(n.Id)))
        {
            priorKids = priorKids
                .Where(n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id))
                .ToList();
        }

        // Soft Ready must not shrink a prior stacked seed (twin orphan already painted).
        var folderKids = CoalesceCombinedFolderTreeKids(
            root,
            CloudFolderTree.MergeStackedFolderRoots(
                fromItems,
                priorKids,
                root,
                _knownCloudRootIds));
        if (folderKids.Count == 0)
            return;

        if (_folderTreeLoaded.Contains(root)
            && priorKids is { Count: > 0 }
            && priorKids.Count == folderKids.Count
            && priorKids.Select(n => n.Id).OrderBy(id => id)
                .SequenceEqual(folderKids.Select(n => n.Id).OrderBy(id => id)))
            return;

        foreach (var n in folderKids)
        {
            _folderTreeNames[n.Id] = n.Name;
            _folderTreeCodes.TryAdd(n.Id, CloudEntityCodes.CloudFolder);
        }

        _folderTreeChildren[root] = folderKids;
        // LFB1: local seed is enough for first expand paint; network refresh stays background.
        _folderTreeLoaded.Add(root);
        _folderTreeLoading.Remove(root);
        _folderTreeExpanded.Add(root);
        _folderTreeFolderCount = Math.Max(
            _folderTreeFolderCount,
            folderKids.Count(n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id)));
        RebuildFolderTreeRows();
    }

    /// <summary>
    /// CTS1: when Soft Ready / disk / mappings are empty, paint explicit Loading chrome so
    /// E9g stacked projection is not zero-row blank (ShowFolderTree stays true).
    /// </summary>
    private void PaintFolderTreeLoadingPlaceholder(Guid treeRoot)
    {
        var lang = _settingsService.LoadSettings().UiLanguage;
        var label = ShareSheetStrings.FoldersTreeLoading(lang);
        var placeholder = new CloudFolderTree.Node(
            CloudFolderTree.StartupLoadingPlaceholderId,
            label);
        _folderTreeNames[placeholder.Id] = label;
        _folderTreeChildren[treeRoot] = new[] { placeholder };
        _folderTreeLoaded.Remove(treeRoot);
        _folderTreeLoading.Add(treeRoot);
        _folderTreeLoading.Add(placeholder.Id);
        _folderTreeExpanded.Add(treeRoot);
        RebuildFolderTreeRows();
    }

    private FolderTreeCacheSnapshot SnapshotFolderTreeCache() =>
        new(
            _folderTreeChildren.ToDictionary(kv => kv.Key, kv => kv.Value),
            _folderTreeNames.ToDictionary(kv => kv.Key, kv => kv.Value),
            _folderTreePresence.ToDictionary(kv => kv.Key, kv => kv.Value),
            new HashSet<Guid>(_folderTreeUnderMap),
            new HashSet<Guid>(_folderTreeFileDebt),
            _folderTreeLocalDirectory.ToDictionary(kv => kv.Key, kv => kv.Value),
            _folderTreeLocalRelPath.ToDictionary(kv => kv.Key, kv => kv.Value),
            new HashSet<Guid>(_folderTreeExpanded),
            new HashSet<Guid>(_folderTreeLoaded),
            new HashSet<Guid>(_folderTreeLoading),
            _folderTreeFolderCount);

    private void RestoreFolderTreeCache(FolderTreeCacheSnapshot snap)
    {
        _folderTreeChildren.Clear();
        foreach (var kv in snap.Children)
            _folderTreeChildren[kv.Key] = kv.Value;
        _folderTreeNames.Clear();
        foreach (var kv in snap.Names)
            _folderTreeNames[kv.Key] = kv.Value;
        _folderTreePresence.Clear();
        foreach (var kv in snap.Presence)
            _folderTreePresence[kv.Key] = kv.Value;
        _folderTreeUnderMap.Clear();
        foreach (var id in snap.UnderMap)
            _folderTreeUnderMap.Add(id);
        _folderTreeFileDebt.Clear();
        foreach (var id in snap.FileDebt)
            _folderTreeFileDebt.Add(id);
        _folderTreeLocalDirectory.Clear();
        foreach (var kv in snap.LocalDirectory)
            _folderTreeLocalDirectory[kv.Key] = kv.Value;
        _folderTreeLocalRelPath.Clear();
        foreach (var kv in snap.LocalRelPath)
            _folderTreeLocalRelPath[kv.Key] = kv.Value;
        _folderTreeExpanded.Clear();
        foreach (var id in snap.Expanded)
            _folderTreeExpanded.Add(id);
        _folderTreeLoaded.Clear();
        foreach (var id in snap.Loaded)
            _folderTreeLoaded.Add(id);
        _folderTreeLoading.Clear();
        foreach (var id in snap.Loading)
            _folderTreeLoading.Add(id);
        _folderTreeFolderCount = snap.FolderCount;
    }

    private sealed record FolderTreeCacheSnapshot(
        Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>> Children,
        Dictionary<Guid, string> Names,
        Dictionary<Guid, CloudInteractiveListing.CloudPresenceKind> Presence,
        HashSet<Guid> UnderMap,
        HashSet<Guid> FileDebt,
        Dictionary<Guid, string> LocalDirectory,
        Dictionary<Guid, string> LocalRelPath,
        HashSet<Guid> Expanded,
        HashSet<Guid> Loaded,
        HashSet<Guid> Loading,
        int FolderCount);

    /// <summary>
    /// Loads children for <paramref name="parentId"/>. Returns false on expected connectivity
    /// failure (timeout/cancel/IO) without marking the parent loaded — retry on next expand.
    /// </summary>
    private async Task<bool> TryEnsureFolderTreeChildrenLoadedAsync(Guid parentId)
    {
        try
        {
            await EnsureFolderTreeChildrenLoadedAsync(parentId);
            return true;
        }
        catch (Exception ex) when (ApiExceptionHelper.IsExpectedConnectivityFailure(ex))
        {
            // Soft-fail: do not add to _folderTreeLoaded; clear loading at call-site finally.
            System.Diagnostics.Debug.WriteLine(ex);
            return false;
        }
    }

    private async Task EnsureFolderTreeChildrenLoadedAsync(Guid parentId)
    {
        if (CloudFolderTree.IsStartupLoadingPlaceholder(parentId)) return;
        if (TryApplyFolderTreeChildrenFromLocalStore(parentId)) return;
        if (_folderTreeLoaded.Contains(parentId)) return;
        // MLC1: do not blank under-map expands solely for DefaultMaxFolders while disk may have kids.
        if (CloudFolderTree.ShouldBlankExpandForFolderCap(
                _folderTreeFolderCount,
                CloudFolderTree.DefaultMaxFolders,
                IsFolderTreeParentUnderMap(parentId)))
        {
            _folderTreeChildren[parentId] = Array.Empty<CloudFolderTree.Node>();
            _folderTreeLoaded.Add(parentId);
            return;
        }

        // Same-root refresh keeps prior kids until replace — drop their count before re-add.
        _folderTreeChildren.TryGetValue(parentId, out var priorKids);
        if (priorKids != null)
            _folderTreeFolderCount = Math.Max(0, _folderTreeFolderCount - priorKids.Count);

        // QSR1: synthetic browse hub — all configured Notes roots as stacked siblings (no Api).
        if (QuickStoreLocalRoot.IsBrowseHubId(parentId))
        {
            var hubKids = BuildConfiguredLocalRootRows(priorKids?.Select(n => n.Id).ToList())
                .Select(r => new CloudFolderTree.Node(r.Id, r.Name))
                .ToList();
            hubKids = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(priorKids, hubKids).ToList();
            hubKids = CoalesceCombinedFolderTreeKids(parentId, hubKids).ToList();
            foreach (var n in hubKids)
            {
                _folderTreeNames[n.Id] = n.Name;
                _folderTreeCodes.TryAdd(n.Id, CloudEntityCodes.CloudFolder);
            }

            _folderTreeFolderCount += hubKids.Count(
                n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id));
            _folderTreeChildren[parentId] = hubKids;
            _folderTreeLoaded.Add(parentId);
            _folderTreeLoading.Remove(parentId);
            _folderTreeLoading.Remove(CloudFolderTree.StartupLoadingPlaceholderId);
            return;
        }

        // QSL1: unmapped local-only root/child — disk folders only (no Api / no CML1 presence).
        if (QuickStoreLocalRoot.IsLocalBrowseId(parentId)
            || (_folderTreeLocalDirectory.ContainsKey(parentId)
                && !IsFolderSynced(parentId)
                && !CloudInteractiveListing.IsProvisionalLocalId(parentId)
                && parentId != _myCloudRootId
                && !QuickStoreLocalRoot.IsBrowseHubId(parentId)
                && !_knownCloudRootIds.Contains(parentId)
                && TryResolveLocalOnlyDirectory(parentId, out _, out _, out _)))
        {
            var qslKids = TryFolderTreeKidsFromListingCache(parentId);
            ScheduleLocalFolderTreeScanBackground(parentId);
            qslKids = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(priorKids, qslKids);
            _folderTreeFolderCount += qslKids.Count(
                n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id));
            _folderTreeChildren[parentId] = qslKids;
            _folderTreeLoaded.Add(parentId);
            _folderTreeLoading.Remove(parentId);
            _folderTreeLoading.Remove(CloudFolderTree.StartupLoadingPlaceholderId);
            return;
        }

        // CTV1: provisional local-only tree folder — no Api id; list nested local folders only.
        if (CloudInteractiveListing.IsProvisionalLocalId(parentId))
        {
            var localOnlyKids = TryFolderTreeKidsFromListingCache(parentId);
            ScheduleLocalFolderTreeScanBackground(parentId);
            localOnlyKids = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(priorKids, localOnlyKids);
            _folderTreeFolderCount += localOnlyKids.Count(
                n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id));
            _folderTreeChildren[parentId] = localOnlyKids;
            _folderTreeLoaded.Add(parentId);
            _folderTreeLoading.Remove(parentId);
            _folderTreeLoading.Remove(CloudFolderTree.StartupLoadingPlaceholderId);
            return;
        }

        // Values-light: do not stack IncludeValues with interactive listing / hydrate (1.0.93 FAIL).
        // ResolveRowName uses sync-meta / SyncMappings.CloudFolderName / hydrated listing Names;
        // CSF1: never lasting folder-{id} — short placeholder until hydrate ApplyHydratedNamesToFolderTree.
        var list = await _api.GetEntitiesAsync(
            new[] { parentId },
            includeValues: false,
            maxPages: CloudApiService.InteractiveListingMaxPages,
            pageSize: CloudApiService.InteractiveListingPageSize);

        var entities = (list ?? new List<GetEntitiesResult>())
            .Where(x => !_deletedRemoteIds.Contains(x.Id))
            .ToList();
        // UAM1: all cloud leaf names (files + folders) for LocalOnly file-debt under maps.
        var cloudLeafNames = entities
            .Select(x => CloudInteractiveListing.ResolveRowName(x, ResolveListingMetaName))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();
        var canonicalKids = new List<CloudFolderTree.Node>();
        foreach (var e in entities
                 .Where(x => CloudFolderTree.IsFolderTreeEntity(x.TypeEntityId, x.Code))
                 .OrderBy(x => CloudInteractiveListing.ResolveRowName(x, ResolveListingMetaName),
                     StringComparer.OrdinalIgnoreCase))
        {
            _folderTreeCodes[e.Id] = e.Code ?? CloudEntityCodes.CloudFolder;
            var incoming = CloudInteractiveListing.ResolveRowName(e, ResolveListingMetaName);
            _folderTreeNames.TryGetValue(e.Id, out var priorName);
            // Soft Only Soft Ready FIC1 Folder· Expand bind: keep Soft Ready human leaf when
            // values-light Ensure would stamp CSF1 placeholder — else union invents provisional
            // twin (Expand dY=19) while contents-aligned Mapped Guid stays leaf.
            var name = CloudFolderTree.PreferHumanFolderTreeName(
                priorName,
                incoming,
                e.Id,
                CloudInteractiveListing.IsSyntheticFolderUiLabel,
                CloudInteractiveListing.IsUnresolvedFolderPlaceholder);
            _folderTreeNames[e.Id] = name;
            canonicalKids.Add(new CloudFolderTree.Node(e.Id, name));
        }

        IReadOnlyList<CloudFolderTree.Node> folderKids = canonicalKids;
        // E9g: when loading canonical My Cloud, also pull folder kids from twin/non-canonical
        // known CloudRoots (self-MP Drive) so mapped orphans stay depth-0 stacked roots.
        if (ShouldOmitFolderTreeBrowseParent(parentId))
        {
            var twinOrphans = await LoadTwinCloudRootFolderOrphansAsync(parentId)
                .ConfigureAwait(true);
            folderKids = CloudFolderTree.MergeStackedFolderRoots(
                canonicalKids,
                twinOrphans,
                parentId,
                _knownCloudRootIds);
            // QSL1: unmapped NotesRootPaths as stacked depth-0 siblings (signed-in LastOpen ≠ My Cloud).
            folderKids = MergeUnmappedLocalRootTreeNodes(parentId, folderKids);
            // FTD2: empty My Cloud GetEntities must still paint SyncMapping roots (Android omitWrapper merge).
            if (folderKids.Count == 0)
            {
                var forcedKids = TryForceSoftReadyMappedTreeKids(parentId);
                if (forcedKids is { Count: > 0 })
                    folderKids = forcedKids;
            }

            foreach (var n in folderKids)
            {
                _folderTreeNames[n.Id] = n.Name;
                _folderTreeCodes.TryAdd(n.Id, CloudEntityCodes.CloudFolder);
            }
        }

        // MLC1: under-map soft-truncate exempt — still merge full cloud∪local kids; cap blanks only
        // non-under-map expands (ShouldBlankExpandForFolderCap).
        if (folderKids.Count > 0
            && _folderTreeFolderCount + folderKids.Count > CloudFolderTree.DefaultMaxFolders
            && !IsFolderTreeParentUnderMap(parentId))
        {
            folderKids = folderKids
                .Take(Math.Max(0, CloudFolderTree.DefaultMaxFolders - _folderTreeFolderCount))
                .ToList();
        }

        // CTD1: empty GetEntities mid Soft Ready/Sync must not blank E9g → collapse Folders panel.
        folderKids = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(priorKids, folderKids);
        // MLC1 Soft Ready honesty: non-empty Api must not drop prior provisional LocalOnly under-map kids.
        if (IsFolderTreeParentUnderMap(parentId))
        {
            folderKids = CloudFolderTree.MergePriorProvisionalLocalOnlyKids(
                priorKids,
                folderKids,
                CloudInteractiveListing.IsProvisionalLocalId);
        }

        // CTV1/MLC1: under a mapping, union local-disk folders + presence (reuse CML1 MergeMappedLocalUnion).
        // Runs even when cloud kids were soft-truncated at DefaultMaxFolders.
        folderKids = ApplyMappedLocalUnionToFolderTreeKids(parentId, folderKids, cloudLeafNames);

        // Soft Only Soft Ready live UT1 FIC1 contents-aligned + Folder· Expand bind (dY≤16):
        // EagerPrefetch/Ensure PreferIncoming can leave Expand on provisional neighbor (dY=19/56)
        // while contents-aligned Mapped Guid stays leaf — rebind human names, Dedup, Rehome, ForceStamp.
        if (CloudFolderTree.ShouldRestampSoftReadyExpandAfterUnderMapEnsure(
                IsFolderTreeParentUnderMap(parentId)))
        {
            folderKids = folderKids
                .Select(n =>
                {
                    if (n.Id == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(n.Id))
                        return n;
                    _folderTreeNames.TryGetValue(n.Id, out var cachedName);
                    var bound = CloudFolderTree.PreferHumanFolderTreeName(
                        cachedName,
                        n.Name,
                        n.Id,
                        CloudInteractiveListing.IsSyntheticFolderUiLabel,
                        CloudInteractiveListing.IsUnresolvedFolderPlaceholder);
                    if (!string.IsNullOrWhiteSpace(bound))
                        _folderTreeNames[n.Id] = bound;
                    return string.Equals(n.Name, bound, StringComparison.Ordinal)
                        ? n
                        : new CloudFolderTree.Node(n.Id, bound);
                })
                .ToList();
            folderKids = CloudFolderTree.DedupeFolderKidsPreferNonProvisionalByLeaf(
                    folderKids,
                    CloudInteractiveListing.IsProvisionalLocalId)
                .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            RehomeSoftReadyExpandKidsFromProvisionalTwins(
                priorKids, folderKids, new HashSet<Guid>(), new Queue<Guid>());
            ForceStampSoftReadyExpandKidsOntoMappedSiblings(
                parentId, folderKids, new HashSet<Guid>(), new Queue<Guid>());
        }

        // FTD2: Soft Ready keep-prior is Guid-only — drop mapped QSL1 twins and leftover
        // LocalOnly+cloud same-leaf rows after PreferIncoming / under-map union.
        folderKids = CoalesceCombinedFolderTreeKids(parentId, folderKids);

        _folderTreeFolderCount += folderKids.Count(
            n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id));
        _folderTreeChildren[parentId] = folderKids;
        _folderTreeLoaded.Add(parentId);
        _folderTreeLoading.Remove(parentId);
        _folderTreeLoading.Remove(CloudFolderTree.StartupLoadingPlaceholderId);
    }

    /// <summary>
    /// CTV1: resolve local mirror for a Folders-tree parent (mapped root, breadcrumb, cached
    /// directory, or walk up tree parents). NFR-SYNC-1 — missing path → false (caller continues).
    /// </summary>
    private bool TryGetFolderTreeLocalDirectory(Guid folderId, out string localDirectory)
    {
        localDirectory = null!;
        if (folderId == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(folderId))
            return false;

        if (_folderTreeLocalDirectory.TryGetValue(folderId, out var cached)
            && !string.IsNullOrWhiteSpace(cached))
        {
            localDirectory = cached;
            return true;
        }

        // QSL1: unmapped Notes root / nested local browse.
        if (TryResolveLocalOnlyDirectory(folderId, out var qslDir, out _, out _))
        {
            localDirectory = qslDir;
            _folderTreeLocalDirectory[folderId] = localDirectory;
            return true;
        }

        var selfMap = SyncMappings.FirstOrDefault(
            m => m.CloudFolderId == folderId && !string.IsNullOrWhiteSpace(m.LocalPath));
        if (selfMap != null)
        {
            localDirectory = selfMap.LocalPath;
            _folderTreeLocalDirectory[folderId] = localDirectory;
            return true;
        }

        if (CloudInteractiveListing.IsProvisionalLocalId(folderId)
            && _folderTreeLocalRelPath.TryGetValue(folderId, out var rel)
            && TryFindMapRootForRelativePath(rel, out var mapRoot, out var rootLocal))
        {
            localDirectory = string.IsNullOrEmpty(rel)
                ? rootLocal
                : Path.Combine(rootLocal, rel.Replace('/', Path.DirectorySeparatorChar));
            _folderTreeLocalDirectory[folderId] = localDirectory;
            _ = mapRoot;
            return true;
        }

        // FTD2: cold LastOpen CML1 provisional has no cached rel — recover from mapped disk.
        if (CloudInteractiveListing.IsProvisionalLocalId(folderId)
            && CloudMappingMirrorPaths.TryFindProvisionalMirror(
                folderId, SyncMappings, out _, out var provisionalDir, out var provisionalRel))
        {
            localDirectory = provisionalDir;
            _folderTreeLocalDirectory[folderId] = localDirectory;
            if (!string.IsNullOrWhiteSpace(provisionalRel))
                _folderTreeLocalRelPath[folderId] = provisionalRel;
            return true;
        }

        var breadcrumb = BreadcrumbPath.ToList();
        if (CloudMappingMirrorPaths.TryGetSyncedMirror(
                folderId, breadcrumb, SyncMappings, out _, out var fromBreadcrumb))
        {
            localDirectory = fromBreadcrumb;
            _folderTreeLocalDirectory[folderId] = localDirectory;
            return true;
        }

        if (TryFindFolderTreeParent(folderId, out var parentId)
            && TryGetFolderTreeLocalDirectory(parentId, out var parentLocal)
            && _folderTreeNames.TryGetValue(folderId, out var leaf)
            && !string.IsNullOrWhiteSpace(leaf))
        {
            localDirectory = Path.Combine(parentLocal, leaf);
            _folderTreeLocalDirectory[folderId] = localDirectory;
            return true;
        }

        return false;
    }

    private bool TryFindMapRootForRelativePath(
        string relativePath,
        out CloudSyncMapping mapRoot,
        out string rootLocal)
    {
        mapRoot = null!;
        rootLocal = null!;
        CloudSyncMapping? fallback = null;
        foreach (var m in SyncMappings)
        {
            if (string.IsNullOrWhiteSpace(m.LocalPath)) continue;
            fallback ??= m;
            try
            {
                var candidate = string.IsNullOrEmpty(relativePath)
                    ? m.LocalPath
                    : Path.Combine(
                        m.LocalPath,
                        relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(candidate))
                {
                    mapRoot = m;
                    rootLocal = m.LocalPath;
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                System.Diagnostics.Debug.WriteLine($"CTV1 map-root soft-fail: {ex.Message}");
            }
        }

        if (fallback == null) return false;
        mapRoot = fallback;
        rootLocal = fallback.LocalPath;
        return true;
    }

    private bool TryFindFolderTreeParent(Guid childId, out Guid parentId)
    {
        foreach (var kv in _folderTreeChildren)
        {
            if (kv.Value == null) continue;
            foreach (var n in kv.Value)
            {
                if (n.Id != childId) continue;
                parentId = kv.Key;
                return true;
            }
        }

        parentId = default;
        return false;
    }

    /// <summary>
    /// CTV1: map-relative prefix for provisional ids under <paramref name="folderId"/>.
    /// </summary>
    private string BuildFolderTreeMapRelPrefix(Guid folderId)
    {
        if (_folderTreeLocalRelPath.TryGetValue(folderId, out var stored)
            && !string.IsNullOrWhiteSpace(stored))
            return stored.Replace('\\', '/').Trim('/');

        if (!TryGetFolderTreeLocalDirectory(folderId, out var localDir))
            return "";

        var map = SyncMappings.FirstOrDefault(
            m => m.CloudFolderId == folderId && !string.IsNullOrWhiteSpace(m.LocalPath));
        if (map != null)
            return "";

        // Walk up to nearest mapped root and build name segments.
        var segments = new List<string>();
        var walk = folderId;
        for (var guard = 0; guard < CloudFolderTree.DefaultMaxDepth; guard++)
        {
            var self = SyncMappings.FirstOrDefault(
                m => m.CloudFolderId == walk && !string.IsNullOrWhiteSpace(m.LocalPath));
            if (self != null)
                break;
            if (!_folderTreeNames.TryGetValue(walk, out var name) || string.IsNullOrWhiteSpace(name))
            {
                // Fall back to path relative to any mapping LocalPath prefix.
                foreach (var m in SyncMappings)
                {
                    if (string.IsNullOrWhiteSpace(m.LocalPath)) continue;
                    try
                    {
                        var rel = Path.GetRelativePath(m.LocalPath, localDir);
                        if (!string.IsNullOrEmpty(rel)
                            && !rel.StartsWith("..", StringComparison.Ordinal)
                            && !Path.IsPathRooted(rel))
                            return rel.Replace('\\', '/').Trim('/');
                    }
                    catch
                    {
                        // Soft-fail path compare — try next mapping.
                    }
                }

                return "";
            }

            segments.Insert(0, name);
            if (!TryFindFolderTreeParent(walk, out walk))
                break;
        }

        return string.Join("/", segments).Trim('/');
    }

    /// <summary>
    /// CTV1/FPI1: under a mapping, merge local-disk folders into Folders-tree kids and stamp presence.
    /// Unmapped Api kids → CloudOnly tree chrome (FPI1). Missing LocalPath soft-fails empty local (NFR-SYNC-1).
    /// UAM1: stamp parent file-debt from LocalOnly files vs <paramref name="cloudLeafNames"/>.
    /// </summary>
    private IReadOnlyList<CloudFolderTree.Node> ApplyMappedLocalUnionToFolderTreeKids(
        Guid parentId,
        IReadOnlyList<CloudFolderTree.Node> cloudKids,
        IReadOnlyList<string>? cloudLeafNames = null)
    {
        cloudKids ??= Array.Empty<CloudFolderTree.Node>();
        if (!TryGetFolderTreeLocalDirectory(parentId, out var localDir)
            || !IsFolderTreeParentUnderMap(parentId))
        {
            _folderTreeFileDebt.Remove(parentId);
            foreach (var n in cloudKids)
            {
                if (CloudFolderTree.IsStartupLoadingPlaceholder(n.Id)) continue;
                // FPI1: unmapped cloud folder → Cloud chrome (not blank Unknown).
                if (IsFolderSynced(n.Id))
                {
                    _folderTreePresence[n.Id] = CloudInteractiveListing.CloudPresenceKind.Both;
                    _folderTreeUnderMap.Add(n.Id);
                }
                else if (QuickStoreLocalRoot.IsLocalBrowseId(n.Id))
                {
                    _folderTreePresence[n.Id] = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
                    _folderTreeUnderMap.Remove(n.Id);
                }
                else
                {
                    // FPI2: Soft Ready / Api refresh must not Cloud-stamp a prior LocalOnly row.
                    _folderTreePresence.TryGetValue(n.Id, out var prior);
                    _folderTreePresence[n.Id] = CloudInteractiveListing.CoalesceFolderTreePresence(
                        prior,
                        CloudInteractiveListing.CloudPresenceKind.CloudOnly,
                        isLocalBrowseId: false);
                    if (_folderTreePresence[n.Id] != CloudInteractiveListing.CloudPresenceKind.LocalOnly)
                        _folderTreeUnderMap.Remove(n.Id);
                }
            }

            return cloudKids;
        }

        var localKids = CloudInteractiveListing.TryListLocalChildren(localDir);
        StampFolderTreeFileDebt(
            parentId,
            localKids,
            cloudLeafNames ?? cloudKids.Select(n => n.Name));
        var mapRelPrefix = BuildFolderTreeMapRelPrefix(parentId);
        var union = CloudInteractiveListing.MergeMappedLocalFolderTreeKids(
            cloudKids
                .Where(n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id))
                .Select(n => (n.Id, n.Name))
                .ToList(),
            localKids,
            mapRelPrefix);

        // Keep CTS1 Loading placeholder if PreferIncoming left it as the only prior chrome.
        var placeholders = cloudKids
            .Where(n => CloudFolderTree.IsStartupLoadingPlaceholder(n.Id))
            .ToList();

        var result = new List<CloudFolderTree.Node>(union.Count + placeholders.Count);
        result.AddRange(placeholders);
        foreach (var row in union)
        {
            _folderTreeNames[row.Id] = row.Name;
            _folderTreeCodes.TryAdd(row.Id, CloudEntityCodes.CloudFolder);
            _folderTreePresence[row.Id] = row.Presence;
            _folderTreeUnderMap.Add(row.Id);
            if (!string.IsNullOrWhiteSpace(row.LocalRelativePath))
                _folderTreeLocalRelPath[row.Id] = row.LocalRelativePath!;
            var childLocal = Path.Combine(localDir, row.Name);
            _folderTreeLocalDirectory[row.Id] = childLocal;
            result.Add(new CloudFolderTree.Node(row.Id, row.Name));
        }

        // Also stamp mapped root LocalPath for cloud-only/both kids already known as mappings.
        foreach (var n in result)
        {
            var map = SyncMappings.FirstOrDefault(
                m => m.CloudFolderId == n.Id && !string.IsNullOrWhiteSpace(m.LocalPath));
            if (map != null)
                _folderTreeLocalDirectory[n.Id] = map.LocalPath;
        }

        // FTM1 Incomplete→complete: after under-map union for a SyncMapping parent, parent chrome
        // is Mapped (Both) — Soft Ready Soft Only may have left Unknown gray until this Ensure.
        if (IsFolderSynced(parentId))
        {
            _folderTreePresence[parentId] = CloudInteractiveListing.CloudPresenceKind.Both;
            _folderTreeUnderMap.Add(parentId);
        }

        return result;
    }

    /// <summary>True when parent is a SyncMapping root, under a map, or provisional local-only.</summary>
    private bool IsFolderTreeParentUnderMap(Guid parentId)
    {
        if (parentId == Guid.Empty) return false;
        if (IsFolderSynced(parentId)) return true;
        if (CloudInteractiveListing.IsProvisionalLocalId(parentId)) return true;
        if (_folderTreeUnderMap.Contains(parentId)) return true;
        return false;
    }

    /// <summary>QSL1/FPI1: expand unmapped local-only tree — nested folders stamp Local chrome.</summary>
    private IReadOnlyList<CloudFolderTree.Node> BuildQuickStoreLocalOnlyFolderTreeKids(Guid parentId)
    {
        if (!TryResolveLocalOnlyDirectory(parentId, out var localDir, out var rootPath, out var relPrefix))
            return Array.Empty<CloudFolderTree.Node>();

        var localKids = CloudInteractiveListing.TryListLocalChildren(localDir);
        var result = new List<CloudFolderTree.Node>();
        foreach (var kid in localKids.Where(k => k.IsFolder))
        {
            var rel = string.IsNullOrEmpty(relPrefix) ? kid.LeafName : relPrefix + "/" + kid.LeafName;
            var id = QuickStoreLocalRoot.ChildId(rootPath, rel);
            _folderTreeNames[id] = kid.LeafName;
            _folderTreeCodes.TryAdd(id, CloudEntityCodes.CloudFolder);
            _folderTreePresence[id] = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
            _folderTreeUnderMap.Remove(id);
            _folderTreeLocalDirectory[id] = Path.Combine(localDir, kid.LeafName);
            result.Add(new CloudFolderTree.Node(id, kid.LeafName));
        }

        return result;
    }

    /// <summary>CTV1: expand a provisional local-only tree folder — nested local folders only.</summary>
    private IReadOnlyList<CloudFolderTree.Node> BuildMappedLocalOnlyFolderTreeKids(Guid parentId)
    {
        if (!TryGetFolderTreeLocalDirectory(parentId, out var localDir))
            return Array.Empty<CloudFolderTree.Node>();

        var localKids = CloudInteractiveListing.TryListLocalChildren(localDir);
        // UAM1: provisional LocalOnly tree has no cloud kids — any local file is file-debt.
        StampFolderTreeFileDebt(parentId, localKids, cloudLeafNames: Array.Empty<string>());
        var mapRelPrefix = BuildFolderTreeMapRelPrefix(parentId);
        var union = CloudInteractiveListing.MergeMappedLocalFolderTreeKids(
            Array.Empty<(Guid, string)>(),
            localKids,
            mapRelPrefix);

        var result = new List<CloudFolderTree.Node>(union.Count);
        foreach (var row in union)
        {
            _folderTreeNames[row.Id] = row.Name;
            _folderTreeCodes.TryAdd(row.Id, CloudEntityCodes.CloudFolder);
            _folderTreePresence[row.Id] = row.Presence;
            _folderTreeUnderMap.Add(row.Id);
            if (!string.IsNullOrWhiteSpace(row.LocalRelativePath))
                _folderTreeLocalRelPath[row.Id] = row.LocalRelativePath!;
            _folderTreeLocalDirectory[row.Id] = Path.Combine(localDir, row.Name);
            result.Add(new CloudFolderTree.Node(row.Id, row.Name));
        }

        return result;
    }

    /// <summary>
    /// Best-effort GetEntities under each twin known CloudRoot (≠ browse parent). Soft connectivity
    /// failures skip that twin; never Delete. Used only for E9g stacked paint under My Cloud.
    /// </summary>
    private async Task<IReadOnlyList<CloudFolderTree.Node>> LoadTwinCloudRootFolderOrphansAsync(
        Guid browseParentId)
    {
        var twinRoots = CloudFolderTree.TwinCloudRootIdsForStackedMerge(
            browseParentId, _knownCloudRootIds);
        if (twinRoots.Count == 0)
            return Array.Empty<CloudFolderTree.Node>();

        var orphans = new List<CloudFolderTree.Node>();
        foreach (var twinId in twinRoots)
        {
            try
            {
                var list = await _api.GetEntitiesAsync(
                    new[] { twinId },
                    includeValues: false,
                    maxPages: CloudApiService.InteractiveListingMaxPages,
                    pageSize: CloudApiService.InteractiveListingPageSize)
                    .ConfigureAwait(true);
                foreach (var e in (list ?? new List<GetEntitiesResult>())
                         .Where(x => !_deletedRemoteIds.Contains(x.Id))
                         .Where(x => CloudFolderTree.IsFolderTreeEntity(x.TypeEntityId, x.Code)))
                {
                    var name = CloudInteractiveListing.ResolveRowName(e, ResolveListingMetaName);
                    orphans.Add(new CloudFolderTree.Node(e.Id, name));
                }
            }
            catch (Exception ex) when (ApiExceptionHelper.IsExpectedConnectivityFailure(ex))
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        return orphans;
    }

    /// <summary>
    /// After E10 delete: drop tombstoned ids from Folders tree cache so KeepChildrenAcrossRefresh
    /// / Soft Ready seed cannot keep a deleted row visible beside an emptied list.
    /// </summary>
    private void PurgeDeletedFromFolderTree(IReadOnlyCollection<Guid> deletedIds)
    {
        if (deletedIds == null || deletedIds.Count == 0) return;
        var set = deletedIds as HashSet<Guid> ?? deletedIds.ToHashSet();
        var touched = false;
        foreach (var id in set)
        {
            if (_folderTreeNames.Remove(id)) touched = true;
            if (_folderTreeCodes.Remove(id)) touched = true;
            if (_folderTreePresence.Remove(id)) touched = true;
            if (_folderTreeLocalDirectory.Remove(id)) touched = true;
            if (_folderTreeLocalRelPath.Remove(id)) touched = true;
            if (_folderTreeExpanded.Remove(id)) touched = true;
            if (_folderTreeLoaded.Remove(id)) touched = true;
            if (_folderTreeLoading.Remove(id)) touched = true;
            if (_folderTreeChildren.Remove(id)) touched = true;
        }

        var parents = _folderTreeChildren.Keys.ToList();
        foreach (var parentId in parents)
        {
            var kids = _folderTreeChildren[parentId];
            if (kids == null || kids.Count == 0) continue;
            var kept = kids.Where(n => !set.Contains(n.Id)).ToList();
            if (kept.Count == kids.Count) continue;
            _folderTreeChildren[parentId] = kept;
            _folderTreeFolderCount = Math.Max(0, _folderTreeFolderCount - (kids.Count - kept.Count));
            touched = true;
        }

        if (touched)
            RebuildFolderTreeRows();
    }

    /// <summary>
    /// Listing IncludeValues hydrate updates the contents panel but historically never touched
    /// <see cref="_folderTreeNames"/>. Push non-synthetic folder Names into the tree cache
    /// and refresh breadcrumb trail / Entity header titles (CSF1).
    /// </summary>
    private void ApplyHydratedNamesToFolderTree(IEnumerable<CloudItemViewModel> items)
    {
        var human = items
            .Where(i => i.IsFolder && !string.IsNullOrWhiteSpace(i.Name))
            .Where(i => !CloudInteractiveListing.IsSyntheticFolderUiLabel(i.Id, i.Name)
                        && !CloudInteractiveListing.IsUnresolvedFolderPlaceholder(i.Id, i.Name))
            .Select(i => (i.Id, i.Name.Trim()))
            .ToList();
        if (human.Count == 0) return;

        if (CloudFolderTree.ApplyHumanNames(_folderTreeNames, _folderTreeChildren, human))
            RebuildFolderTreeRows();
        ApplyHydratedNamesToBreadcrumbsAndHeader(human);
    }

    /// <summary>CSF1: replace residual synthetic/placeholder crumbs + CurrentEntity after hydrate.</summary>
    private void ApplyHydratedNamesToBreadcrumbsAndHeader(IReadOnlyList<(Guid Id, string Name)> human)
    {
        var map = new Dictionary<Guid, string>();
        foreach (var (id, name) in human)
        {
            if (id == Guid.Empty || string.IsNullOrWhiteSpace(name)) continue;
            map[id] = name;
        }

        if (map.Count == 0) return;

        var crumbsChanged = false;
        foreach (var crumb in BreadcrumbPath)
        {
            if (!map.TryGetValue(crumb.Id, out var name)) continue;
            if (string.Equals(crumb.Name, name, StringComparison.Ordinal)) continue;
            crumb.Name = name;
            crumbsChanged = true;
        }

        if (crumbsChanged)
            OnPropertyChanged(nameof(HeaderTitle));

        if (CurrentEntity is { IsFolder: true } cur
            && map.TryGetValue(cur.Id, out var entityName)
            && !string.Equals(cur.Name, entityName, StringComparison.Ordinal))
        {
            CurrentEntity = cur with { Name = entityName };
            OnPropertyChanged(nameof(HeaderTitle));
        }
    }

    private void RebuildFolderTreeRows()
    {
        // SMP1 Phase 2: next status update starts only after the previous completes.
        FolderTreeStatusCadence.Run(
            ref _folderTreeStatusBusy,
            ref _folderTreeStatusQueued,
            RebuildFolderTreeRowsCore);
    }

    private void RebuildFolderTreeRowsCore()
    {
        if (_folderTreeRootId is not { } treeRoot || treeRoot == Guid.Empty)
        {
            if (FolderTreeRows.Count > 0)
            {
                // FTI1: empty root may drop painted rows; still no whole-tree Clear rewrite.
                FolderTreeRowPatch.ReconcileById(
                    FolderTreeRows,
                    Array.Empty<Guid>(),
                    r => r.Id,
                    id => new CloudFolderTreeRowViewModel { Id = id });
                OnPropertyChanged(nameof(ShowFolderTree));
                NotifyCompactChromeChanged();
            }
            return;
        }

        var selected = CloudFolderTree.SelectedFolderId(
            IsFileOpen,
            CurrentEntity?.Id,
            CurrentEntity?.ParentId);
        // LCO2: filter kids by presence before DFS so tree + contents share the same look.
        var childrenForLook = ProjectFolderTreeChildrenForLook();
        IReadOnlyList<CloudFolderTree.VisibleRow> visible;
        if (ShouldOmitFolderTreeBrowseParent(treeRoot))
        {
            // E9g: My Cloud children as sequential depth-0 stacked trees (no wrapper row).
            visible = CloudFolderTree.ProjectVisibleStackedChildren(
                treeRoot,
                childrenForLook,
                _folderTreeExpanded,
                _folderTreeLoaded,
                selected,
                _folderTreeLoading);
        }
        else
        {
            var rootName = _folderTreeNames.GetValueOrDefault(treeRoot, "Cloud");
            visible = CloudFolderTree.ProjectVisible(
                new CloudFolderTree.Node(treeRoot, rootName),
                childrenForLook,
                _folderTreeExpanded,
                _folderTreeLoaded,
                selected,
                _folderTreeLoading);
        }

        // FTV1: empty projection must not wipe lasting paint — mid Sync/Soft Ready zero-row
        // must not flip ShowFolderTree=false on wide. ClearFolderTree still wipes.
        var refreshOrBusy = _folderTreeRefreshRunning
            || _folderTreeLoading.Count > 0
            || CloudBigFolderOpControl.IsCancellableBusyStatus(StatusText);
        if (CloudFolderTree.ShouldRetainPaintedFolderTreeRows(
                FolderTreeRows.Select(r => r.Id),
                visible.Count,
                refreshOrBusy))
        {
            return;
        }

        if (visible.Count == 0)
        {
            FolderTreeRowPatch.ReconcileById(
                FolderTreeRows,
                Array.Empty<Guid>(),
                r => r.Id,
                id => new CloudFolderTreeRowViewModel { Id = id });
            OnPropertyChanged(nameof(ShowFolderTree));
            NotifyCompactChromeChanged();
            return;
        }

        var stamped = new List<(CloudFolderTree.VisibleRow Row,
            CloudInteractiveListing.CloudPresenceKind Presence, bool UnderMap)>(visible.Count);
        foreach (var row in visible)
        {
            StampFolderTreePresenceForVisibleRow(row.Id);
            _folderTreePresence.TryGetValue(row.Id, out var presence);
            // LNA1: provisional / QSL1 local-browse ids are NOT underSyncMap by id alone —
            // PropagateUnderSyncMapByDepth inherits real map ancestry; listing stamp owns under-map kids.
            var underMap = _folderTreeUnderMap.Contains(row.Id) || IsFolderSynced(row.Id);
            stamped.Add((row, presence, underMap));
        }

        // SNL1: nested kids under a Mapped/synced ancestor inherit UnderSyncMap (never yellow Local).
        var depths = stamped.Select(s => s.Row.Depth).ToList();
        var underPropagated = CloudInteractiveListing.PropagateUnderSyncMapByDepth(
            depths,
            stamped.Select(s => s.UnderMap).ToList());

        var baseChrome = new CloudInteractiveListing.FolderTreeChromeKind[stamped.Count];
        for (var i = 0; i < stamped.Count; i++)
        {
            baseChrome[i] = CloudInteractiveListing.ResolveFolderTreeChrome(
                stamped[i].Presence, underPropagated[i]);
        }

        var rolled = CloudInteractiveListing.ApplyFolderTreeChromeRollup(depths, baseChrome);

        IEnumerable<Guid>? FolderTreeKidsOf(Guid childId) =>
            _folderTreeChildren.TryGetValue(childId, out var kids)
                ? kids
                    .Where(n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id))
                    .Select(n => n.Id)
                : null;

        CloudInteractiveListing.FolderTreeChromeKind FolderTreeBaseChromeOf(Guid childId)
        {
            _folderTreePresence.TryGetValue(childId, out var presence);
            var under = _folderTreeUnderMap.Contains(childId) || IsFolderSynced(childId);
            return CloudInteractiveListing.ResolveFolderTreeChrome(presence, under);
        }

        // FSC1: collapsed not-synced kids are absent from visible DFS — still roll Mapped→red.
        for (var i = 0; i < rolled.Length; i++)
        {
            rolled[i] = CloudInteractiveListing.ApplyCachedChromeRollupIfMapped(
                rolled[i],
                stamped[i].Row.Id,
                FolderTreeKidsOf,
                FolderTreeBaseChromeOf);
        }

        // UAM1: self LocalOnly-under-map OR stamped debt (files+folders, ancestor-expanded)
        // OR cached collapsed descendants; then OR rollup across visible depths.
        var debtIds = ResolveFolderTreeSyncAttentionDebtIds();
        var selfAttention = new bool[stamped.Count];
        for (var i = 0; i < stamped.Count; i++)
        {
            var rowId = stamped[i].Row.Id;
            selfAttention[i] =
                CloudInteractiveListing.NeedsSyncAttention(stamped[i].Presence, underPropagated[i])
                || debtIds.Contains(rowId)
                || CloudInteractiveListing.HasCachedDescendantSyncAttention(
                    rowId,
                    FolderTreeKidsOf,
                    childId =>
                    {
                        _folderTreePresence.TryGetValue(childId, out var presence);
                        // LNA1: provisional id alone ≠ underSyncMap for NeedsSyncAttention.
                        var under = _folderTreeUnderMap.Contains(childId) || IsFolderSynced(childId);
                        return CloudInteractiveListing.NeedsSyncAttention(presence, under)
                               || debtIds.Contains(childId);
                    });
        }

        var attention = CloudInteractiveListing.ApplySyncAttentionRollup(depths, selfAttention);

        // FTI1 / AT-FTI1-2: keep unchanged row VM instances; insert/remove/move changed children.
        var nextIds = new Guid[stamped.Count];
        for (var i = 0; i < stamped.Count; i++)
            nextIds[i] = stamped[i].Row.Id;
        FolderTreeRowPatch.ReconcileById(
            FolderTreeRows,
            nextIds,
            r => r.Id,
            id => new CloudFolderTreeRowViewModel { Id = id });

        for (var i = 0; i < stamped.Count; i++)
        {
            var (row, presence, _) = stamped[i];
            var resolved = baseChrome[i];
            var painted = rolled[i];
            var kept = FolderTreeRows[i];
            kept.Id = row.Id;
            kept.Name = row.Name;
            kept.Depth = row.Depth;
            kept.IsSelected = row.Selected;
            kept.IsExpanded = row.IsExpanded;
            kept.CanExpand = row.CanExpand;
            kept.IsLoading = row.IsLoading;
            kept.Presence = presence;
            kept.UnderSyncMap = underPropagated[i];
            kept.ChromeRollup = painted != resolved ? painted : null;
            kept.FolderContentKind = CachedFolderTreeContentKind(row.Id);
            // LNA1: Local chrome ⇒ never bang (gate after debt/rollup).
            kept.ShowSyncAttention = CloudInteractiveListing.ShowSyncAttentionForResolvedChrome(
                painted, attention[i]);
        }

        OnPropertyChanged(nameof(ShowFolderTree));
        NotifyCompactChromeChanged();
    }

    /// <summary>
    /// LCO2: presence-filter folder-tree kids before DFS projection (Combined = identity).
    /// Startup placeholders always kept so ▸ loading chrome stays honest.
    /// </summary>
    private IReadOnlyDictionary<Guid, IReadOnlyList<CloudFolderTree.Node>> ProjectFolderTreeChildrenForLook()
    {
        if (FolderLookMode == FolderLookMode.Combined)
            return _folderTreeChildren;

        var projected = new Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>>(_folderTreeChildren.Count);
        foreach (var (parent, kids) in _folderTreeChildren)
        {
            if (kids is null || kids.Count == 0)
            {
                projected[parent] = kids ?? Array.Empty<CloudFolderTree.Node>();
                continue;
            }

            var filtered = new List<CloudFolderTree.Node>(kids.Count);
            for (var i = 0; i < kids.Count; i++)
            {
                var kid = kids[i];
                if (CloudFolderTree.IsStartupLoadingPlaceholder(kid.Id)
                    || CloudLookFilter.IsVisible(
                        CloudLookFilter.ResolveMappedLookPresence(
                            _folderTreePresence.TryGetValue(kid.Id, out var presence)
                                ? presence
                                : CloudInteractiveListing.CloudPresenceKind.Unknown,
                            _folderTreePresence.ContainsKey(kid.Id) ? presence : null,
                            kid.Id != Guid.Empty
                                && !CloudInteractiveListing.IsProvisionalLocalId(kid.Id)
                                && !QuickStoreLocalRoot.IsLocalBrowseId(kid.Id)),
                        FolderLookMode))
                {
                    filtered.Add(kid);
                }
            }

            projected[parent] = filtered;
        }

        return projected;
    }

    /// <summary>
    /// FPI1: ensure visible stacked roots have Local / Cloud / Mapped chrome before paint.
    /// </summary>
    private void StampFolderTreePresenceForVisibleRow(Guid id)
    {
        if (id == Guid.Empty || CloudFolderTree.IsStartupLoadingPlaceholder(id)) return;

        if (QuickStoreLocalRoot.IsLocalBrowseId(id))
        {
            _folderTreePresence[id] = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
            _folderTreeUnderMap.Remove(id);
            return;
        }

        if (IsFolderSynced(id))
        {
            _folderTreeUnderMap.Add(id);
            // FSC1 Soft Ready Soft Only + FTM1 complete: SyncMapping Soft Ready Soft Only is known
            // Mapped (Both). Incomplete gray is for under-map Unknown kids (ResolveFolderTreeChrome),
            // not for Soft Ready Soft Only roots stuck Unknown forever after Soft Ready seed.
            // Keep LocalOnly (UAM1 bang / MappedNotSynced honesty under map).
            if (!_folderTreePresence.TryGetValue(id, out var cur)
                || cur == CloudInteractiveListing.CloudPresenceKind.Unknown
                || cur == CloudInteractiveListing.CloudPresenceKind.CloudOnly)
            {
                _folderTreePresence[id] = CloudInteractiveListing.CloudPresenceKind.Both;
            }
            return;
        }

        // UAM1 AT-UAM1-3 + LNA1: provisional ⇒ LocalOnly presence (Soft Ready Both must not hide
        // bang when already under a sync map via listing stamp). Do not invent underSyncMap from
        // provisional id alone — yellow Local chrome is correct when not under a map.
        if (CloudInteractiveListing.IsProvisionalLocalId(id))
        {
            _folderTreePresence[id] = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
            return;
        }

        if (_folderTreePresence.ContainsKey(id)
            && _folderTreePresence[id] != CloudInteractiveListing.CloudPresenceKind.Unknown
            && !UiLocalDbSyncLds1.ShouldRecalcStoredChromeOnPaint(storeHasField: true))
        {
            return;
        }

        if (!_folderTreePresence.ContainsKey(id)
            || _folderTreePresence[id] == CloudInteractiveListing.CloudPresenceKind.Unknown)
        {
            // Unmapped Api / Soft Ready cloud folder at depth-0.
            _folderTreePresence[id] = CloudInteractiveListing.CloudPresenceKind.CloudOnly;
            _folderTreeUnderMap.Remove(id);
        }
    }

    private void ResetFolderTreeCache()
    {
        _folderTreeChildren.Clear();
        _folderTreeNames.Clear();
        _folderTreePresence.Clear();
        _folderTreeUnderMap.Clear();
        _folderTreeFileDebt.Clear();
        _folderTreeLocalDirectory.Clear();
        _folderTreeLocalRelPath.Clear();
        _folderTreeExpanded.Clear();
        _folderTreeLoaded.Clear();
        _folderTreeLoading.Clear();
        _folderTreeContentKind.Clear();
        _folderTreeContentKindFillQueued.Clear();
        _folderTreeFolderCount = 0;
    }

    private void ClearFolderTree()
    {
        if (FolderTreeRows.Count == 0 && _folderTreeRootId == null) return;
        FolderTreeRows.Clear();
        _folderTreeRootId = null;
        ResetFolderTreeCache();
        OnPropertyChanged(nameof(ShowFolderTree));
        NotifyCompactChromeChanged();
    }
}

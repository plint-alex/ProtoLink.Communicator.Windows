using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel
{
    private Guid? _photosLibraryId;
    private Guid? _folderTreeRootId;
    private readonly Dictionary<Guid, string> _folderTreeCodes = new();
    private readonly Dictionary<Guid, IReadOnlyList<CloudFolderTree.Node>> _folderTreeChildren = new();
    private readonly Dictionary<Guid, string> _folderTreeNames = new();
    private readonly HashSet<Guid> _folderTreeExpanded = new();
    private readonly HashSet<Guid> _folderTreeLoaded = new();
    private readonly HashSet<Guid> _folderTreeLoading = new();
    private int _folderTreeFolderCount;
    private int _folderTreeRefreshGeneration;
    private bool _folderTreeRefreshRunning;
    private bool _folderTreeRefreshQueued;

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

        if (!row.CanExpand && !_folderTreeLoaded.Contains(row.Id))
            return;

        // Commit expand intent before await so overlapping RefreshFolderTreeAsync cannot
        // snapshot-wipe this row after load settles (1.0.97 expand→load→collapse regress).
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

        var rootId = CloudFolderTree.PickTreeRootId(
            crumbMeta,
            _photosLibraryId,
            CloudVirtualNodes.IsVirtual);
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
                _folderTreeLoaded.Clear();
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
                if (_folderTreeLoaded.Contains(id)) continue;
                if (!await TryEnsureFolderTreeChildrenLoadedAsync(id))
                    continue; // soft-fail: leave unloaded; expand set stays for retry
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

        var treeRoot = CloudFolderTree.ResolveListingSoftFailStubRootId(
            crumbMeta,
            _photosLibraryId,
            listed,
            _myCloudRootId,
            CloudVirtualNodes.IsVirtual);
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
    /// </summary>
    private void TryPaintFolderTreeAsap()
    {
        if (ListedFolderId is not { } listed || CloudVirtualNodes.IsVirtual(listed))
            return;

        // CTF1: keep last-good real folder rows; replace Loading-only chrome when Soft Ready arrives.
        if (!CloudFolderTree.ShouldSeedFolderTreeAsap(FolderTreeRows.Select(r => r.Id)))
            return;

        EnsureFolderTreeChromeOnListingSoftFail();
        if (_folderTreeRootId is not { } root || root == Guid.Empty)
            return;

        var seed = CollectLocalFolderTreeSeedItems(root, listed);
        if (seed.Count > 0)
        {
            ApplyFolderTreeSeedNodes(root, seed);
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
        // CTF1: Soft Ready after listing Ready must not inject mapping orphans into a stable tree.
        if (!CloudFolderTree.ShouldSeedFolderTreeAsap(FolderTreeRows.Select(r => r.Id)))
            return;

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
        }
        else
        {
            // Nested LastOpen (empty/Loading chrome): seed tree root from Soft Ready / disk / mappings.
            fromItems = CollectLocalFolderTreeSeedItems(root, listedFolderId);
        }

        if (fromItems.Count == 0)
            return;

        ApplyFolderTreeSeedNodes(root, fromItems);
    }

    private IReadOnlyList<CloudFolderTree.Node> CollectLocalFolderTreeSeedItems(
        Guid treeRootId,
        Guid listedFolderId)
    {
        var soft = TryBuildSoftReadyItems(treeRootId);
        if (soft is { Count: > 0 })
        {
            return CloudFolderTree.BuildFolderNodesFromListingRows(
                soft.Where(i => !i.IsVirtualEntry).Select(i => (i.Id, i.Name, i.IsFolder)));
        }

        var fromDisk = TryBuildFolderNodesFromListingDisk(treeRootId);
        if (fromDisk.Count > 0)
            return fromDisk;

        if (listedFolderId == treeRootId && Items.Count > 0)
        {
            return CloudFolderTree.BuildFolderNodesFromListingRows(
                Items.Where(i => !i.IsVirtualEntry).Select(i => (i.Id, i.Name, i.IsFolder)));
        }

        return Array.Empty<CloudFolderTree.Node>();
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
        var folderKids = CloudFolderTree.MergeStackedFolderRoots(
            fromItems,
            priorKids,
            root,
            _knownCloudRootIds);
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
        // Soft Ready / disk seed is provisional — do not mark Loaded so RefreshFolderTree
        // still fetches values-light kids (and replaces Loading).
        _folderTreeLoaded.Remove(root);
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
        if (_folderTreeLoaded.Contains(parentId)) return;
        if (_folderTreeFolderCount >= CloudFolderTree.DefaultMaxFolders)
        {
            _folderTreeChildren[parentId] = Array.Empty<CloudFolderTree.Node>();
            _folderTreeLoaded.Add(parentId);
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

        // Same-root refresh keeps prior kids until replace — drop their count before re-add.
        _folderTreeChildren.TryGetValue(parentId, out var priorKids);
        if (priorKids != null)
            _folderTreeFolderCount = Math.Max(0, _folderTreeFolderCount - priorKids.Count);

        var canonicalKids = new List<CloudFolderTree.Node>();
        foreach (var e in (list ?? new List<GetEntitiesResult>())
                 .Where(x => !_deletedRemoteIds.Contains(x.Id))
                 .Where(x => CloudFolderTree.IsFolderTreeEntity(x.TypeEntityId, x.Code))
                 .OrderBy(x => CloudInteractiveListing.ResolveRowName(x, ResolveListingMetaName),
                     StringComparer.OrdinalIgnoreCase))
        {
            _folderTreeCodes[e.Id] = e.Code ?? CloudEntityCodes.CloudFolder;
            var name = CloudInteractiveListing.ResolveRowName(e, ResolveListingMetaName);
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
            foreach (var n in folderKids)
            {
                _folderTreeNames[n.Id] = n.Name;
                _folderTreeCodes.TryAdd(n.Id, CloudEntityCodes.CloudFolder);
            }
        }

        if (folderKids.Count > 0
            && _folderTreeFolderCount + folderKids.Count > CloudFolderTree.DefaultMaxFolders)
        {
            folderKids = folderKids
                .Take(Math.Max(0, CloudFolderTree.DefaultMaxFolders - _folderTreeFolderCount))
                .ToList();
        }

        // CTD1: empty GetEntities mid Soft Ready/Sync must not blank E9g → collapse Folders panel.
        folderKids = CloudFolderTree.PreferIncomingFolderKidsOrKeepPrior(priorKids, folderKids);

        _folderTreeFolderCount += folderKids.Count(
            n => !CloudFolderTree.IsStartupLoadingPlaceholder(n.Id));
        _folderTreeChildren[parentId] = folderKids;
        _folderTreeLoaded.Add(parentId);
        _folderTreeLoading.Remove(parentId);
        _folderTreeLoading.Remove(CloudFolderTree.StartupLoadingPlaceholderId);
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
    /// and refresh path-strip / Entity header crumbs (CSF1).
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
            SyncPathStripBreadcrumbs();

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
        if (_folderTreeRootId is not { } treeRoot || treeRoot == Guid.Empty)
        {
            if (FolderTreeRows.Count > 0)
            {
                FolderTreeRows.Clear();
                OnPropertyChanged(nameof(ShowFolderTree));
                NotifyCompactChromeChanged();
            }
            return;
        }

        var selected = CloudFolderTree.SelectedFolderId(
            IsFileOpen,
            CurrentEntity?.Id,
            CurrentEntity?.ParentId);
        IReadOnlyList<CloudFolderTree.VisibleRow> visible;
        if (ShouldOmitFolderTreeBrowseParent(treeRoot))
        {
            // E9g: My Cloud children as sequential depth-0 stacked trees (no wrapper row).
            visible = CloudFolderTree.ProjectVisibleStackedChildren(
                treeRoot,
                _folderTreeChildren,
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
                _folderTreeChildren,
                _folderTreeExpanded,
                _folderTreeLoaded,
                selected,
                _folderTreeLoading);
        }

        FolderTreeRows.Clear();
        foreach (var row in visible)
        {
            FolderTreeRows.Add(new CloudFolderTreeRowViewModel
            {
                Id = row.Id,
                Name = row.Name,
                Depth = row.Depth,
                IsSelected = row.Selected,
                IsExpanded = row.IsExpanded,
                CanExpand = row.CanExpand,
                IsLoading = row.IsLoading
            });
        }

        OnPropertyChanged(nameof(ShowFolderTree));
        NotifyCompactChromeChanged();
    }

    private void ResetFolderTreeCache()
    {
        _folderTreeChildren.Clear();
        _folderTreeNames.Clear();
        _folderTreeExpanded.Clear();
        _folderTreeLoaded.Clear();
        _folderTreeLoading.Clear();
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

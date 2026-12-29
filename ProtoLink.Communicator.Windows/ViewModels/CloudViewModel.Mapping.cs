using System.Collections.Generic;
using System.IO;
using System.Linq;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Dialogs;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel
{
    public bool IsFolderSynced(Guid folderId) => SyncMappings.Any(m => m.CloudFolderId == folderId);

    /// <summary>LFB1 AT-LFB1-6: mapped Sync file bytes. Default on.</summary>
    public bool SyncFileBytesEnabled
    {
        get => _syncFileBytesEnabled;
        set
        {
            if (_syncFileBytesEnabled == value) return;
            _syncFileBytesEnabled = value;
            OnPropertyChanged();
            var settings = _settingsService.LoadSettings();
            settings.SyncFileBytesEnabled = value;
            _settingsService.SaveSettings(settings);
        }
    }

    /// <summary>
    /// QSL1: Add local folder (local-only root) — unsigned OK; hide Shared browse-only only.
    /// </summary>
    public bool ShowAddLocalFolderCta =>
        MapLocalFolderCta.ShouldShowAddLocal(ShowSharedBrowseOnlyHint);

    /// <summary>
    /// E6 Map hub CTA (AT-MAP-1 + affordance when mapped) — not Shared browse-only (AT-MAP-5).
    /// </summary>
    public bool ShowMapLocalFolderCta =>
        MapLocalFolderCta.ShouldShowMap(
            _authService.IsAuthenticated,
            ShowSharedBrowseOnlyHint,
            IsCloudHubListing,
            CanMutateListedFolder,
            IsInsideMappedTree);

    private bool IsInsideMappedTree =>
        BreadcrumbPath.Any(b => IsFolderSynced(b.Id))
        || (CurrentEntity is { IsFolder: true } e && IsFolderSynced(e.Id));

    public string AddLocalFolderCtaLabel =>
        MapLocalFolderStrings.AddLocalOnlyCta(_settingsService.LoadSettings().UiLanguage);

    public string AddLocalFolderAutomationName =>
        MapLocalFolderStrings.AddLocalOnlyAutomationName(_settingsService.LoadSettings().UiLanguage);

    public string MapLocalFolderCtaLabel =>
        MapLocalFolderStrings.HubCta(_settingsService.LoadSettings().UiLanguage);

    public string MapLocalFolderAutomationName =>
        MapLocalFolderStrings.HubCtaAutomationName(_settingsService.LoadSettings().UiLanguage);

    public string MapThisFolderLabel =>
        MapLocalFolderStrings.MapThisFolder(_settingsService.LoadSettings().UiLanguage);

    public bool IsInSharedWithMeScope =>
        CloudSharedScope.IsInSharedWithMeScope(BreadcrumbPath.Select(b => b.Id));

    /// <summary>AT-S42 refined: browse-only hint only for non-writable Shared-with-me folders.</summary>
    public bool ShowSharedBrowseOnlyHint =>
        CloudSharedScope.ShowSharedBrowseOnlyHint(
            BreadcrumbPath.Select(b => b.Id),
            CurrentEntity?.Id,
            CurrentEntity is { IsFolder: true },
            _shareRootCanWrite);

    public string SharedBrowseOnlyHintText =>
        ShareSheetStrings.BrowseOnlyHint(_settingsService.LoadSettings().UiLanguage);

    public bool CanMapFolder(CloudItemViewModel item)
    {
        if (!item.IsFolder) return false;
        if (item.IsVirtualEntry) return false;
        if (IsForbiddenCloudRootMapTarget(item.Id)) return false;
        var crumbIds = BreadcrumbPath.Select(b => b.Id);
        if (!CloudSharedScope.AllowsMapUnderSharedScope(crumbIds, item.Id, _shareRootCanWrite))
            return false;
        if (IsFolderSynced(item.Id)) return false;
        return BreadcrumbPath.All(b => !IsFolderSynced(b.Id));
    }

    /// <summary>
    /// CML1 Open on disk: resolve LocalPath for a mapped folder row / nested mapped browse.
    /// Unmapped → false (menu hidden). Missing path soft-fails at open time.
    /// </summary>
    public bool TryGetOpenOnDiskPath(CloudItemViewModel item, out string localPath)
    {
        localPath = "";
        if (item is null || !item.IsFolder || item.IsVirtualEntry)
            return false;

        var breadcrumb = BreadcrumbPath.ToList();
        var mappings = SyncMappings.ToList();

        // Mapped root itself.
        if (IsFolderSynced(item.Id))
        {
            var mapping = mappings.FirstOrDefault(m => m.CloudFolderId == item.Id);
            if (mapping != null && !string.IsNullOrWhiteSpace(mapping.LocalPath))
            {
                localPath = mapping.LocalPath;
                return true;
            }
        }

        if (CloudMappingMirrorPaths.TryGetSyncedMirrorForChildFolder(
                ListedFolderId ?? Guid.Empty,
                item.Name,
                breadcrumb,
                mappings,
                out _,
                out var childLocal)
            && !string.IsNullOrWhiteSpace(childLocal))
        {
            localPath = childLocal;
            return true;
        }

        var fromItem = CloudMappingMirrorPaths.GetLocalPathForCloudItem(item, breadcrumb, mappings);
        if (!string.IsNullOrWhiteSpace(fromItem))
        {
            localPath = fromItem;
            return true;
        }

        return false;
    }

    public bool CanMapCurrentFolder
    {
        get
        {
            if (CurrentEntity is not { IsFolder: true } entity) return false;
            if (IsForbiddenCloudRootMapTarget(entity.Id)) return false;
            var mapped = new HashSet<Guid>(SyncMappings.Select(m => m.CloudFolderId));
            return CloudSharedScope.CanMapCurrentFolder(
                entity.Id,
                BreadcrumbPath.Select(b => b.Id),
                mapped,
                _shareRootCanWrite);
        }
    }

    private bool IsForbiddenCloudRootMapTarget(Guid folderId)
    {
        _folderTreeCodes.TryGetValue(folderId, out var code);
        if (folderId == _myCloudRootId)
            code = CloudEntityCodes.CloudRoot;
        return CloudRootSelection.ShouldRefuseMapping(code, folderId, _knownCloudRootIds);
    }

    public CloudSyncMapping? CurrentFolderMapping =>
        CurrentEntity is { IsFolder: true } entity
            ? SyncMappings.FirstOrDefault(m => m.CloudFolderId == entity.Id)
            : null;

    public bool HasCurrentFolderMapping => CurrentFolderMapping != null;

    public string? CurrentFolderMappingPath => CurrentFolderMapping?.LocalPath;

    /// <param name="ignoreNavigationAncestorGuard">
    /// Wizard create-then-map / Notes nudge: true — do not refuse because Cloud UI breadcrumb
    /// happens to sit under another mapping (Gap #map-local-empty-cloud-no-mapping).
    /// </param>
    public bool AddMapping(
        Guid cloudFolderId,
        string localPath,
        string? cloudFolderName = null,
        bool ignoreNavigationAncestorGuard = false)
    {
        // BF1-R: soft-block Map while exclusive Sync/Delete/Add holds the lane (AT-BF1-6).
        if (_mappedSync.IsExclusiveLaneBusy)
        {
            StatusText = CloudBigFolderOpControl.SoftBlockBusyMessage;
            return false;
        }

        var mappedIds = new HashSet<Guid>(SyncMappings.Select(m => m.CloudFolderId));
        var dirOk = !string.IsNullOrWhiteSpace(localPath) && Directory.Exists(localPath);
        if (!MapLocalFolderPersist.ShouldPersistMapping(
                localPath,
                dirOk,
                cloudFolderId,
                mappedIds,
                BreadcrumbPath.Select(b => b.Id),
                ignoreNavigationAncestorGuard))
            return false;

        _folderTreeCodes.TryGetValue(cloudFolderId, out var code);
        if (cloudFolderId == _myCloudRootId)
            code = CloudEntityCodes.CloudRoot;
        if (CloudRootSelection.ShouldRefuseMapping(code, cloudFolderId, _knownCloudRootIds))
        {
            var settings = _settingsService.LoadSettings();
            var lang = settings.UiLanguage;
            var notesRoots = NotesRootSettings.ResolveRoots(settings);
            var isNotes = CloudRootSelection.IsNotesRootPath(localPath, notesRoots);
            System.Windows.MessageBox.Show(
                isNotes
                    ? MapLocalFolderStrings.RefuseNotesRootOntoCloudRoot(lang)
                    : MapLocalFolderStrings.RefuseMapOntoCloudRoot(lang),
                MapLocalFolderStrings.RefuseMapTitle(lang),
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning);
            return false;
        }

        StatusText = CloudBigFolderOpControl.MappingStatus;
        SyncMappings.Add(new CloudSyncMapping { CloudFolderId = cloudFolderId, LocalPath = localPath.Trim(), CloudFolderName = cloudFolderName ?? "" });
        _syncStore.Save(SyncMappings);
        StatusText = "Mapped — syncing into existing cloud folder…";
        NotifyHeaderAndInfoChanged();
        _onAfterMappedSync?.Invoke();
        _ = LoadCurrentAsync();
        // Full reconcile into the existing CloudFolderId — never create a new root folder for the map.
        _ = _mappedSync.RequestFullSyncAsync();
        return true;
    }

    /// <summary>
    /// QSL1: pick an existing disk folder → NotesRootPaths only (no SyncMappings / SyncEngine).
    /// Works signed-out. Opens Explorer-like browse of that root.
    /// </summary>
    public void RunAddLocalOnlyRoot()
    {
        var lang = _settingsService.LoadSettings().UiLanguage;
        var path = FolderPicker.PickFolder(MapLocalFolderStrings.PickLocalOnlyTitle(lang));
        if (string.IsNullOrWhiteSpace(path))
            return;
        if (!TryAttachLocalOnlyRoot(path, out var full, out var error))
        {
            if (!string.IsNullOrWhiteSpace(error))
                StatusText = error;
            return;
        }

        StatusText = MapLocalFolderStrings.AddLocalOnlyStatus(lang, full);
        _ = OpenLocalOnlyRootAsync(full);
    }

    /// <summary>
    /// E6 local-first wizard: pick local → create or pick Cloud folder → <see cref="AddMapping"/> + full reconcile.
    /// Candidate listing soft-fails (interactive pages only) so a bloated Drive-style CloudRoot cannot
    /// block ShowDialog (AT-NMR-7 / AT-MAP-2).
    /// </summary>
    public async Task RunAddLocalFolderWizardAsync(string? prefilledLocalPath = null)
    {
        if (!_authService.IsAuthenticated)
        {
            _onAuthRequired?.Invoke();
            return;
        }

        if (_mappedSync.IsExclusiveLaneBusy)
        {
            StatusText = CloudBigFolderOpControl.SoftBlockBusyMessage;
            return;
        }

        var lang = _settingsService.LoadSettings().UiLanguage;
        var priorStatus = StatusText;
        StatusText = MapLocalFolderStrings.WizardOpening(lang);
        try
        {
            // Resolve My Cloud id without navigating to hub (FolderPicker must open promptly).
            await EnsureWizardCloudRootAsync().ConfigureAwait(true);
            var parentId = await ResolveWizardParentFolderIdAsync().ConfigureAwait(true);
            if (parentId == Guid.Empty)
            {
                System.Windows.MessageBox.Show(
                    MapLocalFolderStrings.WizardParentMissing(lang),
                    MapLocalFolderStrings.WizardTitle(lang),
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
                StatusText = priorStatus;
                return;
            }

            var candidates = await LoadUnmappedChildFoldersAsync(parentId).ConfigureAwait(true);
            var choice = await ShowMapWizardOnUiAsync(lang, prefilledLocalPath, candidates)
                .ConfigureAwait(true);
            if (choice is null)
            {
                StatusText = priorStatus;
                return;
            }

            Guid folderId;
            string folderName;
            if (choice.CreateNew)
            {
                var name = choice.NewFolderName!.Trim();
                // Prefer existing same-named child under create parent (interactive pages).
                // Cross-CloudRoot duals: Sync SameNamedCloudFolderHeal — do not hang confirm.
                var existing = await PreferSameNamedChildUnderParentAsync(parentId, name)
                    .ConfigureAwait(true);
                if (existing is { } hit)
                {
                    folderId = hit.Id;
                    folderName = hit.Name;
                }
                else
                {
                    folderId = await _api.AddEntityAsync(CloudEntityCodes.CloudFolder, new[] { parentId }, name)
                        .ConfigureAwait(true);
                    folderName = name;
                    _folderTreeCodes[folderId] = CloudEntityCodes.CloudFolder;
                    if (!string.IsNullOrWhiteSpace(folderName))
                        _folderTreeNames[folderId] = folderName;
                }
            }
            else
            {
                folderId = choice.ExistingFolderId!.Value;
                folderName = choice.ExistingFolderName ?? "";
            }

            // Wizard must persist even when Cloud UI breadcrumb sits under another mapping.
            if (!AddMapping(folderId, choice.LocalPath, folderName, ignoreNavigationAncestorGuard: true))
            {
                StatusText = MapLocalFolderStrings.WizardMapPersistFailed(lang);
                System.Windows.MessageBox.Show(
                    MapLocalFolderStrings.WizardMapPersistFailed(lang),
                    MapLocalFolderStrings.WizardTitle(lang),
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
                return;
            }

            await OpenAsync(
                new CloudEntityRef(folderId, CloudEntityKind.Folder, folderName, parentId),
                BuildBreadcrumbForMappedFolder(parentId, folderId, folderName),
                pushHistory: true).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportCaughtException(ex);
            System.Windows.MessageBox.Show(
                MapLocalFolderStrings.WizardOpenFailed(lang),
                MapLocalFolderStrings.WizardTitle(lang),
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning);
        }
    }

    /// <summary>ShowDialog must run on the WPF UI thread (Notes nudge / UIA Invoke). </summary>
    private static async Task<MapLocalFolderWizardResult?> ShowMapWizardOnUiAsync(
        string? lang,
        string? prefilledLocalPath,
        IReadOnlyList<MapLocalFolderCandidate> candidates)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
            return MapLocalFolderWizardDialog.TryShow(lang, prefilledLocalPath, candidates);

        return await dispatcher.InvokeAsync(() =>
            MapLocalFolderWizardDialog.TryShow(lang, prefilledLocalPath, candidates));
    }

    /// <summary>
    /// Ensure create-then-map parent is canonical My Cloud (richness) — never a stale LastOpen Drive.
    /// Single known unmapped root: skip Api (AT-NMR-7). Multi-root: richness walk without LastOpen preferred.
    /// </summary>
    private async Task EnsureWizardCloudRootAsync()
    {
        if (_authService.CurrentToken == null) return;

        var mapped = new HashSet<Guid>(SyncMappings.Select(m => m.CloudFolderId));

        // Fast path: exactly one Api-proven CloudRoot, already selected, not itself mapped.
        // Offline LastOpen Soft Ready can crown a Drive-child as sole known root — never skip Api then.
        if (CloudRootSelection.CanUseWizardCloudRootFastPath(
                _myCloudRootId,
                _knownCloudRootIds.Count,
                _knownCloudRootIds.Contains(_myCloudRootId),
                mapped.Contains(_myCloudRootId),
                _cloudRootsProvenFromApi))
            return;

        var userId = _authService.CurrentToken.UserId;
        var underUser = await _api.GetEntitiesAsync(new[] { userId }, includeValues: false)
            .ConfigureAwait(true);

        var byId = new Dictionary<Guid, CloudRootSelection.Candidate>();
        foreach (var e in underUser ?? new List<GetEntitiesResult>())
        {
            if (!CloudEntityClassify.IsCloudRootCode(e.Code)) continue;
            byId[e.Id] = new CloudRootSelection.Candidate(e.Id, e.CreationTime, e.MainParentId);
        }

        try
        {
            var kindRoots = await _api.GetMyCloudRootsAsync(userId, includeValues: false)
                .ConfigureAwait(true);
            foreach (var e in kindRoots ?? new List<GetEntitiesResult>())
            {
                if (e.Id == Guid.Empty) continue;
                if (!byId.ContainsKey(e.Id))
                    byId[e.Id] = new CloudRootSelection.Candidate(e.Id, e.CreationTime, e.MainParentId);
                else if (byId[e.Id].MainParentId is null && e.MainParentId is { } mp)
                    byId[e.Id] = new CloudRootSelection.Candidate(e.Id, e.CreationTime, mp);
            }
        }
        catch
        {
            // Soft-fail: legacy Code filter alone.
        }

        var roots = byId.Values.ToList();
        _knownCloudRootIds.Clear();
        foreach (var r in roots)
            _knownCloudRootIds.Add(r.Id);
        _cloudRootsProvenFromApi = true;

        // Measured counts only — omit failed listings (do not write 0) so Pick cannot treat a
        // hung My Cloud walk as empty and crown newer Drive (tip 1.1.20 live AT-MAP-2).
        Dictionary<Guid, int>? counts = null;
        if (roots.Count > 1)
        {
            counts = new Dictionary<Guid, int>();
            foreach (var r in roots)
            {
                try
                {
                    var kids = await _api.GetEntitiesAsync(
                        new[] { r.Id },
                        includeValues: false,
                        maxPages: 1,
                        pageSize: CloudApiService.InteractiveListingPageSize).ConfigureAwait(true);
                    counts[r.Id] = CloudInteractiveListing.FolderChildCount(
                        kids ?? new List<GetEntitiesResult>());
                }
                catch
                {
                    // Unknown richness — leave key absent.
                }
            }
        }

        // Retain prior My Cloud only as legacy hint; Soft Ready / online LastOpen under Drive may
        // leave prior Empty, Drive-child, or Drive itself. Pick prefers non-self-parented
        // MainParentId (user-owned My Cloud) over earliest/richer Drive (tip 1.1.25 live).
        var priorMyCloud = _myCloudRootId;
        var wizardRoot = CloudRootSelection.PickWizardCreateParentRoot(
            roots, mapped, counts, retainedCanonicalId: priorMyCloud);
        if (wizardRoot is { } id && id != Guid.Empty)
        {
            _myCloudRootId = id;
            _folderTreeCodes[id] = CloudEntityCodes.CloudRoot;
        }
    }

    /// <summary>
    /// Create-new parent: richness My Cloud when LastOpen lineage is Drive / sparse / unknown.
    /// Fetches MainParentId; fetch miss drops UI lineage (offline LastOpen may paint Drive-child
    /// under My Cloud falsely — tip 1.1.21 live AT-MAP-2).
    /// </summary>
    private async Task<Guid> ResolveWizardParentFolderIdAsync()
    {
        var listedForbidden = ListedFolderId is { } listedRoot
            && IsForbiddenCloudRootMapTarget(listedRoot);
        // Drive-child LastOpen must not become create parent — richness My Cloud wins
        // (Gap #map-local-empty-cloud-no-mapping residual after tip 1.1.18–1.1.21).
        var listedParent = TryListedParentFromUi();
        IEnumerable<Guid>? crumbs = BreadcrumbPath.Select(b => b.Id);
        if (ListedFolderId is { } listedId
            && listedId != Guid.Empty
            && CanMutateListedFolder
            && _myCloudRootId != Guid.Empty)
        {
            var fetched = await TryFetchListedMainParentIdAsync(listedId).ConfigureAwait(true);
            (listedParent, crumbs) = MapLocalFolderWizardParent.PreferVerifiedLineage(
                listedParent, crumbs, fetched);
        }

        return MapLocalFolderWizardParent.Resolve(
            _myCloudRootId,
            ListedFolderId,
            CanMutateListedFolder,
            IsCloudHubListing,
            IsInsideMappedTree,
            listedForbidden,
            crumbs,
            _knownCloudRootIds,
            listedParent);
    }

    private Guid? TryListedParentFromUi()
    {
        if (ListedFolderId is not { } listedId)
            return null;
        if (CurrentEntity is { IsFolder: true } e && e.Id == listedId)
            return e.ParentId is { } p && p != Guid.Empty ? p : null;
        if (BreadcrumbPath.Count >= 2 && BreadcrumbPath[^1].Id == listedId)
        {
            var crumbParent = BreadcrumbPath[^2].Id;
            return crumbParent != Guid.Empty ? crumbParent : null;
        }

        return null;
    }

    /// <summary>
    /// Values-light MainParentId / IdsToFindParents for sparse Notes LastOpen (tip 1.1.20).
    /// Soft-fail → null; Resolve then fail-safes multi-root sparse to My Cloud.
    /// </summary>
    private async Task<Guid?> TryFetchListedMainParentIdAsync(Guid listedId)
    {
        try
        {
            var rows = await _api.GetEntitiesByIdsAsync(new[] { listedId }, includeValues: false)
                .ConfigureAwait(true);
            var mp = rows.FirstOrDefault(r => r.Id == listedId)?.MainParentId;
            if (mp is { } id && id != Guid.Empty && id != listedId)
                return id;
        }
        catch
        {
            // Soft-fail → card / parents.
        }

        try
        {
            var card = await _api.GetEntityCardAsync(listedId, fromCache: false).ConfigureAwait(true);
            if (card?.MainParentId is { } id && id != Guid.Empty && id != listedId)
                return id;
        }
        catch
        {
            // Soft-fail → parent entities.
        }

        try
        {
            var parents = await _api.GetParentEntitiesAsync(listedId, includeValues: false)
                .ConfigureAwait(true);
            foreach (var p in parents ?? new List<GetEntitiesResult>())
            {
                if (p.Id == Guid.Empty || p.Id == listedId) continue;
                if (_knownCloudRootIds.Contains(p.Id))
                    return p.Id;
            }

            var first = parents?.FirstOrDefault(p => p.Id != Guid.Empty && p.Id != listedId);
            if (first != null)
                return first.Id;
        }
        catch
        {
            // Sparse Resolve fail-safe handles null.
        }

        return null;
    }

    private IReadOnlyList<CloudBreadcrumbEntry> BuildBreadcrumbForMappedFolder(
        Guid parentId,
        Guid folderId,
        string folderName)
    {
        // E9f: crumbs start at My Cloud (no hub crumb).
        var lang = _settingsService.LoadSettings().UiLanguage;
        var crumbs = new List<CloudBreadcrumbEntry>();
        if (parentId != Guid.Empty && parentId != folderId)
        {
            crumbs.Add(new CloudBreadcrumbEntry
            {
                Id = parentId,
                Name = parentId == _myCloudRootId
                    ? ShareSheetStrings.MyCloud(lang)
                    : "Cloud"
            });
        }
        else if (_myCloudRootId != Guid.Empty && folderId != _myCloudRootId)
        {
            crumbs.Add(new CloudBreadcrumbEntry
            {
                Id = _myCloudRootId,
                Name = ShareSheetStrings.MyCloud(lang)
            });
        }

        crumbs.Add(new CloudBreadcrumbEntry { Id = folderId, Name = folderName });
        return crumbs;
    }

    /// <summary>
    /// Soft-fail interactive parent listing only — never SameNamed cross-root discovery
    /// (unbounded includeValues paging blocked ShowDialog; AT-NMR-7).
    /// </summary>
    private async Task<IReadOnlyList<MapLocalFolderCandidate>> LoadUnmappedChildFoldersAsync(Guid parentId)
    {
        try
        {
            var list = await LoadWizardParentChildrenAsync(parentId).ConfigureAwait(true);
            var mapped = new HashSet<Guid>(SyncMappings.Select(m => m.CloudFolderId));
            return MapLocalFolderWizardCandidates.FromParentListing(list, mapped, IsFolderSynced);
        }
        catch (Exception ex)
        {
            // Create-new still works with an empty pick list; do not abort the wizard.
            System.Diagnostics.Debug.WriteLine(
                $"LoadUnmappedChildFolders soft-fail: {ex.GetType().Name}: {ex.Message}");
            return Array.Empty<MapLocalFolderCandidate>();
        }
    }

    private async Task<List<GetEntitiesResult>> LoadWizardParentChildrenAsync(Guid parentId)
    {
        return await _api.GetEntitiesAsync(
                new[] { parentId },
                includeValues: true,
                maxPages: CloudApiService.InteractiveListingMaxPages,
                pageSize: CloudApiService.InteractiveListingPageSize)
            .ConfigureAwait(true);
    }

    private async Task<(Guid Id, string Name)?> PreferSameNamedChildUnderParentAsync(
        Guid parentId,
        string name)
    {
        try
        {
            var list = await LoadWizardParentChildrenAsync(parentId).ConfigureAwait(true);
            return MapLocalFolderWizardCandidates.PreferSameNamedUnderParent(name, list);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"PreferSameNamedChild soft-fail: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    public void RemoveMapping(Guid cloudFolderId)
    {
        if (!RemoveMappingQuiet(cloudFolderId)) return;
        _onAfterMappedSync?.Invoke();
        _ = LoadCurrentAsync();
    }

    /// <summary>Drop a mapping row without reload (e.g. after Cloud folder delete already refreshes).</summary>
    private bool RemoveMappingQuiet(Guid cloudFolderId)
    {
        var mapping = SyncMappings.FirstOrDefault(m => m.CloudFolderId == cloudFolderId);
        if (mapping == null) return false;
        SyncMappings.Remove(mapping);
        _syncStore.Save(SyncMappings);
        NotifyHeaderAndInfoChanged();
        return true;
    }

    public Task SyncMappingAsync(CloudSyncMapping mapping)
    {
        _mappedSync.StartManualSync(mapping);
        return Task.CompletedTask;
    }

    public Task ForceUploadMappingAsync(CloudSyncMapping mapping)
    {
        var confirm = System.Windows.MessageBox.Show(
            $"Upload all local files in:\n{mapping.LocalPath}\n\nto the server (overwrite remote)?",
            "Force upload",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes)
            return Task.CompletedTask;
        _mappedSync.StartForcePush(mapping);
        return Task.CompletedTask;
    }

    public Task ForceDownloadMappingAsync(CloudSyncMapping mapping)
    {
        var confirm = System.Windows.MessageBox.Show(
            $"Download all server files for “{mapping.CloudFolderName}”\n\noverwriting local files in:\n{mapping.LocalPath}?",
            "Force download",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes)
            return Task.CompletedTask;
        _mappedSync.StartForcePull(mapping);
        return Task.CompletedTask;
    }

    public async Task SyncAllMappingsOnStartupAsync()
    {
        if (!_authService.IsAuthenticated)
        {
            StatusText = "Please log in.";
            return;
        }
        var mappings = SyncMappings
            .Where(m => !string.IsNullOrWhiteSpace(m.LocalPath) && Directory.Exists(m.LocalPath))
            .ToList();
        if (mappings.Count == 0) return;
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => StatusText = "Syncing…");
        await _mappedSync.SynchronizeAllMappedAsync();
    }

    /// <summary>
    /// AT-MHC: mapped full Sync must run even when Messenger is the selected tab.
    /// WPF TabControl PART_SelectedContentHost leaves Quick store CloudView unloaded, so
    /// CloudView.Loaded cannot own startup reconcile. AutoPush LastSync is not hide-prune proof.
    /// </summary>
    public void EnsureMappedSyncStarted()
    {
        if (!_authService.IsAuthenticated) return;
        if (System.Threading.Interlocked.Exchange(ref _mappedSyncHostStarted, 1) == 1) return;
        _ = StartMappedSyncHostAsync();
    }

    private async Task StartMappedSyncHostAsync()
    {
        try
        {
            await Task.Delay(1500).ConfigureAwait(true);
            await SyncAllMappingsOnStartupAsync().ConfigureAwait(true);
        }
        catch
        {
            System.Threading.Interlocked.Exchange(ref _mappedSyncHostStarted, 0);
        }
    }

    private void SyncCurrentMapping()
    {
        if (CurrentFolderMapping is { } mapping)
            _ = SyncMappingAsync(mapping);
    }

    private void ForceUploadCurrentMapping()
    {
        if (CurrentFolderMapping is { } mapping)
            _ = ForceUploadMappingAsync(mapping);
    }

    private void ForceDownloadCurrentMapping()
    {
        if (CurrentFolderMapping is { } mapping)
            _ = ForceDownloadMappingAsync(mapping);
    }

    private void UnmapCurrentFolder()
    {
        if (CurrentEntity is { IsFolder: true } entity)
            RemoveMapping(entity.Id);
    }
}

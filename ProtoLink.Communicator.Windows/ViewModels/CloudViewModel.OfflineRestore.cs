using System.IO;
using System.Linq;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel
{
    /// <summary>
    /// Cold start: restore <see cref="AppSettings.LastOpenCloudEntityId"/> when it still exists;
    /// otherwise open Cloud root with no error dialog (AT-C7).
    /// </summary>
    /// <summary>E4 — open a Cloud folder/file by id (messenger unfurl / deep link). Returns false when not navigable.</summary>
    public async Task<bool> TryOpenEntityAsync(Guid entityId)
    {
        if (_authService.CurrentToken == null) return false;
        try
        {
            var resolved = await TryResolveEntityPathAsync(entityId);
            if (resolved is not { } open)
            {
                // Paused Photos host with no My Cloud yet → Cloud hub (not blank host chrome).
                if (!PhotosLibrary.IsSurfaceEnabled())
                {
                    var found = await _api.GetEntitiesByIdsAsync(new[] { entityId }, includeValues: false);
                    if (found.FirstOrDefault() is { } e
                        && string.Equals(e.Code, PhotosLibrary.HostCode, StringComparison.Ordinal))
                    {
                        await EnsureRootAsync();
                        return true;
                    }
                }

                return false;
            }

            await OpenAsync(open.Entity, open.Breadcrumb, pushHistory: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task InitializeNavigationAsync()
    {
        // QSL1: unsigned Quick store still opens local-only roots (Add + browse without login).
        if (_authService.CurrentToken == null)
        {
            await TryInitializeLocalOnlyRootsAsync().ConfigureAwait(true);
            return;
        }

        var settings = _settingsService.LoadSettings();
        var lastId = settings.LastOpenCloudEntityId;

        // QSL1: LastOpen is a local-only root id — reopen disk browse (not Api GetEntities).
        if (lastId is { } qslLast
            && QuickStoreLocalRoot.IsLocalRootId(qslLast)
            && TryFindLocalOnlyRootPathById(qslLast, out var qslRoot))
        {
            try
            {
                var userId = _authService.CurrentToken.UserId;
                var underUser = await _api.GetEntitiesAsync(new[] { userId }, includeValues: false);
                await ApplyCanonicalCloudRootFromUserChildrenAsync(underUser, userId).ConfigureAwait(true);
            }
            catch
            {
                // Sick Api: still open local-only root below.
            }

            await OpenLocalOnlyRootAsync(qslRoot).ConfigureAwait(true);
            return;
        }

        // CTS1: paint LastOpen from listing disk BEFORE Api discovery / ancestry walks so
        // Folders tree + contents are not blank for multi-second Sync/Api waits.
        // Does not crown LastOpen as My Cloud (_myCloudRootId stays unset until ApplyCanonical).
        // Corrupt/NUL LastOpen listing-cache is missing — recover My Cloud hub from mapped listings.
        TryRecoverMyCloudRootFromListingCache();
        if (lastId is { } earlyId
            && PreferOnlineUiCache.ShouldOpenLastOpenFromListingDisk(
                _listingDiskCache.HasSavedListing(earlyId)
                && _listingDiskCache.TryLoad(earlyId).Count > 0))
        {
            await TryOpenLastOpenFromListingDiskAsync(earlyId).ConfigureAwait(true);
        }
        else if (FolderTreeRows.Count == 0)
        {
            await TryOpenMyCloudFromListingDiskAsync().ConfigureAwait(true);
        }

        // Resolve canonical My Cloud before authoritative LastOpen so a Drive-style duplicate
        // CloudRoot is not hub target.
        try
        {
            var userId = _authService.CurrentToken.UserId;
            var underUser = await _api.GetEntitiesAsync(new[] { userId }, includeValues: false);
            await ApplyCanonicalCloudRootFromUserChildrenAsync(underUser, userId).ConfigureAwait(true);
        }
        catch
        {
            // Sick Api: LastOpen listing-disk open / EnsureRoot soft-fail below.
        }

        if (lastId is { } id)
        {
            try
            {
                var resolved = await TryResolveEntityPathAsync(id);
                var exists = resolved != null;
                if (CloudEntityRestore.Decide(lastId, exists) == CloudEntityRestore.Decision.OpenEntity
                    && resolved is { } open)
                {
                    // Skip restoring onto a non-canonical CloudRoot when duplicates exist (ops 2026-10-28).
                    var openCode = _folderTreeCodes.TryGetValue(open.Entity.Id, out var c) ? c : null;
                    if (CloudRootSelection.ShouldSkipLastOpenCloudRoot(
                            openCode,
                            open.Entity.Id,
                            _myCloudRootId == Guid.Empty ? null : _myCloudRootId,
                            _knownCloudRootIds.Count,
                            entityIsKnownCloudRoot: _knownCloudRootIds.Contains(open.Entity.Id)))
                    {
                        await EnsureRootOrListingDiskAsync(id);
                        return;
                    }

                    _history.Clear();
                    _locations.Clear();
                    await OpenAsync(open.Entity, open.Breadcrumb, pushHistory: false);
                    return;
                }
            }
            catch
            {
                // Silent — prefer listing-disk LastOpen before EnsureRoot (CACHE_PAINT_CLOUD).
            }

            if (await TryOpenLastOpenFromListingDiskAsync(id).ConfigureAwait(true))
                return;

            // FTD2: CML1 provisional LastOpen is not an Api entity — restore from mapped disk.
            if (await TryOpenLastOpenProvisionalAsync(id).ConfigureAwait(true))
                return;
        }

        if (await TryOpenMyCloudFromListingDiskAsync().ConfigureAwait(true))
            return;

        await EnsureRootOrListingDiskAsync(lastId);
    }

    /// <summary>
    /// EnsureRoot when Api is reachable; on sick soft-fail open LastOpen from listing disk
    /// (never leave blank Loading with CurrentEntity null).
    /// </summary>
    private async Task EnsureRootOrListingDiskAsync(Guid? lastOpenId)
    {
        try
        {
            await EnsureRootAsync().ConfigureAwait(true);
        }
        catch
        {
            if (lastOpenId is { } id
                && await TryOpenLastOpenFromListingDiskAsync(id).ConfigureAwait(true))
                return;
            if (await TryOpenMyCloudFromListingDiskAsync().ConfigureAwait(true))
                return;
            throw;
        }
    }

    /// <summary>
    /// Sick/cold: open LastOpen folder from CloudListingDiskCache without Api ancestry resolve.
    /// </summary>
    private async Task<bool> TryOpenLastOpenFromListingDiskAsync(Guid lastOpenId)
    {
        if (lastOpenId == Guid.Empty) return false;
        var cached = _listingDiskCache.TryLoad(lastOpenId);
        if (!_listingDiskCache.HasSavedListing(lastOpenId)
            || !PreferOnlineUiCache.ShouldOpenLastOpenFromListingDisk(cached.Count > 0))
            return false;

        var lang = _settingsService.LoadSettings().UiLanguage;
        var myCloudName = ShareSheetStrings.MyCloud(lang);

        // AT-SFD-9: nested LastOpen must keep a real parent so header Delete stays available.
        // BuildOfflineMyCloudOpen forces ParentId=null (My Cloud browse root only).
        if (_myCloudRootId != Guid.Empty && _myCloudRootId != lastOpenId)
        {
            _folderTreeCodes.TryAdd(lastOpenId, CloudEntityCodes.CloudFolder);
            var folderName = ResolveListingMetaName(lastOpenId);
            if (string.IsNullOrWhiteSpace(folderName))
                folderName = lastOpenId.ToString("D");
            var entity = new CloudEntityRef(
                lastOpenId,
                CloudEntityKind.Folder,
                folderName,
                _myCloudRootId);
            var breadcrumb = new[]
            {
                new CloudBreadcrumbEntry { Index = 0, Id = _myCloudRootId, Name = myCloudName },
                new CloudBreadcrumbEntry { Index = 1, Id = lastOpenId, Name = folderName }
            };
            _history.Clear();
            _locations.Clear();
            await OpenAsync(entity, breadcrumb, pushHistory: false).ConfigureAwait(true);
            return true;
        }

        // Paint Soft Ready listing, but do NOT crown LastOpen as canonical My Cloud / known
        // CloudRoot. Tip 1.1.22 live AT-MAP-2: Drive-child edbcd1ad… became _myCloudRootId + sole
        // known root → EnsureWizardCloudRootAsync fast-path → create-new nested under LastOpen.
        _folderTreeCodes.TryAdd(lastOpenId, CloudEntityCodes.CloudFolder);

        var open = CloudEntityRestore.BuildOfflineMyCloudOpen(
            lastOpenId,
            ShareSheetStrings.CloudHub(lang),
            myCloudName);
        _history.Clear();
        _locations.Clear();
        await OpenAsync(open.Entity, open.Breadcrumb, pushHistory: false).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// LFB1: recover canonical-looking My Cloud id from listing-cache parents of SyncMapping ids
    /// when Api discovery has not finished. Does not mark roots as Api-proven.
    /// </summary>
    private void TryRecoverMyCloudRootFromListingCache()
    {
        if (_myCloudRootId != Guid.Empty) return;
        var mapped = SyncMappings.Select(m => m.CloudFolderId).Where(id => id != Guid.Empty);
        if (!_listingDiskCache.TryFindParentFolderIdListingAny(mapped, out var hub) || hub == Guid.Empty)
            return;
        _myCloudRootId = hub;
        _folderTreeCodes[hub] = CloudEntityCodes.CloudRoot;
        if (!_folderTreeNames.ContainsKey(hub))
        {
            _folderTreeNames[hub] = ShareSheetStrings.MyCloud(
                _settingsService.LoadSettings().UiLanguage);
        }
    }

    /// <summary>
    /// LFB1: LastOpen unknown/corrupt — open My Cloud from listing-cache / mappings so Folders
    /// tree + look tabs paint without waiting Sync/GetEntities.
    /// </summary>
    private async Task<bool> TryOpenMyCloudFromListingDiskAsync()
    {
        TryRecoverMyCloudRootFromListingCache();
        if (_myCloudRootId == Guid.Empty) return false;
        if (ListedFolderId == _myCloudRootId && FolderTreeRows.Count > 0)
            return true;

        var lang = _settingsService.LoadSettings().UiLanguage;
        var open = CloudEntityRestore.BuildOfflineMyCloudOpen(
            _myCloudRootId,
            ShareSheetStrings.CloudHub(lang),
            ShareSheetStrings.MyCloud(lang));
        _history.Clear();
        _locations.Clear();
        await OpenAsync(open.Entity, open.Breadcrumb, pushHistory: false).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// FTD2: LastOpen CML1 provisional folder is not on Api. Recover the mapped disk path and
    /// reopen it under My Cloud so Folders tree + look tabs still paint.
    /// </summary>
    private async Task<bool> TryOpenLastOpenProvisionalAsync(Guid lastOpenId)
    {
        if (!CloudInteractiveListing.IsProvisionalLocalId(lastOpenId))
            return false;
        if (!CloudMappingMirrorPaths.TryFindProvisionalMirror(
                lastOpenId, SyncMappings, out var mapping, out var localDir, out var rel))
            return false;

        _folderTreeLocalDirectory[lastOpenId] = localDir;
        if (!string.IsNullOrWhiteSpace(rel))
            _folderTreeLocalRelPath[lastOpenId] = rel;
        _folderTreeUnderMap.Add(lastOpenId);

        var leaf = Path.GetFileName(localDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(leaf))
            leaf = lastOpenId.ToString("D");
        _folderTreeNames[lastOpenId] = leaf;

        var lang = _settingsService.LoadSettings().UiLanguage;
        var parentId = _myCloudRootId;
        var crumbs = new List<CloudBreadcrumbEntry>();
        if (parentId != Guid.Empty)
        {
            crumbs.Add(new CloudBreadcrumbEntry
            {
                Id = parentId,
                Name = ShareSheetStrings.MyCloud(lang)
            });
        }

        if (mapping.CloudFolderId != Guid.Empty && mapping.CloudFolderId != lastOpenId)
        {
            var mapName = string.IsNullOrWhiteSpace(mapping.CloudFolderName)
                ? Path.GetFileName(mapping.LocalPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : mapping.CloudFolderName;
            if (string.IsNullOrWhiteSpace(mapName))
                mapName = mapping.CloudFolderId.ToString("D");
            crumbs.Add(new CloudBreadcrumbEntry { Id = mapping.CloudFolderId, Name = mapName });
        }

        crumbs.Add(new CloudBreadcrumbEntry { Id = lastOpenId, Name = leaf });
        var parentForEntity = crumbs.Count >= 2 ? crumbs[^2].Id : parentId;
        _history.Clear();
        _locations.Clear();
        await OpenAsync(
            new CloudEntityRef(lastOpenId, CloudEntityKind.Folder, leaf, parentForEntity),
            crumbs,
            pushHistory: false).ConfigureAwait(true);
        return true;
    }

    private async Task<(CloudEntityRef Entity, IReadOnlyList<CloudBreadcrumbEntry> Breadcrumb)?> TryResolveEntityPathAsync(
        Guid entityId)
    {
        // Values-light resolve: IncludeValues ancestry walks contended Interactive GetEntities before
        // LastOpen listing (1.0.93 MyNotesFolder STUCK). Names from sync-meta / synthetic until hydrate.
        var found = await _api.GetEntitiesByIdsAsync(new[] { entityId }, includeValues: false);
        var entity = found.FirstOrDefault();
        if (entity == null)
            return null;

        // Photos host: paused → soft-land My Cloud / hub; else anti-SAP (AT-PC6) → library.
        if (string.Equals(entity.Code, PhotosLibrary.HostCode, StringComparison.Ordinal))
        {
            if (!PhotosLibrary.IsSurfaceEnabled())
            {
                if (_myCloudRootId != Guid.Empty && _myCloudRootId != entityId)
                    return await TryResolveEntityPathAsync(_myCloudRootId);
                return null;
            }

            await EnsurePhotosLibraryIdAsync();
            if (_photosLibraryId is { } lib && lib != entityId)
                return await TryResolveEntityPathAsync(lib);
            return null;
        }

        var knownRoot = _knownCloudRootIds.Contains(entity.Id);
        if (!CloudEntityRestore.IsNavigableCloudEntity(entity.TypeEntityId, entity.Code, knownRoot))
            return null;

        var chain = new List<CloudEntityRestore.AncestorNode>();
        var current = entity;
        Guid? currentMainParentId = null;
        try
        {
            var card = await _api.GetEntityCardAsync(entityId);
            currentMainParentId = card?.MainParentId;
        }
        catch
        {
            // Fall back to first Cloud folder/root parent.
        }

        for (var guard = 0; guard < 64; guard++)
        {
            var parents = await _api.GetParentEntitiesAsync(current.Id, includeValues: false);
            var isRoot = CloudEntityClassify.IsCloudRootCode(current.Code)
                         || _knownCloudRootIds.Contains(current.Id)
                         || parents.Any(p => p.Id == CloudEntityCodes.RootKindEntityId);

            var chainCode = isRoot ? CloudEntityCodes.CloudRoot : (current.Code ?? "");
            var display = isRoot
                ? "Cloud"
                : CloudInteractiveListing.ResolveRowName(current, ResolveListingMetaName);
            chain.Insert(0, new CloudEntityRestore.AncestorNode(current.Id, chainCode, display));
            _folderTreeCodes[current.Id] = chainCode;
            if (isRoot)
                break;

            var parent = CloudMainParent.PickParent(currentMainParentId, parents);
            if (parent == null || !await IsCloudTreeAncestorAsync(parent).ConfigureAwait(true))
                return null;

            Guid? nextMain = null;
            try
            {
                var parentCard = await _api.GetEntityCardAsync(parent.Id);
                nextMain = parentCard?.MainParentId;
            }
            catch
            {
                // ignore
            }

            current = parent;
            currentMainParentId = nextMain;
        }

        var open = CloudEntityRestore.BuildOpenTarget(chain);
        if (open is null) return null;

        // Remember ancestor CloudRoot for tree codes; do not override canonical My Cloud when duplicates exist.
        if (CloudEntityClassify.IsCloudRootCode(chain[0].Code))
        {
            _knownCloudRootIds.Add(chain[0].Id);
            _folderTreeCodes[chain[0].Id] = CloudEntityCodes.CloudRoot;
            if (_myCloudRootId == Guid.Empty
                || !_knownCloudRootIds.Contains(_myCloudRootId)
                || _knownCloudRootIds.Count == 1)
            {
                _myCloudRootId = chain[0].Id;
            }
        }

        var lang = _settingsService.LoadSettings().UiLanguage;
        return CloudEntityRestore.WithCloudHub(
            open.Value.Entity,
            open.Value.Breadcrumb,
            ShareSheetStrings.CloudHub(lang),
            ShareSheetStrings.MyCloud(lang));
    }

    /// <summary>Folder/root ancestor after Code=name (TypeEntityId, known root, or RootKind parent).</summary>
    private async Task<bool> IsCloudTreeAncestorAsync(GetEntitiesResult node)
    {
        if (CloudEntityRestore.IsCloudFolderOrRoot(node.TypeEntityId, node.Code))
            return true;
        if (CloudEntityClassify.IsCloudRootCode(node.Code) || _knownCloudRootIds.Contains(node.Id))
            return true;
        try
        {
            var parents = await _api.GetParentEntitiesAsync(node.Id, includeValues: false)
                .ConfigureAwait(true);
            return parents.Any(p => p.Id == CloudEntityCodes.RootKindEntityId);
        }
        catch
        {
            return false;
        }
    }

    private void PersistLastOpenCloudEntityId(Guid entityId)
    {
        // Virtual hub / Shared with me ids are client-only — restoring them via GetEntities would fail.
        if (CloudVirtualNodes.IsVirtual(entityId)) return;
        try
        {
            var settings = _settingsService.LoadSettings();
            if (settings.LastOpenCloudEntityId == entityId) return;
            settings.LastOpenCloudEntityId = entityId;
            _settingsService.SaveSettings(settings);
        }
        catch
        {
            // Persistence is best-effort; navigation must not fail.
        }
    }

    private void ClearNetworkBanner()
    {
        if (!_showNetworkBanner) return;
        _showNetworkBanner = false;
        OnPropertyChanged(nameof(ShowNetworkBanner));
        OnPropertyChanged(nameof(ShowStatusBanner));
        ShareSheet.IsOnline = true;
    }

    private void SetNetworkBanner()
    {
        _lastError = null;
        OnPropertyChanged(nameof(HasErrorDetails));
        if (_showNetworkBanner) return;
        _showNetworkBanner = true;
        OnPropertyChanged(nameof(ShowNetworkBanner));
        OnPropertyChanged(nameof(ShowStatusBanner));
        ShareSheet.IsOnline = false;
    }

    private void ShowErrorDetails()
    {
        if (_lastError == null) return;
        Dialogs.ErrorDetailDialog.Show("Cloud", _lastError);
    }
}

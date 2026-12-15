using System.IO;
using System.Linq;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

/// <summary>QSL1: local-only Quick store roots (NotesRootPaths) — browse without SyncMappings.</summary>
public partial class CloudViewModel
{
    /// <summary>Raised after NotesRootPaths change so NotesViewModel can ReloadFromSettings.</summary>
    public event Action? LocalOnlyRootsChanged;

    /// <summary>
    /// Persist a local-only root (NotesRootPaths). No SyncMappings / SyncEngine.
    /// </summary>
    public bool TryAttachLocalOnlyRoot(string path, out string fullPath, out string? error)
    {
        fullPath = "";
        error = null;
        if (!NotesRootSettings.TryNormalize(path, out var full))
        {
            error = MapLocalFolderStrings.LocalMissing(_settingsService.LoadSettings().UiLanguage);
            return false;
        }

        if (!Directory.Exists(full))
        {
            error = MapLocalFolderStrings.LocalMissing(_settingsService.LoadSettings().UiLanguage);
            return false;
        }

        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        if (!roots.Any(r => string.Equals(r, full, StringComparison.OrdinalIgnoreCase)))
            roots.Add(full);
        NotesRootSettings.Write(settings, roots, full);
        _settingsService.SaveSettings(settings);
        fullPath = full;
        LocalOnlyRootsChanged?.Invoke();
        return true;
    }

    public async Task OpenLocalOnlyRootAsync(string fullPath)
    {
        if (!NotesRootSettings.TryNormalize(fullPath, out var full))
            return;

        var id = QuickStoreLocalRoot.RootId(full);
        _folderTreeLocalDirectory[id] = full;
        _folderTreeNames[id] = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(_folderTreeNames[id]))
            _folderTreeNames[id] = full;

        var name = _folderTreeNames[id];
        // QSR1: never crown LastOpen Notes root as the sole Folders tree root — keep a browse hub
        // so all configured NotesRootPaths (+ maps) paint as depth-0 siblings.
        var hubId = _myCloudRootId != Guid.Empty ? _myCloudRootId : QuickStoreLocalRoot.BrowseHubId;
        var hubName = _myCloudRootId != Guid.Empty
            ? (_folderTreeNames.GetValueOrDefault(_myCloudRootId)
               ?? BreadcrumbPath.FirstOrDefault(b => b.Id == _myCloudRootId)?.Name
               ?? "My Cloud")
            : "Quick store";
        _folderTreeNames[hubId] = hubName;
        await OpenAsync(
            new CloudEntityRef(id, CloudEntityKind.Folder, name, hubId),
            new[]
            {
                new CloudBreadcrumbEntry { Id = hubId, Name = hubName },
                new CloudBreadcrumbEntry { Id = id, Name = name }
            },
            pushHistory: true).ConfigureAwait(true);
    }

    /// <summary>Unsigned / no token: open selected or first configured Notes root when present.</summary>
    public async Task TryInitializeLocalOnlyRootsAsync()
    {
        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        var configured = QuickStoreLocalRoot.ConfiguredRoots(roots);
        if (configured.Count == 0)
            return;

        var selected = NotesRootSettings.ResolveSelected(settings, roots);
        var open = configured.FirstOrDefault(r =>
                       string.Equals(r, selected, StringComparison.OrdinalIgnoreCase))
                   ?? configured[0];
        await OpenLocalOnlyRootAsync(open).ConfigureAwait(true);
    }

    /// <summary>Remove local-only root from NotesRootPaths (≠ disk delete; ≠ Unmap).</summary>
    public void RemoveLocalOnlyRoot(string? path)
    {
        if (!NotesRootSettings.TryNormalize(path, out var full))
            return;

        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        var idx = roots.FindIndex(r => string.Equals(r, full, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        var next = NotesRootSettings.PreferNeighborAfterRemove(roots, idx);
        roots.RemoveAt(idx);
        NotesRootSettings.Write(settings, roots, next);
        _settingsService.SaveSettings(settings);
        LocalOnlyRootsChanged?.Invoke();

        var removedId = QuickStoreLocalRoot.RootId(full);
        _folderTreeLocalDirectory.Remove(removedId);
        _folderTreeNames.Remove(removedId);

        if (CurrentEntity?.Id == removedId || BreadcrumbPath.Any(b => b.Id == removedId))
            _ = TryInitializeLocalOnlyRootsAsync();
    }

    public bool IsLocalOnlyBrowseFolder(Guid folderId) =>
        QuickStoreLocalRoot.IsLocalBrowseId(folderId)
        || (_folderTreeLocalDirectory.ContainsKey(folderId)
            && !IsFolderSynced(folderId)
            && !CloudInteractiveListing.IsProvisionalLocalId(folderId)
            && !CloudVirtualNodes.IsVirtual(folderId)
            && folderId != _myCloudRootId
            && !_knownCloudRootIds.Contains(folderId));

    private List<CloudItemViewModel> BuildLocalOnlyListing(Guid folderId)
    {
        if (!TryResolveLocalOnlyDirectory(folderId, out var localDir, out var rootPath, out var relPrefix))
            return new List<CloudItemViewModel>();

        var kids = CloudInteractiveListing.TryListLocalChildren(localDir);
        var result = new List<CloudItemViewModel>(kids.Count);
        foreach (var kid in kids)
        {
            var rel = string.IsNullOrEmpty(relPrefix) ? kid.LeafName : relPrefix + "/" + kid.LeafName;
            var id = QuickStoreLocalRoot.ChildId(rootPath, rel);
            var childPath = Path.Combine(localDir, kid.LeafName);
            _folderTreeLocalDirectory[id] = childPath;
            if (kid.IsFolder)
                _folderTreeNames[id] = kid.LeafName;

            result.Add(new CloudItemViewModel
            {
                Id = id,
                Name = kid.LeafName,
                IsFolder = kid.IsFolder,
                UpdateTime = kid.LastWriteUtc,
                // AT-QSL1-7: no CML1 Local-only/Cloud-only/Both presence on unmapped roots.
                Presence = CloudInteractiveListing.CloudPresenceKind.Unknown,
                IsLocalProvisional = false,
                LocalRelativePath = rel,
                MimeType = kid.IsFolder ? null : GuessMime(kid.LeafName)
            });
        }

        return result
            .OrderByDescending(x => x.IsFolder)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool TryResolveLocalOnlyDirectory(
        Guid folderId,
        out string localDirectory,
        out string rootFullPath,
        out string relativePrefix)
    {
        localDirectory = "";
        rootFullPath = "";
        relativePrefix = "";

        if (_folderTreeLocalDirectory.TryGetValue(folderId, out var cached)
            && !string.IsNullOrWhiteSpace(cached))
        {
            localDirectory = cached;
            if (TryFindLocalOnlyRootForPath(cached, out rootFullPath, out relativePrefix))
                return true;
            if (QuickStoreLocalRoot.IsLocalRootId(folderId))
            {
                rootFullPath = cached;
                relativePrefix = "";
                return true;
            }
        }

        if (QuickStoreLocalRoot.IsLocalRootId(folderId))
        {
            var settings = _settingsService.LoadSettings();
            foreach (var root in NotesRootSettings.ResolveRoots(settings))
            {
                if (QuickStoreLocalRoot.RootId(root) != folderId)
                    continue;
                localDirectory = root;
                rootFullPath = root;
                relativePrefix = "";
                _folderTreeLocalDirectory[folderId] = root;
                return true;
            }
        }

        return false;
    }

    private bool TryFindLocalOnlyRootForPath(
        string path,
        out string rootFullPath,
        out string relativePrefix)
    {
        rootFullPath = "";
        relativePrefix = "";
        if (!NotesRootSettings.TryNormalize(path, out var full))
            return false;

        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        string? best = null;
        foreach (var root in roots)
        {
            if (!NotesRootSettings.TryNormalize(root, out var rootFull))
                continue;
            if (!LocalPathCoverage.IsUnderOrEqual(full, rootFull))
                continue;
            if (best == null || rootFull.Length > best.Length)
                best = rootFull;
        }

        if (best == null)
            return false;

        rootFullPath = best;
        if (full.Length > best.Length)
        {
            relativePrefix = full[(best.Length)..]
                .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Replace('\\', '/');
        }

        return true;
    }

    /// <summary>
    /// QSR1: all configured NotesRootPaths as Folders/listing siblings (not only UnmappedRoots).
    /// Skips a Notes path when its SyncMapping CloudFolderId is already present (no dual paint).
    /// </summary>
    private IEnumerable<CloudItemViewModel> BuildConfiguredLocalRootRows(
        IReadOnlyCollection<Guid>? alreadyPresentIds = null)
    {
        var settings = _settingsService.LoadSettings();
        var roots = QuickStoreLocalRoot.ConfiguredRoots(NotesRootSettings.ResolveRoots(settings));
        var present = alreadyPresentIds != null
            ? new HashSet<Guid>(alreadyPresentIds)
            : new HashSet<Guid>();
        foreach (var root in roots)
        {
            if (NotesRootAlreadyRepresentedByMapping(root, present))
                continue;

            var id = QuickStoreLocalRoot.RootId(root);
            if (!present.Add(id))
                continue;
            var name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name))
                name = root;
            _folderTreeLocalDirectory[id] = root;
            _folderTreeNames[id] = name;
            // FPI2: QSL1 Notes roots stamp LocalOnly immediately — Soft Ready must not Cloud-paint them.
            _folderTreePresence[id] = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
            _folderTreeUnderMap.Remove(id);
            yield return new CloudItemViewModel
            {
                Id = id,
                Name = name,
                IsFolder = true,
                IsVirtualEntry = false,
                TypeGlyphOverride = "📂",
                SubtitleOverride = root,
                UpdateTime = Directory.Exists(root) ? Directory.GetLastWriteTimeUtc(root) : DateTime.UtcNow,
                // FPI2 LocalOnly chrome; UAM1 bang gated off (AT-UAM1-5 — not under SyncMapping).
                Presence = CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                UnderSyncMap = false
            };
        }
    }

    private bool NotesRootAlreadyRepresentedByMapping(string root, ISet<Guid> presentIds)
    {
        foreach (var m in SyncMappings)
        {
            if (m.CloudFolderId == Guid.Empty || !presentIds.Contains(m.CloudFolderId))
                continue;
            if (LocalPathCoverage.IsCoveredByAnyMappingRoot(root, new[] { m.LocalPath }))
                return true;
        }

        return false;
    }

    /// <summary>
    /// AT-QSL1-2 / QSN1 / QSR1: surface all configured NotesRootPaths on My Cloud / browse hub listing.
    /// Hub match uses canonical My Cloud when known; else CFL1 omit / BrowseHub / known CloudRoot.
    /// </summary>
    private void AppendUnmappedLocalRootRows(Guid folderId, List<CloudItemViewModel> fresh)
    {
        if (fresh == null)
            return;

        var isHub = QuickStoreLocalRoot.IsBrowseHubId(folderId)
            || (_myCloudRootId != Guid.Empty
                ? folderId == _myCloudRootId
                : ShouldOmitFolderTreeBrowseParent(folderId) || _knownCloudRootIds.Contains(folderId));
        if (!isHub)
            return;

        var localRows = BuildConfiguredLocalRootRows(fresh.Select(i => i.Id).ToList()).ToList();
        if (localRows.Count == 0)
            return;

        var existing = new HashSet<Guid>(fresh.Select(i => i.Id));
        foreach (var row in localRows)
        {
            if (existing.Add(row.Id))
                fresh.Add(row);
        }
    }

    /// <summary>
    /// QSR1 / QSN1: stack all configured Notes roots as depth-0 Folders siblings under My Cloud /
    /// BrowseHub so LastOpen ≠ hub still shows every NotesRootPaths entry (Notes-first ASAP).
    /// </summary>
    private IReadOnlyList<CloudFolderTree.Node> MergeUnmappedLocalRootTreeNodes(
        Guid parentId,
        IReadOnlyList<CloudFolderTree.Node> folderKids)
    {
        if (!ShouldOmitFolderTreeBrowseParent(parentId)
            && !QuickStoreLocalRoot.IsBrowseHubId(parentId))
            return folderKids;

        var localRows = BuildConfiguredLocalRootRows(folderKids.Select(n => n.Id).ToList()).ToList();
        if (localRows.Count == 0)
            return folderKids;

        return CloudFolderTree.MergeAdditionalFolderRoots(
            folderKids,
            localRows.Select(r => (r.Id, r.Name)));
    }

    /// <summary>Resolve NotesRootPaths entry for a QSL1 LastOpen id (root marker only).</summary>
    private bool TryFindLocalOnlyRootPathById(Guid folderId, out string rootFullPath)
    {
        rootFullPath = "";
        if (!QuickStoreLocalRoot.IsLocalRootId(folderId))
            return false;

        var settings = _settingsService.LoadSettings();
        foreach (var root in NotesRootSettings.ResolveRoots(settings))
        {
            if (QuickStoreLocalRoot.RootId(root) != folderId)
                continue;
            rootFullPath = root;
            _folderTreeLocalDirectory[folderId] = root;
            return true;
        }

        return false;
    }

    private static string? GuessMime(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext)) return null;
        return ext.ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html",
            ".txt" or ".md" => "text/plain",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".pdf" => "application/pdf",
            _ => null
        };
    }
}

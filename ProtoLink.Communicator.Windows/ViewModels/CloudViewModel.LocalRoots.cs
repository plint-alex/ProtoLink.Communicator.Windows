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
        await OpenAsync(
            new CloudEntityRef(id, CloudEntityKind.Folder, name, null),
            new[] { new CloudBreadcrumbEntry { Id = id, Name = name } },
            pushHistory: true).ConfigureAwait(true);
    }

    /// <summary>Unsigned / no token: open selected or first local-only root when present.</summary>
    public async Task TryInitializeLocalOnlyRootsAsync()
    {
        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        var unmapped = QuickStoreLocalRoot.UnmappedRoots(
            roots,
            SyncMappings.Select(m => m.LocalPath));
        if (unmapped.Count == 0)
            return;

        var selected = NotesRootSettings.ResolveSelected(settings, roots);
        var open = unmapped.FirstOrDefault(r =>
                       string.Equals(r, selected, StringComparison.OrdinalIgnoreCase))
                   ?? unmapped[0];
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

    private IEnumerable<CloudItemViewModel> BuildUnmappedLocalRootRows()
    {
        var settings = _settingsService.LoadSettings();
        var roots = QuickStoreLocalRoot.UnmappedRoots(
            NotesRootSettings.ResolveRoots(settings),
            SyncMappings.Select(m => m.LocalPath));
        foreach (var root in roots)
        {
            var id = QuickStoreLocalRoot.RootId(root);
            var name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name))
                name = root;
            _folderTreeLocalDirectory[id] = root;
            _folderTreeNames[id] = name;
            yield return new CloudItemViewModel
            {
                Id = id,
                Name = name,
                IsFolder = true,
                IsVirtualEntry = false,
                TypeGlyphOverride = "📂",
                SubtitleOverride = root,
                UpdateTime = Directory.Exists(root) ? Directory.GetLastWriteTimeUtc(root) : DateTime.UtcNow,
                Presence = CloudInteractiveListing.CloudPresenceKind.Unknown
            };
        }
    }

    /// <summary>
    /// AT-QSL1-2 / QSN1: surface unmapped NotesRootPaths on My Cloud listing (inject survives hydrate).
    /// Hub match uses canonical My Cloud when known; else CFL1 omit / known CloudRoot so Soft Ready
    /// disk paint before EnsureRoot still gets Notes (no await status).
    /// </summary>
    private void AppendUnmappedLocalRootRows(Guid folderId, List<CloudItemViewModel> fresh)
    {
        if (fresh == null)
            return;

        var isMyCloudHub = _myCloudRootId != Guid.Empty
            ? folderId == _myCloudRootId
            : ShouldOmitFolderTreeBrowseParent(folderId) || _knownCloudRootIds.Contains(folderId);
        if (!isMyCloudHub)
            return;

        var localRows = BuildUnmappedLocalRootRows().ToList();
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
    /// AT-QSL1-2 / QSN1: stack unmapped local roots as depth-0 Folders siblings under My Cloud
    /// so signed-in LastOpen ≠ My Cloud still shows Add-local entry points — including ASAP seed
    /// before GetEntities (Notes-first; no await status).
    /// </summary>
    private IReadOnlyList<CloudFolderTree.Node> MergeUnmappedLocalRootTreeNodes(
        Guid parentId,
        IReadOnlyList<CloudFolderTree.Node> folderKids)
    {
        if (!ShouldOmitFolderTreeBrowseParent(parentId))
            return folderKids;

        var localRows = BuildUnmappedLocalRootRows().ToList();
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

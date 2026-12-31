using System.IO;
using System.Linq;
using System.Windows.Input;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel
{
    private QuickStoreNotesPaneMode _quickStoreNotesMode = QuickStoreNotesPaneMode.HideNotes;
    private string? _quickStoreNotesFolderPath;
    /// <summary>LCO2: full CML1 union before look projection (contents). Null until first listing paint.</summary>
    private List<CloudItemViewModel>? _lookSourceListing;
    /// <summary>LCO2: cold start = Combined.</summary>
    private FolderLookMode _folderLookMode = FolderLookMode.Combined;

    /// <summary>LCO2 Quick store Folders look (Local · Cloud · Combined).</summary>
    public FolderLookMode FolderLookMode
    {
        get => _folderLookMode;
        set
        {
            if (_folderLookMode == value) return;
            _folderLookMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsLocalLook));
            OnPropertyChanged(nameof(IsCloudLook));
            OnPropertyChanged(nameof(IsCombinedLook));
            ApplyFolderLookProjection();
        }
    }

    public bool IsLocalLook
    {
        get => _folderLookMode == FolderLookMode.Local;
        set { if (value) FolderLookMode = FolderLookMode.Local; }
    }

    public bool IsCloudLook
    {
        get => _folderLookMode == FolderLookMode.Cloud;
        set { if (value) FolderLookMode = FolderLookMode.Cloud; }
    }

    public bool IsCombinedLook
    {
        get => _folderLookMode == FolderLookMode.Combined;
        set { if (value) FolderLookMode = FolderLookMode.Combined; }
    }

    /// <summary>
    /// LCO2: reproject tree + contents from cached union without SyncEngine reload.
    /// Soft-clears contents selection when the selected row is filtered out (SRP1 spirit).
    /// </summary>
    private void ApplyFolderLookProjection()
    {
        if (_lookSourceListing is { } source)
        {
            var keepId = SelectedItem is { } sel
                && CloudLookFilter.IsVisible(LookPresenceOf(sel), _folderLookMode)
                    ? sel.Id
                    : (Guid?)null;
            PaintListingThroughLook(source, keepId, reset: false);
        }

        RebuildFolderTreeRows();
    }

    /// <summary>
    /// FTD2/LCO2: listing Unknown falls back to Folders-tree presence so Local/Cloud
    /// contents agree with the tree after Combined coalesce.
    /// </summary>
    private CloudInteractiveListing.CloudPresenceKind LookPresenceOf(CloudItemViewModel item)
    {
        _folderTreePresence.TryGetValue(item.Id, out var tree);
        var treePresence = _folderTreePresence.ContainsKey(item.Id)
            ? tree
            : (CloudInteractiveListing.CloudPresenceKind?)null;
        var cloudInventoryId = item.Id != Guid.Empty
            && !CloudInteractiveListing.IsProvisionalLocalId(item.Id)
            && !QuickStoreLocalRoot.IsLocalBrowseId(item.Id);
        if ((!cloudInventoryId || treePresence is null)
            && ListedFolderId is { } listed
            && _folderTreeChildren.TryGetValue(listed, out var kids)
            && kids != null)
        {
            var match = kids.FirstOrDefault(k =>
                string.Equals(k.Name, item.Name, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                if (treePresence is null && _folderTreePresence.TryGetValue(match.Id, out var byLeaf))
                    treePresence = byLeaf;
                if (!cloudInventoryId
                    && match.Id != Guid.Empty
                    && !CloudInteractiveListing.IsProvisionalLocalId(match.Id)
                    && !QuickStoreLocalRoot.IsLocalBrowseId(match.Id))
                    cloudInventoryId = true;
            }
        }

        return CloudLookFilter.ResolveMappedLookPresence(
            item.Presence,
            treePresence,
            cloudInventoryId);
    }

    private void StampListingPresenceForLook(List<CloudItemViewModel> items)
    {
        if (items == null || items.Count == 0)
            return;
        foreach (var item in items)
        {
            if (item.Presence != CloudInteractiveListing.CloudPresenceKind.Unknown)
                continue;
            var resolved = LookPresenceOf(item);
            if (resolved == CloudInteractiveListing.CloudPresenceKind.Unknown)
            {
                if (item.IsFolder && IsFolderSynced(item.Id))
                {
                    item.Presence = CloudInteractiveListing.CloudPresenceKind.Both;
                    item.UnderSyncMap = true;
                }

                continue;
            }

            item.Presence = resolved;
            if (_folderTreeUnderMap.Contains(item.Id) || IsFolderSynced(item.Id))
                item.UnderSyncMap = true;
        }
    }

    /// <summary>QS1: local folder whose index.html drives the Notes pane (null when hidden).</summary>
    public string? QuickStoreNotesFolderPath => _quickStoreNotesFolderPath;

    public QuickStoreNotesPaneMode QuickStoreNotesMode => _quickStoreNotesMode;

    public bool ShowQuickStoreNotesPane =>
        QuickStoreNotesPaneVisibility.ShowNotesPane(_quickStoreNotesMode);

    /// <summary>QS1: contents list visible unless notes-only (still respects compact ShowListPane).</summary>
    public bool ShowQuickStoreContentsList =>
        QuickStoreNotesPaneVisibility.ShowFolderList(_quickStoreNotesMode) && ShowListPane;

    /// <summary>Raised when the Quick store Notes folder path changes (view opens/closes editor).</summary>
    public event Action<string?>? QuickStoreNotesFolderChanged;

    /// <summary>
    /// Recompute AT-QS1-4 visibility from the open folder's local mirror (NFR-SYNC-1 soft-miss → hide Notes).
    /// </summary>
    public void RefreshQuickStoreNotesPane()
    {
        string? local = null;
        if (CurrentEntity is { IsFolder: true } folder
            && TryGetFolderTreeLocalDirectory(folder.Id, out var dir))
        {
            local = dir;
        }
        else if (CurrentEntity is { IsFolder: false } file
                 && file.ParentId is { } parentId
                 && TryGetFolderTreeLocalDirectory(parentId, out var parentDir))
        {
            // File open: Notes pane follows the parent folder when it has index.
            local = parentDir;
        }

        var folderId = CurrentEntity is { IsFolder: true } openFolder
            ? openFolder.Id
            : CurrentEntity?.ParentId ?? Guid.Empty;
        QuickStoreNotesPaneMode mode;
        if (folderId != Guid.Empty
            && TryGetStoredFolderContentKind(folderId, out var storedKind)
            && !UiLocalDbSyncLds1.ShouldProbeDiskForStoredChromeOnClick(storeHasRow: true))
        {
            mode = FolderTreeStoredChrome.NotesModeFromContentKind(storedKind);
        }
        else if (folderId != Guid.Empty
                 && FolderTreeStoreHasRow(folderId)
                 && !UiLocalDbSyncLds1.ShouldProbeDiskForStoredChromeOnClick(storeHasRow: true))
        {
            mode = _folderTreeContentKind.TryGetValue(folderId, out var cachedKind)
                ? FolderTreeStoredChrome.NotesModeFromContentKind(cachedKind)
                : QuickStoreNotesPaneMode.HideNotes;
            ScheduleFolderTreeContentKindFill(folderId);
        }
        else
        {
            mode = QuickStoreNotesPaneVisibility.Decide(local);
        }

        var path = QuickStoreNotesPaneVisibility.ShowNotesPane(mode) ? local : null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { path = Path.GetFullPath(path); }
            catch { /* keep raw */ }
        }

        var modeChanged = mode != _quickStoreNotesMode;
        var pathChanged = !string.Equals(path, _quickStoreNotesFolderPath, StringComparison.OrdinalIgnoreCase);
        _quickStoreNotesMode = mode;
        _quickStoreNotesFolderPath = path;

        if (modeChanged || pathChanged)
        {
            OnPropertyChanged(nameof(QuickStoreNotesMode));
            OnPropertyChanged(nameof(QuickStoreNotesFolderPath));
            OnPropertyChanged(nameof(ShowQuickStoreNotesPane));
            OnPropertyChanged(nameof(ShowQuickStoreContentsList));
            CommandManager.InvalidateRequerySuggested();
            QuickStoreNotesFolderChanged?.Invoke(path);
        }
        else
        {
            // Compact layout may have changed ShowListPane without mode change.
            OnPropertyChanged(nameof(ShowQuickStoreContentsList));
        }
    }
}

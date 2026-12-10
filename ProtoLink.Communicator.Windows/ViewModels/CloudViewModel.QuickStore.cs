using System.IO;
using System.Windows.Input;
using ProtoLink.Communicator.Windows.Navigation;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel
{
    private QuickStoreNotesPaneMode _quickStoreNotesMode = QuickStoreNotesPaneMode.HideNotes;
    private string? _quickStoreNotesFolderPath;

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

        var mode = QuickStoreNotesPaneVisibility.Decide(local);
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

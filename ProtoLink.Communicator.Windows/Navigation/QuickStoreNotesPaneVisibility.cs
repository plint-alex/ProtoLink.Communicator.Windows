using System.IO;

namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// QS1 / AT-QS1-4: Notes pane vs folder contents list for the open Quick store folder.
/// Notes pane only when <c>index.html</c>/<c>index.htm</c> exists; notes-only hides the list;
/// both when index plus other non-Notes children; no index hides Notes.
/// </summary>
public enum QuickStoreNotesPaneMode
{
    /// <summary>No index — show folder list only.</summary>
    HideNotes = 0,
    /// <summary>Index only (plus Notes-owned note-page folders) — editor, hide list.</summary>
    NotesOnly = 1,
    /// <summary>Index plus sibling files/folders — editor and list.</summary>
    Both = 2
}

public static class QuickStoreNotesPaneVisibility
{
    public static bool ShowNotesPane(QuickStoreNotesPaneMode mode) =>
        mode is QuickStoreNotesPaneMode.NotesOnly or QuickStoreNotesPaneMode.Both;

    public static bool ShowFolderList(QuickStoreNotesPaneMode mode) =>
        mode is QuickStoreNotesPaneMode.HideNotes or QuickStoreNotesPaneMode.Both;

    /// <summary>
    /// QSH1: NotesOnly collapses the contents browse row so Notes fills the main pane.
    /// Uses mode (not ShowListPane) so compact entity preview still gets a row when the list is off for other reasons.
    /// </summary>
    public static bool ExpandFolderContentsBrowseRow(QuickStoreNotesPaneMode mode) =>
        mode != QuickStoreNotesPaneMode.NotesOnly;

    public static QuickStoreNotesPaneMode Decide(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return QuickStoreNotesPaneMode.HideNotes;

        string full;
        try
        {
            full = Path.GetFullPath(folderPath);
        }
        catch
        {
            return QuickStoreNotesPaneMode.HideNotes;
        }

        if (!Directory.Exists(full))
            return QuickStoreNotesPaneMode.HideNotes;

        if (!HasIndexFile(full))
            return QuickStoreNotesPaneMode.HideNotes;

        return HasNonNotesChildren(full)
            ? QuickStoreNotesPaneMode.Both
            : QuickStoreNotesPaneMode.NotesOnly;
    }

    public static bool HasIndexFile(string folderPath)
    {
        try
        {
            return File.Exists(Path.Combine(folderPath, "index.html"))
                   || File.Exists(Path.Combine(folderPath, "index.htm"));
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when the folder has a non-Notes-owned file or a subfolder that is not itself a note page
    /// (no index). Note-page subfolders (have index) do not force the contents list (E5a / QS1).
    /// </summary>
    public static bool HasNonNotesChildren(string folderPath)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(folderPath))
            {
                var name = Path.GetFileName(file);
                if (!NotesSiblingFiles.IsNotesOwnedFileName(name))
                    return true;
            }

            foreach (var dir in Directory.EnumerateDirectories(folderPath))
            {
                if (!HasIndexFile(dir))
                    return true;
            }

            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}

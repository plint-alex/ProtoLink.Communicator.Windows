using ProtoLink.Communicator.Windows.Services;

namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// LDS1 AT-LDS1-5: Folders-tree chrome lives in listing-cache / sync meta.
/// Rebuild and click display stored fields; they do not re-probe disk or rehash
/// when the store already has the row. Slightly stale paint is allowed.
/// </summary>
public static class FolderTreeStoredChrome
{
    public static bool ShouldRecalcOnPaint(bool storeHasField) => !storeHasField;

    public static bool ShouldProbeDiskOnClick(bool storeHasRow) => false;

    public static bool ShouldRehashOnPaint(bool storeHasHash) => false;

    public static string FormatPresence(CloudInteractiveListing.CloudPresenceKind presence) =>
        presence.ToString();

    public static bool TryParsePresence(
        string? stored,
        out CloudInteractiveListing.CloudPresenceKind presence)
    {
        presence = CloudInteractiveListing.CloudPresenceKind.Unknown;
        if (string.IsNullOrWhiteSpace(stored))
            return false;
        return Enum.TryParse(stored, ignoreCase: true, out presence)
               && presence != CloudInteractiveListing.CloudPresenceKind.Unknown;
    }

    public static string FormatContentKind(CloudInteractiveListing.FolderContentKind kind) =>
        kind.ToString();

    public static bool TryParseContentKind(
        string? stored,
        out CloudInteractiveListing.FolderContentKind kind)
    {
        kind = CloudInteractiveListing.FolderContentKind.Plain;
        if (string.IsNullOrWhiteSpace(stored))
            return false;
        return Enum.TryParse(stored, ignoreCase: true, out kind);
    }

    public static QuickStoreNotesPaneMode NotesModeFromContentKind(
        CloudInteractiveListing.FolderContentKind kind) => kind switch
    {
        CloudInteractiveListing.FolderContentKind.Note => QuickStoreNotesPaneMode.NotesOnly,
        CloudInteractiveListing.FolderContentKind.NoteMixed => QuickStoreNotesPaneMode.Both,
        _ => QuickStoreNotesPaneMode.HideNotes
    };
}

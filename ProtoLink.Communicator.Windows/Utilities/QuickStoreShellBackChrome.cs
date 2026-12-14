using ProtoLink.Communicator.Windows.Navigation;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// QBP1 / TWX1 / NBP1 — Quick store/Cloud ← Back visibility: show only when the Folders tree is
/// off-screen (narrow contents). Wide two-pane always paints the tree ⇒ never show ←.
/// Hard XOR with tree paint (AT-TWX1-2). Placement lives in shell Settings/actions panel
/// (CLOSED WSA1), not list-chrome strip. Open-note uses this same gate (no note-panel ←).
/// </summary>
public static class QuickStoreShellBackChrome
{
    /// <summary>Same compact breakpoint as CloudView / CloudExplorerColumnLayout / NotesView.</summary>
    public const double CompactBreakpoint = CloudExplorerColumnLayout.CompactBreakpoint;

    public static bool ShouldShowShellBack(
        bool isCompactLayout,
        CloudExplorerColumnLayout.CompactPanel panel,
        bool showFolderTree,
        bool canGoBack) =>
        isCompactLayout
        && canGoBack
        && CloudExplorerColumnLayout.MayPaintBackChrome(isCompactLayout, panel, showFolderTree);

    /// <summary>
    /// NBP1 — open-note ← visibility matches folder contents (same MayPaintBackChrome XOR).
    /// Note open does not invent a separate gate; shell TabToolbar hosts the control.
    /// </summary>
    public static bool ShouldShowShellBackForOpenNote(
        bool isCompactLayout,
        CloudExplorerColumnLayout.CompactPanel panel,
        bool showFolderTree,
        bool canGoBack) =>
        ShouldShowShellBack(isCompactLayout, panel, showFolderTree, canGoBack);
}

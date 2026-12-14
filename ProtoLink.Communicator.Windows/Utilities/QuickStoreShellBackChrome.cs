using ProtoLink.Communicator.Windows.Navigation;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// QBP1 / TWX1 — Quick store/Cloud ← Back visibility: show only when the Folders tree is
/// off-screen (narrow contents). Wide two-pane always paints the tree ⇒ never show ←.
/// Hard XOR with tree paint (AT-TWX1-2). Placement lives in shell Settings/actions panel
/// (CLOSED WSA1), not list-chrome strip.
/// </summary>
public static class QuickStoreShellBackChrome
{
    /// <summary>Same compact breakpoint as CloudView / CloudExplorerColumnLayout.</summary>
    public const double CompactBreakpoint = CloudExplorerColumnLayout.CompactBreakpoint;

    public static bool ShouldShowShellBack(
        bool isCompactLayout,
        CloudExplorerColumnLayout.CompactPanel panel,
        bool showFolderTree,
        bool canGoBack) =>
        isCompactLayout
        && canGoBack
        && CloudExplorerColumnLayout.MayPaintBackChrome(isCompactLayout, panel, showFolderTree);
}

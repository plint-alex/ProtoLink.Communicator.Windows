namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// Cloud Explorer column policy (E9 / E9d / E9e / E9h).
/// Wide (≥700): E9e two-panel. Narrow (&lt;700): E9h tree XOR contents.
/// </summary>
public static class CloudExplorerColumnLayout
{
    /// <summary>Binding breakpoint — same as <c>CloudView.CompactBreakpoint</c> and Android <c>CloudNarrowShell</c>.</summary>
    public const double CompactBreakpoint = 700;

    /// <summary>E9h compact stack: Folders tree or folder contents (never both).</summary>
    public enum CompactPanel
    {
        Tree,
        Contents
    }

    /// <summary>Narrow = shell width strictly below 700 logical px.</summary>
    public static bool IsNarrow(double width) => width > 0 && width < CompactBreakpoint;

    public static CompactPanel ColdOpenPanel() => CompactPanel.Tree;

    public static CompactPanel AfterOpenFolderFromTree() => CompactPanel.Contents;

    public static CompactPanel AfterOpenBrowseTarget() => CompactPanel.Contents;

    public static CompactPanel AfterBackToTree() => CompactPanel.Tree;

    /// <summary>
    /// AT-CE15 / E9d (wide only): reserve the Folders column + splitter when the tree has rows.
    /// Compact uses <see cref="ShouldShowTreePanel"/> XOR instead — never a side-by-side tree strip.
    /// </summary>
    public static bool ShouldReserveTreeColumn(bool isCompactLayout, bool showFolderTree)
        => !isCompactLayout && showFolderTree;

    /// <summary>
    /// AT-CE16 / E9e / QDN1: when the Folders tree is reserved on wide <strong>and</strong> open-file
    /// preview needs the Entity pane, stack contents above preview. Folder CIP2 facts moved to Info popup —
    /// do not stack a lasting info strip under folder browse.
    /// </summary>
    public static bool ShouldStackBrowsePanes(
        bool isCompactLayout,
        bool showFolderTree,
        bool showEntityPreview)
        => ShouldReserveTreeColumn(isCompactLayout, showFolderTree) && showEntityPreview;

    /// <summary>Legacy E9e alias — assumes preview/entity pane is present.</summary>
    public static bool ShouldStackBrowsePanes(bool isCompactLayout, bool showFolderTree)
        => ShouldStackBrowsePanes(isCompactLayout, showFolderTree, showEntityPreview: true);

    /// <summary>
    /// Wide layout always shows exactly two panes: contents|info (empty tree) or tree|combined (populated).
    /// </summary>
    public static int WideVisiblePaneCount(bool showFolderTree)
    {
        _ = showFolderTree; // both states are two panes (AT-CE16)
        return 2;
    }

    /// <summary>
    /// Whether the Folders tree panel should paint.
    /// Wide: when non-empty. Narrow: only when stack is on Tree.
    /// </summary>
    public static bool ShouldShowTreePanel(bool isCompactLayout, CompactPanel panel, bool showFolderTree)
    {
        if (!showFolderTree) return false;
        return !isCompactLayout || panel == CompactPanel.Tree;
    }

    /// <summary>
    /// Whether the contents/details panel should paint.
    /// Wide: always. Narrow with tree: only when stack is on Contents.
    /// Narrow without tree: contents only (E9d empty-tree).
    /// </summary>
    public static bool ShouldShowContentsPanel(bool isCompactLayout, CompactPanel panel, bool showFolderTree)
    {
        if (!isCompactLayout) return true;
        if (!showFolderTree) return true;
        return panel == CompactPanel.Contents;
    }

    /// <summary>AT-CE26 / HBT1: visible Back → tree when narrow contents with a Folders tree (tree off-screen).</summary>
    public static bool ShouldShowBackToTree(bool isCompactLayout, CompactPanel panel, bool showFolderTree)
        => isCompactLayout && showFolderTree && panel == CompactPanel.Contents;

    /// <summary>
    /// HBT1 / AT-HBT1: ← chrome may paint only when the Folders tree panel is <strong>not</strong> painted.
    /// Wide two-pane and narrow panel=tree keep Back hidden; narrow contents (tree off-screen) may show it.
    /// </summary>
    public static bool MayPaintBackChrome(bool isCompactLayout, CompactPanel panel, bool showFolderTree)
        => !ShouldShowTreePanel(isCompactLayout, panel, showFolderTree);

    /// <summary>
    /// HBT1 / QBP1 shell ←: compact + CanGoBack + tree panel not painted.
    /// Placement is shell Settings/actions panel (not list-chrome strip).
    /// </summary>
    public static bool ShouldShowShellBack(
        bool isCompactLayout,
        CompactPanel panel,
        bool showFolderTree,
        bool canGoBack)
        => isCompactLayout
           && canGoBack
           && MayPaintBackChrome(isCompactLayout, panel, showFolderTree);

    /// <summary>Legacy alias — QBP1 moved ← out of list chrome; prefer <see cref="ShouldShowShellBack"/>.</summary>
    public static bool ShouldShowCompactListBack(
        bool isCompactLayout,
        CompactPanel panel,
        bool showFolderTree,
        bool canGoBack,
        bool showListPane)
        => showListPane
           && ShouldShowShellBack(isCompactLayout, panel, showFolderTree, canGoBack);
}

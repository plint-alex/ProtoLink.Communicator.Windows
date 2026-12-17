using ProtoLink.Communicator.Windows.Navigation;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class CloudExplorerColumnLayoutTests
{
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    public void ShouldReserveTreeColumn_MatchesE9dWidePolicy(bool compact, bool showTree, bool expected)
    {
        Assert.Equal(expected, CloudExplorerColumnLayout.ShouldReserveTreeColumn(compact, showTree));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    public void ShouldStackBrowsePanes_MatchesE9eWidePolicy_WhenPreviewPresent(bool compact, bool showTree, bool expected)
    {
        // Legacy 2-arg overload assumes preview present (pre-QDN1 callers).
        Assert.Equal(expected, CloudExplorerColumnLayout.ShouldStackBrowsePanes(compact, showTree));
        Assert.Equal(expected, CloudExplorerColumnLayout.ShouldStackBrowsePanes(compact, showTree, showEntityPreview: true));
        Assert.False(CloudExplorerColumnLayout.ShouldStackBrowsePanes(compact, showTree, showEntityPreview: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WideVisiblePaneCount_AlwaysTwo(bool showTree)
    {
        Assert.Equal(2, CloudExplorerColumnLayout.WideVisiblePaneCount(showTree));
    }

    [Fact]
    public void CompactBreakpoint_Is700()
    {
        Assert.Equal(700, CloudExplorerColumnLayout.CompactBreakpoint);
        Assert.True(CloudExplorerColumnLayout.IsNarrow(699));
        Assert.False(CloudExplorerColumnLayout.IsNarrow(700));
        Assert.False(CloudExplorerColumnLayout.IsNarrow(0));
        Assert.False(CloudExplorerColumnLayout.IsNarrow(1200));
    }

    [Fact]
    public void ColdOpen_AndStackTransitions_MatchE9h()
    {
        Assert.Equal(CloudExplorerColumnLayout.CompactPanel.Tree, CloudExplorerColumnLayout.ColdOpenPanel());
        Assert.Equal(
            CloudExplorerColumnLayout.CompactPanel.Contents,
            CloudExplorerColumnLayout.AfterOpenFolderFromTree());
        Assert.Equal(
            CloudExplorerColumnLayout.CompactPanel.Contents,
            CloudExplorerColumnLayout.AfterOpenBrowseTarget());
        Assert.Equal(
            CloudExplorerColumnLayout.CompactPanel.Tree,
            CloudExplorerColumnLayout.AfterBackToTree());
    }

    [Fact]
    public void Narrow_Xor_TreeOrContents_NeverBoth()
    {
        var tree = CloudExplorerColumnLayout.CompactPanel.Tree;
        var contents = CloudExplorerColumnLayout.CompactPanel.Contents;

        Assert.True(CloudExplorerColumnLayout.ShouldShowTreePanel(true, tree, showFolderTree: true));
        Assert.False(CloudExplorerColumnLayout.ShouldShowContentsPanel(true, tree, showFolderTree: true));

        Assert.False(CloudExplorerColumnLayout.ShouldShowTreePanel(true, contents, showFolderTree: true));
        Assert.True(CloudExplorerColumnLayout.ShouldShowContentsPanel(true, contents, showFolderTree: true));
    }

    [Fact]
    public void Wide_ShowsBoth_WhenTreePresent()
    {
        var tree = CloudExplorerColumnLayout.CompactPanel.Tree;
        Assert.True(CloudExplorerColumnLayout.ShouldShowTreePanel(false, tree, true));
        Assert.True(CloudExplorerColumnLayout.ShouldShowContentsPanel(false, tree, true));
        Assert.True(CloudExplorerColumnLayout.ShouldShowTreePanel(false, CloudExplorerColumnLayout.CompactPanel.Contents, true));
        Assert.True(CloudExplorerColumnLayout.ShouldShowContentsPanel(false, CloudExplorerColumnLayout.CompactPanel.Contents, true));
    }

    [Fact]
    public void EmptyTree_ContentsOnly_NarrowAndWide()
    {
        Assert.False(CloudExplorerColumnLayout.ShouldShowTreePanel(true, CloudExplorerColumnLayout.CompactPanel.Tree, false));
        Assert.True(CloudExplorerColumnLayout.ShouldShowContentsPanel(true, CloudExplorerColumnLayout.CompactPanel.Tree, false));
        Assert.False(CloudExplorerColumnLayout.ShouldShowTreePanel(false, CloudExplorerColumnLayout.CompactPanel.Tree, false));
        Assert.True(CloudExplorerColumnLayout.ShouldShowContentsPanel(false, CloudExplorerColumnLayout.CompactPanel.Tree, false));
    }

    [Fact]
    public void BackToTree_OnlyOnNarrowContentsWithTree()
    {
        Assert.True(CloudExplorerColumnLayout.ShouldShowBackToTree(
            true, CloudExplorerColumnLayout.CompactPanel.Contents, true));
        Assert.False(CloudExplorerColumnLayout.ShouldShowBackToTree(
            true, CloudExplorerColumnLayout.CompactPanel.Tree, true));
        Assert.False(CloudExplorerColumnLayout.ShouldShowBackToTree(
            false, CloudExplorerColumnLayout.CompactPanel.Contents, true));
        Assert.False(CloudExplorerColumnLayout.ShouldShowBackToTree(
            true, CloudExplorerColumnLayout.CompactPanel.Contents, false));
    }

    [Fact]
    public void Hbt1_MayPaintBackChrome_HiddenWhenTreePanelVisible()
    {
        var tree = CloudExplorerColumnLayout.CompactPanel.Tree;
        var contents = CloudExplorerColumnLayout.CompactPanel.Contents;

        // Wide + tree rows ⇒ tree painted ⇒ Back chrome hidden.
        Assert.False(CloudExplorerColumnLayout.MayPaintBackChrome(false, tree, true));
        Assert.False(CloudExplorerColumnLayout.MayPaintBackChrome(false, contents, true));
        // Narrow tree panel ⇒ Back hidden.
        Assert.False(CloudExplorerColumnLayout.MayPaintBackChrome(true, tree, true));
        // Narrow contents (tree off-screen) ⇒ Back may paint.
        Assert.True(CloudExplorerColumnLayout.MayPaintBackChrome(true, contents, true));
        // Empty tree ⇒ tree not painted ⇒ may paint (history Back / no co-visible tree).
        Assert.True(CloudExplorerColumnLayout.MayPaintBackChrome(true, tree, false));
        Assert.True(CloudExplorerColumnLayout.MayPaintBackChrome(false, tree, false));
    }

    [Fact]
    public void Hbt1_ShowShellBack_RequiresTreeOffScreen()
    {
        var tree = CloudExplorerColumnLayout.CompactPanel.Tree;
        var contents = CloudExplorerColumnLayout.CompactPanel.Contents;

        Assert.True(CloudExplorerColumnLayout.ShouldShowShellBack(
            true, contents, true, canGoBack: true));
        Assert.False(CloudExplorerColumnLayout.ShouldShowShellBack(
            true, tree, true, canGoBack: true));
        Assert.False(CloudExplorerColumnLayout.ShouldShowShellBack(
            false, contents, true, canGoBack: true));
        Assert.False(CloudExplorerColumnLayout.ShouldShowShellBack(
            true, contents, true, canGoBack: false));
    }

    [Fact]
    public void Hbt1_ShowCompactListBack_LegacyAlias_RequiresListPane()
    {
        var contents = CloudExplorerColumnLayout.CompactPanel.Contents;
        Assert.True(CloudExplorerColumnLayout.ShouldShowCompactListBack(
            true, contents, true, canGoBack: true, showListPane: true));
        Assert.False(CloudExplorerColumnLayout.ShouldShowCompactListBack(
            true, contents, true, canGoBack: true, showListPane: false));
    }

    /// <summary>TWX1 AT-TWX1-1: wide + rows ⇒ tree stays painted regardless of compact panel leftover.</summary>
    [Fact]
    public void Twx1_WidePermanence_TreeStaysRegardlessOfCompactPanel()
    {
        var tree = CloudExplorerColumnLayout.CompactPanel.Tree;
        var contents = CloudExplorerColumnLayout.CompactPanel.Contents;

        Assert.True(CloudExplorerColumnLayout.MustKeepWideTreePainted(false, true));
        Assert.False(CloudExplorerColumnLayout.MustKeepWideTreePainted(false, false));
        Assert.False(CloudExplorerColumnLayout.MustKeepWideTreePainted(true, true));

        Assert.True(CloudExplorerColumnLayout.ShouldShowTreePanel(false, tree, true));
        Assert.True(CloudExplorerColumnLayout.ShouldShowTreePanel(false, contents, true));
        Assert.True(CloudExplorerColumnLayout.ShouldShowContentsPanel(false, contents, true));
        Assert.False(CloudExplorerColumnLayout.MayPaintBackChrome(false, contents, true));
        Assert.False(CloudExplorerColumnLayout.ShouldShowShellBack(false, contents, true, canGoBack: true));
    }

    /// <summary>TWX1 AT-TWX1-2: tree painted XOR MayPaintBackChrome for every compact/panel/rows combo.</summary>
    [Theory]
    [InlineData(false, CloudExplorerColumnLayout.CompactPanel.Tree, true)]
    [InlineData(false, CloudExplorerColumnLayout.CompactPanel.Contents, true)]
    [InlineData(true, CloudExplorerColumnLayout.CompactPanel.Tree, true)]
    [InlineData(true, CloudExplorerColumnLayout.CompactPanel.Contents, true)]
    [InlineData(false, CloudExplorerColumnLayout.CompactPanel.Tree, false)]
    [InlineData(true, CloudExplorerColumnLayout.CompactPanel.Contents, false)]
    public void Twx1_HardXor_TreePaintedVsMayPaintBack(
        bool compact,
        CloudExplorerColumnLayout.CompactPanel panel,
        bool showTree)
    {
        Assert.True(CloudExplorerColumnLayout.TreeXorBackHolds(compact, panel, showTree));
        var painted = CloudExplorerColumnLayout.ShouldShowTreePanel(compact, panel, showTree);
        Assert.False(painted && CloudExplorerColumnLayout.ShouldShowShellBack(
            compact, panel, showTree, canGoBack: true));
    }

    /// <summary>FTV1 AT-FTV1-1/3: wide + rows ⇒ never contents-only hide; hide only narrow contents.</summary>
    [Fact]
    public void Ftv1_WideNeverContentsOnlyHide_NarrowHideOnlyWithContents()
    {
        Assert.True(CloudExplorerColumnLayout.WideContentsOnlyWithoutTreeForbidden(
            isCompactLayout: false, showFolderTree: true));
        Assert.False(CloudExplorerColumnLayout.WideContentsOnlyWithoutTreeForbidden(
            isCompactLayout: true, showFolderTree: true));
        Assert.False(CloudExplorerColumnLayout.WideContentsOnlyWithoutTreeForbidden(
            isCompactLayout: false, showFolderTree: false));

        Assert.True(CloudExplorerColumnLayout.MayHideTreeForNarrowContents(
            true, CloudExplorerColumnLayout.CompactPanel.Contents, showFolderTree: true));
        Assert.False(CloudExplorerColumnLayout.MayHideTreeForNarrowContents(
            false, CloudExplorerColumnLayout.CompactPanel.Contents, showFolderTree: true));
        Assert.False(CloudExplorerColumnLayout.MayHideTreeForNarrowContents(
            true, CloudExplorerColumnLayout.CompactPanel.Tree, showFolderTree: true));

        // AT-FTV1-2: when tree hidden on narrow contents, Back may paint (XOR).
        Assert.True(CloudExplorerColumnLayout.MayPaintBackChrome(
            true, CloudExplorerColumnLayout.CompactPanel.Contents, true));
        Assert.True(CloudExplorerColumnLayout.ShouldShowShellBack(
            true, CloudExplorerColumnLayout.CompactPanel.Contents, true, canGoBack: true));
    }
}

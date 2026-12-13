using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>QBP1 — Quick store ← in Settings/actions panel; hide when Folders tree visible (offline).</summary>
[Trait("Category", "Offline")]
public class QuickStoreQbp1BackChromeTests
{
    [Theory]
    // Wide + tree ⇒ hide
    [InlineData(false, CloudExplorerColumnLayout.CompactPanel.Contents, true, true, false)]
    // Narrow tree panel ⇒ hide
    [InlineData(true, CloudExplorerColumnLayout.CompactPanel.Tree, true, true, false)]
    // Narrow + empty tree + canGoBack (history) ⇒ show (tree not painted)
    [InlineData(true, CloudExplorerColumnLayout.CompactPanel.Contents, false, true, true)]
    // Narrow contents + tree + cannot go back ⇒ hide
    [InlineData(true, CloudExplorerColumnLayout.CompactPanel.Contents, true, false, false)]
    // Narrow contents + tree off-screen + canGoBack ⇒ show
    [InlineData(true, CloudExplorerColumnLayout.CompactPanel.Contents, true, true, true)]
    public void ShouldShowShellBack_OnlyNarrowContentsTreeOffScreen(
        bool compact,
        CloudExplorerColumnLayout.CompactPanel panel,
        bool showFolderTree,
        bool canGoBack,
        bool expected)
    {
        Assert.Equal(
            expected,
            QuickStoreShellBackChrome.ShouldShowShellBack(compact, panel, showFolderTree, canGoBack));
        Assert.Equal(
            expected,
            CloudExplorerColumnLayout.ShouldShowShellBack(compact, panel, showFolderTree, canGoBack));
    }

    [Fact]
    public void CompactBreakpoint_MatchesCloudLayout()
    {
        Assert.Equal(
            CloudExplorerColumnLayout.CompactBreakpoint,
            QuickStoreShellBackChrome.CompactBreakpoint);
        Assert.Equal(700, QuickStoreShellBackChrome.CompactBreakpoint);
    }

    [Fact]
    public void ShellTabToolbar_QuickStoreBack_LastLeftOfSettings()
    {
        var ids = ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.QuickStoreTabIndex);
        Assert.Equal(4, ids.Count);
        Assert.Equal(ShellTabToolbarChrome.QuickStoreBackActionId, ids[^1]);
        Assert.Contains(ShellTabToolbarChrome.CloudRefreshActionId, ids);
        Assert.Contains(ShellTabToolbarChrome.CloudAddLocalActionId, ids);
        Assert.Contains(ShellTabToolbarChrome.CloudMapLocalActionId, ids);
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.QuickStoreBackActionId));
        Assert.True(ShellTabToolbarChrome.IsQuickStoreChromeAction(ShellTabToolbarChrome.QuickStoreBackActionId));
        Assert.Contains("quick-store-back", ShellTabToolbarChrome.QuickStoreBackActionId, StringComparison.Ordinal);

        var mainXaml = ReadSource("ProtoLink.Communicator.Windows", "MainWindow.xaml");
        var toolbarIdx = mainXaml.IndexOf("TabToolbarPanel", StringComparison.Ordinal);
        var settingsIdx = mainXaml.IndexOf("SettingsButtonInTemplate", StringComparison.Ordinal);
        Assert.True(toolbarIdx >= 0 && settingsIdx > toolbarIdx,
            "TabToolbarPanel (← host) must sit left of SettingsButtonInTemplate");
    }

    [Fact]
    public void CloudView_NoListChromeBack_ShellOwnsSlot()
    {
        var cloudXaml = ReadSource("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.Contains("QBP1", cloudXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowCompactListBack", cloudXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowShellBack", cloudXaml, StringComparison.Ordinal);

        var chrome = ReadSource(
            "ProtoLink.Communicator.Windows", "Utilities", "ShellTabToolbarChrome.cs");
        Assert.Contains("QuickStoreBackActionId", chrome, StringComparison.Ordinal);
        Assert.Contains("quick-store-back", chrome, StringComparison.Ordinal);
        Assert.Contains("QBP1", chrome, StringComparison.Ordinal);
    }

    private static string ReadSource(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(
                new[] { dir.FullName }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = dir.Parent;
        }

        throw new FileNotFoundException(string.Join(Path.DirectorySeparatorChar, relativeParts));
    }
}

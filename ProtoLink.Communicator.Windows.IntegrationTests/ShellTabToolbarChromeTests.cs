using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class ShellTabToolbarChromeTests
{
    [Fact]
    public void PermanentActionIds_Messenger_IsMca1NewGroupPlusMbp1Back()
    {
        var ids = ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.MessengerTabIndex);
        Assert.Equal(
            new[]
            {
                ShellTabToolbarChrome.MessengerNewGroupActionId,
                ShellTabToolbarChrome.MessengerBackActionId
            },
            ids);
        Assert.True(ShellTabToolbarChrome.IsMessengerChromeAction(ShellTabToolbarChrome.MessengerNewGroupActionId));
        Assert.True(ShellTabToolbarChrome.IsMessengerChromeAction(ShellTabToolbarChrome.MessengerBackActionId));
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.MessengerNewGroupActionId));
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.MessengerBackActionId));
        Assert.Equal(ShellTabToolbarChrome.MessengerBackActionId, ids[^1]);
    }

    [Fact]
    public void PermanentActionIds_QuickStore_IsCloudChromePlusQbp1Back()
    {
        var ids = ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.QuickStoreTabIndex);
        Assert.Equal(4, ids.Count);
        Assert.All(ids, id => Assert.True(ShellTabToolbarChrome.IsQuickStoreChromeAction(id)));
        Assert.Contains(ShellTabToolbarChrome.CloudRefreshActionId, ids);
        Assert.Contains(ShellTabToolbarChrome.CloudAddLocalActionId, ids);
        Assert.Contains(ShellTabToolbarChrome.CloudMapLocalActionId, ids);
        Assert.Contains(ShellTabToolbarChrome.QuickStoreBackActionId, ids);
        Assert.DoesNotContain(ShellTabToolbarChrome.NotesMapRootActionId, ids);
        Assert.Equal(
            new[]
            {
                ShellTabToolbarChrome.CloudRefreshActionId,
                ShellTabToolbarChrome.CloudAddLocalActionId,
                ShellTabToolbarChrome.CloudMapLocalActionId,
                ShellTabToolbarChrome.QuickStoreBackActionId
            },
            ids);
    }

    [Fact]
    public void PermanentActionIds_LegacyNotesAndCloudAliases_SameAsQuickStore()
    {
        var qs = ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.QuickStoreTabIndex);
        Assert.Equal(qs, ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.NotesTabIndex));
        Assert.Equal(qs, ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.CloudTabIndex));
    }

    [Fact]
    public void PermanentCreateAndDownload_StillOffGear()
    {
        Assert.False(ShellTabToolbarChrome.AllowsPermanentCreateActions(ShellTabToolbarChrome.QuickStoreTabIndex));
        Assert.False(ShellTabToolbarChrome.AllowsPermanentDownloadOpenActions(ShellTabToolbarChrome.QuickStoreTabIndex));
    }

    [Fact]
    public void WiredPermanent_QuickStoreAndMessengerBack()
    {
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.CloudRefreshActionId));
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.CloudAddLocalActionId));
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.CloudMapLocalActionId));
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.QuickStoreBackActionId));
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.MessengerNewGroupActionId));
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.MessengerBackActionId));
        Assert.False(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.NotesAddRootActionId));
        Assert.False(ShellTabToolbarChrome.IsWiredPermanentAction("upload"));
        Assert.False(ShellTabToolbarChrome.IsCloudChromeAction(ShellTabToolbarChrome.NotesAddRootActionId));
        Assert.False(ShellTabToolbarChrome.IsCloudChromeAction(ShellTabToolbarChrome.MessengerBackActionId));
        Assert.False(ShellTabToolbarChrome.IsCloudChromeAction(ShellTabToolbarChrome.MessengerNewGroupActionId));
        Assert.True(ShellTabToolbarChrome.IsCloudChromeAction(ShellTabToolbarChrome.QuickStoreBackActionId));
    }

    [Fact]
    public void MainWindow_ShellChrome_Wsa1_TabsBottom_ActionsTop()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? xamlPath = null;
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "MainWindow.xaml");
            if (File.Exists(candidate))
            {
                xamlPath = candidate;
                break;
            }
            dir = dir.Parent;
        }
        Assert.NotNull(xamlPath);
        var xaml = File.ReadAllText(xamlPath!);
        Assert.Contains("WSA1", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Shell top actions\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Shell bottom tabs\"", xaml, StringComparison.Ordinal);

        var topIdx = xaml.IndexOf("Shell top actions", StringComparison.Ordinal);
        var contentIdx = xaml.IndexOf("PART_SelectedContentHost", StringComparison.Ordinal);
        var tabsIdx = xaml.IndexOf("Shell bottom tabs", StringComparison.Ordinal);
        Assert.True(topIdx >= 0 && contentIdx > topIdx && tabsIdx > contentIdx,
            "Template order must be top actions → content → bottom tabs");

        var bottomSlice = xaml[tabsIdx..];
        // STP1/STR1: TabPanel + ShellTabStatusSlot same bottom panel; status to the right of tabs.
        Assert.Contains("IsItemsHost=\"True\"", bottomSlice, StringComparison.Ordinal);
        Assert.Contains("TabPanel", bottomSlice, StringComparison.Ordinal);
        Assert.Contains("ShellTabStatusSlot", bottomSlice, StringComparison.Ordinal);
        var tabPanelIdx = bottomSlice.IndexOf("TabPanel", StringComparison.Ordinal);
        var statusIdx = bottomSlice.IndexOf("ShellTabStatusSlot", StringComparison.Ordinal);
        Assert.True(tabPanelIdx >= 0 && statusIdx > tabPanelIdx,
            "STR1: TabPanel must precede ShellTabStatusSlot (status right of tabs, same row)");
        Assert.Contains("Grid.Column=\"0\"", bottomSlice, StringComparison.Ordinal);
        Assert.Contains("Grid.Column=\"1\"", bottomSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("SettingsButtonInTemplate", bottomSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("TabToolbarPanel", bottomSlice, StringComparison.Ordinal);

        Assert.Contains("Grid.Row=\"0\" Background=\"{DynamicResource ToolbarBackground}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Grid.Row=\"1\" ContentSource=\"SelectedContent\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Grid.Row=\"2\" Background=\"{DynamicResource ToolbarBackground}\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindow_ShellBottomTabs_Wti1_IconsFlipped_ChromeAttachesTop()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? xamlPath = null;
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "MainWindow.xaml");
            if (File.Exists(candidate))
            {
                xamlPath = candidate;
                break;
            }
            dir = dir.Parent;
        }
        Assert.NotNull(xamlPath);
        var xaml = File.ReadAllText(xamlPath!);

        Assert.Contains("WTI1", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Key=\"ShellBottomTabItem\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ScaleTransform ScaleY=\"-1\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Messenger tab icon\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Quick store tab icon\"", xaml, StringComparison.Ordinal);
        // Selected chrome attaches toward content above the bottom strip.
        Assert.Contains("BorderThickness\" Value=\"0,2,0,0\"", xaml, StringComparison.Ordinal);
        // WSA1 soft: Settings stay on top chrome, not bottom tab strip.
        var tabsIdx = xaml.IndexOf("Shell bottom tabs", StringComparison.Ordinal);
        Assert.True(tabsIdx > 0);
        Assert.DoesNotContain("SettingsButtonInTemplate", xaml[tabsIdx..], StringComparison.Ordinal);
    }
}

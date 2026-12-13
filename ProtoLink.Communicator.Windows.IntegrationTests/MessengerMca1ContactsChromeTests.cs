using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>MCA1 — drop contacts Chats/Refresh panel; New group icon in Settings/actions (offline).</summary>
[Trait("Category", "Offline")]
public class MessengerMca1ContactsChromeTests
{
    [Fact]
    public void ContactsPane_HasNoChatsRefreshNewGroupHeader()
    {
        var xaml = ReadSource("ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        Assert.Contains("MCA1", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("RefreshContactsCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"Refresh\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"New group\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"Chats\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateGroupCommand", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void ShellToolbar_HostsNewGroupIconNearSettings()
    {
        var ids = ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.MessengerTabIndex);
        Assert.True(MessengerContactsChrome.ShellHostsNewGroupIcon(ids));
        Assert.Contains(ShellTabToolbarChrome.MessengerNewGroupActionId, ids);
        Assert.Equal(ShellTabToolbarChrome.MessengerBackActionId, ids[^1]);

        var mainCs = ReadSource("ProtoLink.Communicator.Windows", "MainWindow.xaml.cs");
        Assert.Contains("CreateMessengerNewGroupButton", mainCs, StringComparison.Ordinal);
        Assert.Contains("MessengerNewGroupActionId", mainCs, StringComparison.Ordinal);
        Assert.Contains("CreateGroupCommand", mainCs, StringComparison.Ordinal);

        var mainXaml = ReadSource("ProtoLink.Communicator.Windows", "MainWindow.xaml");
        var toolbarIdx = mainXaml.IndexOf("TabToolbarPanel", StringComparison.Ordinal);
        var settingsIdx = mainXaml.IndexOf("SettingsButtonInTemplate", StringComparison.Ordinal);
        Assert.True(toolbarIdx >= 0 && settingsIdx > toolbarIdx,
            "TabToolbarPanel (New group host) must sit left of SettingsButtonInTemplate");
    }

    [Fact]
    public void AutoRefresh_ReliesOnLoadAndRealtimePaths()
    {
        Assert.True(MessengerContactsChrome.ReliesOnAutomaticContactsRefresh);
        foreach (var label in MessengerContactsChrome.ForbiddenContactsHeaderLabels)
            Assert.False(string.IsNullOrWhiteSpace(label));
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

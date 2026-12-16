using System.IO;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// STP1 — shell tabs always visible; status texts live in the tabs panel; idle blanks text only.
/// </summary>
[Trait("Category", "Offline")]
public class ShellTabStatusPanelTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repo root with ProtoLink.Communicator.Windows.sln not found.");
    }

    [Fact]
    public void TabsAlwaysVisible_IsTrue()
    {
        Assert.True(ShellTabStatusPanel.TabsAlwaysVisible);
    }

    [Fact]
    public void ShowStatusText_BlankWhenIdle_VisibleWhenBusy()
    {
        Assert.False(ShellTabStatusPanel.ShowStatusText(null));
        Assert.False(ShellTabStatusPanel.ShowStatusText(""));
        Assert.False(ShellTabStatusPanel.ShowStatusText("   "));
        Assert.True(ShellTabStatusPanel.ShowStatusText(MessengerStatusStrip.LoadingStatus));
        Assert.True(ShellTabStatusPanel.ShowStatusText("Syncing…"));
    }

    [Fact]
    public void ResolveDisplayText_Messenger_UsesBottomStatus_IdleNull()
    {
        Assert.Null(ShellTabStatusPanel.ResolveDisplayText(
            AuthShellGate.MessengerTabIndex,
            messengerBottomStatus: null,
            cloudStatusText: "Syncing…",
            cloudShowNetworkBanner: false,
            cloudShowStatusBanner: true));

        Assert.Equal(
            MessengerStatusStrip.LoadingStatus,
            ShellTabStatusPanel.ResolveDisplayText(
                AuthShellGate.MessengerTabIndex,
                messengerBottomStatus: MessengerStatusStrip.LoadingStatus,
                cloudStatusText: "Syncing…",
                cloudShowNetworkBanner: false,
                cloudShowStatusBanner: true));
    }

    [Fact]
    public void ResolveDisplayText_QuickStore_NetworkBeatsStatus_UnlessForceAlreadyOwns()
    {
        Assert.Equal(
            ShellTabStatusPanel.NetworkStatusText,
            ShellTabStatusPanel.ResolveDisplayText(
                AuthShellGate.QuickStoreTabIndex,
                messengerBottomStatus: MessengerStatusStrip.LoadingStatus,
                cloudStatusText: "Syncing…",
                cloudShowNetworkBanner: true,
                cloudShowStatusBanner: false));

        // Force: VM getters already make ShowNetworkBanner=false while ShowStatusBanner=true.
        Assert.Equal(
            "Force download…",
            ShellTabStatusPanel.ResolveDisplayText(
                AuthShellGate.QuickStoreTabIndex,
                messengerBottomStatus: null,
                cloudStatusText: "Force download…",
                cloudShowNetworkBanner: CloudViewModel.ComputeShowNetworkBanner(true, "Force download…"),
                cloudShowStatusBanner: CloudViewModel.ComputeShowStatusBanner("Force download…", true)));

        Assert.Null(ShellTabStatusPanel.ResolveDisplayText(
            AuthShellGate.QuickStoreTabIndex,
            messengerBottomStatus: MessengerStatusStrip.LoadingStatus,
            cloudStatusText: "Ready",
            cloudShowNetworkBanner: false,
            cloudShowStatusBanner: CloudViewModel.ComputeShowStatusBanner("Ready", false)));
    }

    [Fact]
    public void MainWindow_ShellBottomTabs_HostsStatusSlot_TabsAlwaysPresent()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "MainWindow.xaml");
        var text = File.ReadAllText(path);

        Assert.Contains("STP1", text, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Shell bottom tabs\"", text, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ShellTabStatusSlot\"", text, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ShellTabStatusText\"", text, StringComparison.Ordinal);
        // STR1: TabPanel + status share one bottom row (columns), not stacked Grid.Rows.
        Assert.Contains("TabPanel Grid.Column=\"0\" IsItemsHost=\"True\"", text, StringComparison.Ordinal);

        var tabsIdx = text.IndexOf("Shell bottom tabs", StringComparison.Ordinal);
        Assert.True(tabsIdx > 0);
        var bottomSlice = text[tabsIdx..];
        Assert.Contains("ShellTabStatusSlot", bottomSlice, StringComparison.Ordinal);
        Assert.Contains("TabPanel", bottomSlice, StringComparison.Ordinal);
        // Status slot may Collapsed — TabPanel keeps MinHeight so tabs stay painted.
        Assert.Contains("TabPanel Grid.Column=\"0\" IsItemsHost=\"True\"", bottomSlice, StringComparison.Ordinal);
        Assert.Contains("MinHeight=\"40\"", bottomSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void MessengerView_NoLocalStatusStrips_Stp1MovedToShell()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("x:Name=\"ChatStatusStrip\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Name=\"ContactsStatusStrip\"", text, StringComparison.Ordinal);
        Assert.Contains("STP1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_NoLocalStatusStrip_Stp1MovedToShell()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("x:Name=\"CloudStatusStrip\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("BrowseRowStatus", text, StringComparison.Ordinal);
        Assert.Contains("STP1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindow_WiresShellTabStatusRefresh()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "MainWindow.xaml.cs");
        var text = File.ReadAllText(path);
        Assert.Contains("RefreshShellTabStatus", text, StringComparison.Ordinal);
        Assert.Contains("ShellTabStatusPanel.ResolveDisplayText", text, StringComparison.Ordinal);
        Assert.Contains("WireShellTabStatusSlot", text, StringComparison.Ordinal);
    }
}

using System.IO;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Cloud status chrome helpers: CSB3 hide quiet Ready + STP1 shell tabs-panel placement.
/// Force still beats network banner.
/// </summary>
[Trait("Category", "Offline")]
public class CloudStatusBannerLayoutTests
{
    [Theory]
    [InlineData("Ready")]
    [InlineData("ready")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void ShowStatusBanner_HiddenOnQuietReady(string? status)
    {
        Assert.True(CloudViewModel.IsQuietReadyStatus(status));
        Assert.False(CloudViewModel.ComputeShowStatusBanner(status, networkBannerFlag: false));
        Assert.False(CloudViewModel.ComputeShowStatusBanner(status, networkBannerFlag: true));
    }

    [Theory]
    [InlineData("Loading...")]
    [InlineData("Loading…")]
    [InlineData("Syncing…")]
    [InlineData("Uploading…")]
    [InlineData("Cancelling…")]
    [InlineData("Deleting…")]
    [InlineData("Soft Ready")]
    [InlineData("Error: boom")]
    public void ShowStatusBanner_VisibleForBusyHonest_WhenNetworkOff(string status)
    {
        Assert.False(CloudViewModel.IsQuietReadyStatus(status));
        Assert.True(CloudViewModel.ComputeShowStatusBanner(status, networkBannerFlag: false));
    }

    [Fact]
    public void ShowStatusBanner_ReadyBusyReadyCycle_CollapsesOnReady()
    {
        Assert.False(CloudViewModel.ComputeShowStatusBanner("Ready", false));
        Assert.True(CloudViewModel.ComputeShowStatusBanner("Loading...", false));
        Assert.True(CloudViewModel.ComputeShowStatusBanner("Syncing…", false));
        Assert.True(CloudViewModel.ComputeShowStatusBanner("Uploading…", false));
        Assert.False(CloudViewModel.ComputeShowStatusBanner("Ready", false));
    }

    [Theory]
    [InlineData("Loading...")]
    [InlineData("Syncing…")]
    [InlineData("Soft Ready")]
    public void ShowStatusBanner_YieldsToNetworkBanner_WhenNotForce(string status)
    {
        Assert.False(CloudViewModel.ComputeShowStatusBanner(status, networkBannerFlag: true));
        Assert.True(CloudViewModel.ComputeShowNetworkBanner(true, status));
    }

    [Theory]
    [InlineData("Waiting for sync lock…")]
    [InlineData("Force download…")]
    [InlineData("Force upload…")]
    [InlineData("Timed out waiting for sync lock.")]
    public void ShowStatusBanner_ForceProgressBeatsNetworkBanner(string status)
    {
        Assert.True(CloudViewModel.ComputeShowStatusBanner(status, networkBannerFlag: true));
        Assert.False(CloudViewModel.ComputeShowNetworkBanner(true, status));
    }

    [Fact]
    public void CloudView_NoLocalStatusStrip_Stp1ShellOwnsSlot()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        var text = File.ReadAllText(path);

        // STP1: CloudStatusStrip removed from CloudView — status paints in MainWindow ShellTabStatusSlot.
        Assert.DoesNotContain("x:Name=\"CloudStatusStrip\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("BrowseRowStatus", text, StringComparison.Ordinal);
        Assert.Contains("STP1", text, StringComparison.Ordinal);

        var mainWindow = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "MainWindow.xaml");
        var shell = File.ReadAllText(mainWindow);
        Assert.Contains("x:Name=\"ShellTabStatusSlot\"", shell, StringComparison.Ordinal);
        Assert.Contains("Shell bottom tabs", shell, StringComparison.Ordinal);
    }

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
}

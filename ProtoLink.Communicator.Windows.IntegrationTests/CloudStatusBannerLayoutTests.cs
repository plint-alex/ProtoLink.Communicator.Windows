using System.IO;
using System.Text.RegularExpressions;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Cloud list-pane status chrome: reserved Ready/idle height (no listing jump) + CSB1 bottom-dock
/// (Messenger ContactsStatusStrip pattern). Force still beats network banner.
/// </summary>
[Trait("Category", "Offline")]
public class CloudStatusBannerLayoutTests
{
    [Theory]
    [InlineData("Ready")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Loading...")]
    [InlineData("Loading…")]
    [InlineData("Syncing…")]
    [InlineData("Uploading…")]
    [InlineData("Soft Ready")]
    [InlineData(null)]
    public void ShowStatusBanner_StaysVisibleAcrossIdleBusy_WhenNetworkOff(string? status)
    {
        Assert.True(CloudViewModel.ComputeShowStatusBanner(status, networkBannerFlag: false));
    }

    [Fact]
    public void ShowStatusBanner_NoFlipOnReadyLoadingReadyCycle()
    {
        Assert.True(CloudViewModel.ComputeShowStatusBanner("Ready", false));
        Assert.True(CloudViewModel.ComputeShowStatusBanner("Loading...", false));
        Assert.True(CloudViewModel.ComputeShowStatusBanner("Syncing…", false));
        Assert.True(CloudViewModel.ComputeShowStatusBanner("Uploading…", false));
        Assert.True(CloudViewModel.ComputeShowStatusBanner("Soft Ready", false));
        Assert.True(CloudViewModel.ComputeShowStatusBanner("Ready", false));
    }

    [Theory]
    [InlineData("Ready")]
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
    public void CloudView_StatusStrip_DocksAtListPaneBottom()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        var text = File.ReadAllText(path);

        // CSB1: CloudStatusStrip is Grid.Row=2 after listing (Grid.Row=1); not mid-stack under breadcrumb.
        Assert.Contains("x:Name=\"CloudStatusStrip\" Grid.Row=\"2\"", text, StringComparison.Ordinal);
        Assert.Contains("MinHeight=\"28\"", text, StringComparison.Ordinal);

        var listPane = Regex.Match(
            text,
            @"Grid x:Name=""ListPane""[\s\S]*?x:Name=""CloudStatusStrip"" Grid\.Row=""2""",
            RegexOptions.Singleline);
        Assert.True(listPane.Success, "CloudStatusStrip must live inside ListPane");

        var crumbIdx = text.IndexOf("AutomationProperties.Name=\"Cloud path strip\"", StringComparison.Ordinal);
        var listingMarker = text.IndexOf("<!-- Listing + column headers (Grid.Row=1)", StringComparison.Ordinal);
        var stripIdx = text.IndexOf("x:Name=\"CloudStatusStrip\"", StringComparison.Ordinal);
        Assert.True(crumbIdx >= 0 && listingMarker >= 0 && stripIdx >= 0);
        Assert.True(crumbIdx < listingMarker && listingMarker < stripIdx,
            "CSB1: breadcrumb → listing → bottom status strip order");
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

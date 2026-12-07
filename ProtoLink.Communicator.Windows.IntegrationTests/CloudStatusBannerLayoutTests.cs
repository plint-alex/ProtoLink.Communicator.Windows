using System.IO;
using System.Text.RegularExpressions;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Cloud MainColumn status chrome: reserved Ready/idle height (no listing jump) + CSB2 full-width
/// bottom dock under list + Entity/info. Force still beats network banner.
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
    public void CloudView_StatusStrip_DocksFullWidthUnderMainColumn()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        var text = File.ReadAllText(path);

        // CSB2: CloudStatusStrip is MainPanesGrid Row=3 spanning list + Entity/info — not ListPane-only.
        Assert.Contains(
            "x:Name=\"CloudStatusStrip\" Grid.Row=\"3\" Grid.Column=\"0\" Grid.ColumnSpan=\"3\"",
            text,
            StringComparison.Ordinal);
        Assert.Contains("x:Name=\"BrowseRowStatus\" Height=\"Auto\"", text, StringComparison.Ordinal);
        Assert.Contains("MinHeight=\"28\"", text, StringComparison.Ordinal);

        var mainPanes = Regex.Match(
            text,
            @"Grid x:Name=""MainPanesGrid""[\s\S]*?x:Name=""CloudStatusStrip"" Grid\.Row=""3"" Grid\.Column=""0"" Grid\.ColumnSpan=""3""",
            RegexOptions.Singleline);
        Assert.True(mainPanes.Success, "CloudStatusStrip must live inside MainPanesGrid");

        var listPaneRegion = Regex.Match(
            text,
            @"Grid x:Name=""ListPane""[\s\S]*?</Grid>\s*<GridSplitter x:Name=""EntityPaneSplitter""",
            RegexOptions.Singleline);
        Assert.True(listPaneRegion.Success, "ListPane region before EntityPaneSplitter missing");
        Assert.DoesNotContain("CloudStatusStrip", listPaneRegion.Value, StringComparison.Ordinal);

        var entityIdx = text.IndexOf("x:Name=\"EntityPane\"", StringComparison.Ordinal);
        var stripIdx = text.IndexOf("x:Name=\"CloudStatusStrip\"", StringComparison.Ordinal);
        Assert.True(entityIdx >= 0 && stripIdx >= 0);
        Assert.True(entityIdx < stripIdx,
            "CSB2: Entity/info pane precedes full-width bottom status strip in XAML");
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

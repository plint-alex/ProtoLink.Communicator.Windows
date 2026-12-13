using System.IO;
using System.Text.RegularExpressions;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Cloud MainColumn status chrome: CSB3 hide quiet Ready + CSB2 full-width bottom dock under
/// list + Entity/info. Force still beats network banner.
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
    public void CloudView_StatusStrip_DocksFullWidthUnderMainColumn_NoIdleMinHeight()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        var text = File.ReadAllText(path);

        // CSB2: CloudStatusStrip is MainPanesGrid BrowseRowStatus (Row=4 with QS1 Notes row) spanning list + Entity/info.
        Assert.Contains(
            "x:Name=\"CloudStatusStrip\" Grid.Row=\"4\" Grid.Column=\"0\" Grid.ColumnSpan=\"3\"",
            text,
            StringComparison.Ordinal);
        Assert.Contains("x:Name=\"BrowseRowStatus\" Height=\"Auto\"", text, StringComparison.Ordinal);

        // CSB3: outer strip must not reserve MinHeight when both banners collapsed.
        var stripOpen = text.IndexOf("x:Name=\"CloudStatusStrip\"", StringComparison.Ordinal);
        Assert.True(stripOpen >= 0);
        var stripHeaderEnd = text.IndexOf('>', stripOpen);
        var stripHeader = text.Substring(stripOpen, stripHeaderEnd - stripOpen);
        Assert.DoesNotContain("MinHeight", stripHeader, StringComparison.Ordinal);

        var mainPanes = Regex.Match(
            text,
            @"Grid x:Name=""MainPanesGrid""[\s\S]*?x:Name=""CloudStatusStrip"" Grid\.Row=""4"" Grid\.Column=""0"" Grid\.ColumnSpan=""3""",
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

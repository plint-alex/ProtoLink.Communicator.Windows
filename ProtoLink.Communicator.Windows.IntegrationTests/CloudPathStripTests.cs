using System.Text.RegularExpressions;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// CNT1 ΓÇö Cloud list pane has top path strip (Up + clickable crumbs); Back Γëá Up on E9h.
/// </summary>
[Trait("Category", "Offline")]
public class CloudPathStripTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var view = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
            if (File.Exists(view))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Communicator.Windows repo root from " + AppContext.BaseDirectory);
    }

    private static string ReadUnder(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    [Fact]
    public void CloudView_ListPane_Has_PathStrip_Up_And_Breadcrumb_Wiring()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.Contains("AutomationProperties.Name=\"Cloud path strip\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Up\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Cloud breadcrumb trail\"", xaml, StringComparison.Ordinal);
        Assert.Contains("NavigateParentCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("NavigateToBreadcrumbCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding BreadcrumbPath}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("CommandParameter=\"{Binding Index}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Cloud breadcrumb {0}", xaml, StringComparison.Ordinal);

        // Path strip lives in list pane header (Grid.Row="0" before status banners), not Info-only.
        var listPane = Regex.Match(
            xaml,
            @"x:Name=""ListPane"".*?<!-- Offline / status banners",
            RegexOptions.Singleline);
        Assert.True(listPane.Success, "ListPane header region missing");
        Assert.Contains("Cloud path strip", listPane.Value, StringComparison.Ordinal);
        Assert.Contains("NavigateParentCommand", listPane.Value, StringComparison.Ordinal);
        Assert.Contains("BreadcrumbPath", listPane.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_PathStrip_Keeps_E9h_Back_Distinct_From_Up()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.Contains("AutomationProperties.Name=\"Back\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ShowCompactListBack", xaml, StringComparison.Ordinal);
        Assert.Contains("BackCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("CanNavigateParent", xaml, StringComparison.Ordinal);
        // Back and Up are separate buttons/commands in the same strip.
        Assert.Contains("Command=\"{Binding BackCommand}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding NavigateParentCommand}\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_PathStrip_DoesNot_Reintroduce_Cif1_Or_Carg1_HeaderChrome()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.DoesNotContain("AutomationProperties.Name=\"Search in this folder\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Refresh Cloud listing\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"Refresh\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ListSearchBox", xaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(false, 1, false)]
    [InlineData(false, 2, true)]
    [InlineData(true, 0, false)]
    [InlineData(true, 1, true)]
    [InlineData(true, 2, true)]
    public void CanNavigateParent_Matches_Cnt1_Up_Policy(bool isFile, int crumbCount, bool expected)
    {
        Assert.Equal(expected, CloudFolderNavigation.CanNavigateParent(isFile, crumbCount));
    }
}

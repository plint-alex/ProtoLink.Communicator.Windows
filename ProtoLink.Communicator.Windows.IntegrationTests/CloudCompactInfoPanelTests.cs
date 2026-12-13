using System.Text.RegularExpressions;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// CIP2 — Cloud Entity/info pane is facts-only (no nav/actions). Locations on list chrome; actions on list/tree menus.
/// </summary>
[Trait("Category", "Offline")]
public class CloudCompactInfoPanelTests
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

    private static string EntityPaneXaml(string xaml)
    {
        var match = Regex.Match(
            xaml,
            @"x:Name=""EntityPane""(?<body>.*?)</Grid>\s*<!-- CSB2:",
            RegexOptions.Singleline);
        Assert.True(match.Success, "EntityPane block missing");
        return match.Groups["body"].Value;
    }

    [Fact]
    public void CloudView_FolderPane_HasNo_InfoHeading_Or_ActionChrome()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.DoesNotContain("Text=\"Info\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Share from Info\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Map from Info\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("OnMapCurrentFolderClick", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SyncCurrentMappingCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ForceUploadCurrentMappingCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ForceDownloadCurrentMappingCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("UnmapCurrentFolderCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("ShowShare=\"False\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ShowCopyLink=\"False\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Entity id\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Synced mapping path\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Shared folder browse-only hint", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_EntityPane_IsFactsOnly_NoNav_NoActions()
    {
        var entity = EntityPaneXaml(ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml"));
        Assert.Contains("ShowBack=\"False\"", entity, StringComparison.Ordinal);
        Assert.Contains("ShowMoreMenu=\"False\"", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("NavigateParentCommand=", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("BackCommand=", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenExternallyCommand", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("DownloadCurrentCommand", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"Open\"", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"Download\"", entity, StringComparison.Ordinal);
        Assert.Contains("ShowPreviewImage", entity, StringComparison.Ordinal);
        Assert.Contains("ShowPreviewText", entity, StringComparison.Ordinal);
        Assert.Contains("ShowPreviewPdf", entity, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_ListChrome_Hosts_Locations_And_TreeHasContextMenu()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.Contains("AutomationProperties.Name=\"Cloud list chrome\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Cloud Locations\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"OnLocationsMenuClick\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ContextMenuOpening=\"OnFolderTreeContextMenuOpening\"", xaml, StringComparison.Ordinal);
        Assert.Contains("PreviewMouseRightButtonDown=\"OnFolderTreePreviewRightDown\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Cloud path strip\"", xaml, StringComparison.Ordinal);

        var cs = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml.cs");
        Assert.Contains("OnLocationsMenuClick", cs, StringComparison.Ordinal);
        Assert.Contains("CloudLocationsSharedWithMe", cs, StringComparison.Ordinal);
        Assert.Contains("CloudLocationsSharedByMe", cs, StringComparison.Ordinal);
        Assert.Contains("CloudLocationsRecent", cs, StringComparison.Ordinal);
        Assert.Contains("OnFolderTreeContextMenuOpening", cs, StringComparison.Ordinal);
        Assert.Contains("CreateItemContextMenu", cs, StringComparison.Ordinal);
        Assert.DoesNotContain("RebuildEntityMoreMenu", cs, StringComparison.Ordinal);

        var rebuild = Regex.Match(
            cs,
            @"private void OnLocationsMenuClick\(object sender, RoutedEventArgs e\)\s*\{(?<body>.*?)\n    \}",
            RegexOptions.Singleline);
        Assert.True(rebuild.Success, "OnLocationsMenuClick missing");
        var body = rebuild.Groups["body"].Value;
        Assert.DoesNotContain("Header = \"Share…\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Header = \"Delete\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Header = \"Sync\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("DownloadCurrentCommand", body, StringComparison.Ordinal);
        Assert.Contains("CloudLocationsSharedWithMe", body, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_ListChrome_Keeps_E9h_Back_Without_Path_Up_Qsb1()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        var chrome = Regex.Match(
            xaml,
            @"AutomationProperties\.Name=""Cloud list chrome"">(.*?)</Border>\s*<!-- Listing",
            RegexOptions.Singleline);
        Assert.True(chrome.Success, "Cloud list chrome missing");
        var body = chrome.Groups[1].Value;
        Assert.DoesNotContain("NavigateParentCommand", body, StringComparison.Ordinal);
        Assert.Contains("ShowCompactListBack", body, StringComparison.Ordinal);
        Assert.Contains("Cloud Locations", body, StringComparison.Ordinal);
    }

    /// <summary>CIP3 — Entity/info HeaderSubtitle omits parent lineage; share captions remain.</summary>
    [Fact]
    public void CloudViewModel_HeaderSubtitle_Omits_Parent_Lineage_Keeps_ShareCaptions()
    {
        var vm = ReadUnder("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.cs");
        var prop = Regex.Match(
            vm,
            @"public string HeaderSubtitle\s*\{(?<body>.*?)\n    \}",
            RegexOptions.Singleline);
        Assert.True(prop.Success, "HeaderSubtitle property missing");
        var body = prop.Groups["body"].Value;
        Assert.Contains("_shareRootCaptions.TryGetValue", body, StringComparison.Ordinal);
        Assert.DoesNotContain("BreadcrumbPath[^2]", body, StringComparison.Ordinal);
        Assert.DoesNotContain("… › ", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"… › \"", body, StringComparison.Ordinal);
        Assert.Contains("return string.Empty", body, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_EntityHeader_Still_Binds_HeaderSubtitle_FactsOnly()
    {
        var entity = EntityPaneXaml(ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml"));
        Assert.Contains("Subtitle=\"{Binding HeaderSubtitle}\"", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("NavigateParentCommand=", entity, StringComparison.Ordinal);
    }
}

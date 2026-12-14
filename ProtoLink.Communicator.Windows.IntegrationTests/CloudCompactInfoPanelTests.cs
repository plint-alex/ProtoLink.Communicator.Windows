using System.Text.RegularExpressions;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// CIP2 / CFC1 / QSC1 — Cloud Entity/info pane is facts-only (no nav/actions / no header title line).
/// Locations chrome deleted; list chrome keeps E9h Back + optional folder title (never product word Cloud).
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
            @"x:Name=""EntityPane""(?<body>.*?)</Grid>\s*<!-- STP1",
            RegexOptions.Singleline);
        Assert.True(match.Success, "EntityPane block missing");
        return match.Groups["body"].Value;
    }

    [Fact]
    public void CloudView_FolderPane_HasNo_InfoHeading_Or_ActionChrome()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        // QDN1: lasting CIP2 facts left EntityPane; menu "Info" lives in code-behind, not XAML Text="Info".
        Assert.DoesNotContain("AutomationProperties.Name=\"Share from Info\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Map from Info\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("OnMapCurrentFolderClick", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SyncCurrentMappingCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ForceUploadCurrentMappingCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ForceDownloadCurrentMappingCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("UnmapCurrentFolderCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("controls:EntityHeader", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Entity id\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Synced mapping path\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Shared folder browse-only hint", xaml, StringComparison.Ordinal);
        Assert.Contains("CloudItemInfoDialog", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_EntityPane_IsPreviewOnly_NoNav_NoActions_NoHeaderTitleLine_Cfc1_Qdn1()
    {
        var entity = EntityPaneXaml(ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml"));
        Assert.DoesNotContain("controls:EntityHeader", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("Title=\"{Binding HeaderTitle}\"", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("NavigateParentCommand=", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("BackCommand=", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenExternallyCommand", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("DownloadCurrentCommand", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"Open\"", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"Download\"", entity, StringComparison.Ordinal);
        Assert.Contains("ShowPreviewImage", entity, StringComparison.Ordinal);
        Assert.Contains("ShowPreviewText", entity, StringComparison.Ordinal);
        Assert.Contains("ShowPreviewPdf", entity, StringComparison.Ordinal);
        // QDN1: folder CIP2 facts moved to Info popup — EntityPane is preview-only.
        Assert.DoesNotContain("AutomationProperties.Name=\"Entity subtitle\"", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Entity id\"", entity, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_ListChrome_HasNo_Locations_Cfc1_Qsc1()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.Contains("AutomationProperties.Name=\"Cloud list chrome\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Cloud Locations\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Click=\"OnLocationsMenuClick\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("LocationsMenuButton", xaml, StringComparison.Ordinal);
        Assert.Contains("ContextMenuOpening=\"OnFolderTreeContextMenuOpening\"", xaml, StringComparison.Ordinal);
        Assert.Contains("PreviewMouseRightButtonDown=\"OnFolderTreePreviewRightDown\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Cloud path strip\"", xaml, StringComparison.Ordinal);

        var cs = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml.cs");
        Assert.DoesNotContain("OnLocationsMenuClick", cs, StringComparison.Ordinal);
        Assert.DoesNotContain("CloudLocationsSharedWithMe", cs, StringComparison.Ordinal);
        Assert.DoesNotContain("CloudLocationsSharedByMe", cs, StringComparison.Ordinal);
        Assert.DoesNotContain("CloudLocationsRecent", cs, StringComparison.Ordinal);
        Assert.Contains("OnFolderTreeContextMenuOpening", cs, StringComparison.Ordinal);
        Assert.Contains("CreateItemContextMenu", cs, StringComparison.Ordinal);
        Assert.Contains("Header = \"Rename\"", cs, StringComparison.Ordinal);
        Assert.Contains("CanRenameItem", cs, StringComparison.Ordinal);
        Assert.DoesNotContain("RebuildEntityMoreMenu", cs, StringComparison.Ordinal);

        var leave = ReadUnder("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.Leave.cs");
        Assert.DoesNotContain("OpenSharedWithMeCommand", leave, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenSharedByMeCommand", leave, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenRecentCommand", leave, StringComparison.Ordinal);
        Assert.Contains("NavigateToSharedWithMeListingAsync", leave, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_ListChrome_NoBack_Without_Path_Up_Or_Locations_Qsb1_Cfc1_Qbp1()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        var chrome = Regex.Match(
            xaml,
            @"AutomationProperties\.Name=""Cloud list chrome""(?<block>.*?)</Border>\s*<!-- Listing",
            RegexOptions.Singleline);
        Assert.True(chrome.Success, "Cloud list chrome missing");
        var body = chrome.Groups["block"].Value;
        Assert.DoesNotContain("NavigateParentCommand", body, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowCompactListBack", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Cloud Locations", body, StringComparison.Ordinal);
        Assert.Contains("ShowListChrome", body, StringComparison.Ordinal);
        Assert.Contains("QBP1", xaml, StringComparison.Ordinal);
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
    public void CloudViewModel_HeaderTitle_NeverFallsBackToCloudHub_Qsc1()
    {
        var vm = ReadUnder("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.cs");
        var prop = Regex.Match(
            vm,
            @"public string HeaderTitle =>(?<body>.*?);",
            RegexOptions.Singleline);
        Assert.True(prop.Success, "HeaderTitle property missing");
        var body = prop.Groups["body"].Value;
        Assert.Contains("string.Empty", body, StringComparison.Ordinal);
        Assert.DoesNotContain("CloudHub", body, StringComparison.Ordinal);
        Assert.Contains("ForEntityHeaderTitle", body, StringComparison.Ordinal);
    }

    [Fact]
    public void EntityHeader_Removed_Everywhere_Ntc1()
    {
        // CFC1 dropped Cloud EntityHeader; NTC1 drops Notes usage and deletes the control.
        var controls = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Controls");
        Assert.False(File.Exists(Path.Combine(controls, "EntityHeader.xaml")));
        var notes = ReadUnder("ProtoLink.Communicator.Windows", "Views", "NotesView.xaml");
        Assert.DoesNotContain("controls:EntityHeader", notes, StringComparison.Ordinal);
        var cloud = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.DoesNotContain("controls:EntityHeader", cloud, StringComparison.Ordinal);
    }
}

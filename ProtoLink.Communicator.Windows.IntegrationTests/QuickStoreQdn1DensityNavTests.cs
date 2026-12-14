using System.Text.RegularExpressions;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>QDN1 — hide Back residual when tree painted; tree flush; Info popup; no lasting Entity facts.</summary>
[Trait("Category", "Offline")]
public class QuickStoreQdn1DensityNavTests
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

    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, true)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, true, false)]
    public void ShouldStackBrowsePanes_RequiresEntityPreview_Qdn1(
        bool compact,
        bool showTree,
        bool showEntityPreview,
        bool expected)
    {
        Assert.Equal(
            expected,
            CloudExplorerColumnLayout.ShouldStackBrowsePanes(compact, showTree, showEntityPreview));
    }

    [Fact]
    public void CloudItemInfoFacts_Rows_AreFactsOnly_NoActionLabels()
    {
        var rows = CloudItemInfoFacts.Rows(new CloudItemInfoFacts.Snapshot(
            Title: "Docs",
            PresenceLabel: "Mapped",
            SyncLabel: "Synced",
            IdText: "11111111-1111-1111-1111-111111111111",
            ChildCountText: "3 items",
            SizeText: "12 KB",
            MappingPath: @"D:\maps\Docs",
            ShareHint: "Browse only"));
        Assert.Equal(7, rows.Count);
        Assert.Equal("Presence", rows[0].Label);
        Assert.Contains(rows, r => r.Label == "Sync" && r.Value == "Synced");
        Assert.Contains(rows, r => r.Label == "Id");
        Assert.Contains(rows, r => r.Label == "Synced mapping");
        // FPI2: Id is secondary after Presence / Contents / Size / mapping.
        var presenceIdx = -1;
        var idIdx = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Label == "Presence") presenceIdx = i;
            if (rows[i].Label == "Id") idIdx = i;
        }
        Assert.True(idIdx > presenceIdx);
        Assert.DoesNotContain(rows, r => r.Label is "Open" or "Download" or "Share" or "Map" or "Cancel" or "Retry");
    }

    [Fact]
    public void CloudItemInfoFacts_LocalPresence_NotIdOnly_Fpi2()
    {
        var rows = CloudItemInfoFacts.Rows(new CloudItemInfoFacts.Snapshot(
            Title: "Notes",
            PresenceLabel: "Local",
            SyncLabel: null,
            IdText: "51510100-0000-0000-0000-000000000001",
            ChildCountText: null,
            SizeText: null,
            MappingPath: null,
            ShareHint: null));
        Assert.Contains(rows, r => r.Label == "Presence" && r.Value == "Local");
        Assert.Contains(rows, r => r.Label == "Id");
        Assert.Equal("Presence", rows[0].Label);
    }

    [Fact]
    public void CloudView_TreeFlushTop_And_NoLastingFolderFactsPane_Qdn1()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.Contains("VerticalAlignment=\"Top\"", xaml, StringComparison.Ordinal);
        Assert.Contains("QDN1", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Entity id\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Synced mapping path\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Entity subtitle\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Shared folder browse-only hint", xaml, StringComparison.Ordinal);
        Assert.Contains("ShowPreviewImage", xaml, StringComparison.Ordinal);
        Assert.Contains("CloudItemInfoDialog", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_InfoMenu_WiresPopup_Qdn1()
    {
        var cs = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml.cs");
        Assert.Contains("Header = \"Info\"", cs, StringComparison.Ordinal);
        Assert.Contains("ShowItemInfo", cs, StringComparison.Ordinal);
        Assert.Contains("CloudItemInfoDialog.Show", cs, StringComparison.Ordinal);
        Assert.Contains("BuildInfoSnapshot", cs, StringComparison.Ordinal);
        Assert.Contains("ApplyContentsFillWithTree", cs, StringComparison.Ordinal);

        var vm = ReadUnder("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.cs");
        Assert.Contains("BuildInfoSnapshot", vm, StringComparison.Ordinal);
        Assert.Contains("IsFileOpen", Regex.Match(
            vm,
            @"public bool ShowEntityPane =>(?<body>.*?);",
            RegexOptions.Singleline).Groups["body"].Value, StringComparison.Ordinal);

        Assert.True(File.Exists(Path.Combine(
            RepoRoot(), "ProtoLink.Communicator.Windows", "Dialogs", "CloudItemInfoDialog.xaml")));
    }
}

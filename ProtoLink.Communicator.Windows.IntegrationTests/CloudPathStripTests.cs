using System.Text.RegularExpressions;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// QSB1 — Quick store list chrome has no CNT1 path-strip crumbs/Up; tree-only path nav.
/// Keeps CBR1/CIT1 helper coverage for residual title omit.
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
    public void CloudView_ListPane_Has_No_PathStrip_Crumbs_Or_Up_Qsb1()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.DoesNotContain("AutomationProperties.Name=\"Cloud path strip\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Cloud breadcrumb trail\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("PathStripBreadcrumbPath", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Cloud breadcrumb {0}", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Up\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("NavigateParentCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("NavigateToBreadcrumbCommand", xaml, StringComparison.Ordinal);

        Assert.Contains("AutomationProperties.Name=\"Cloud list chrome\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Cloud Locations\"", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Cloud current folder title\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ShowListChrome", xaml, StringComparison.Ordinal);
        // QBP1: ← lives in shell TabToolbar, not list chrome.
        Assert.DoesNotContain("ShowCompactListBack", xaml, StringComparison.Ordinal);
        Assert.Contains("QBP1", xaml, StringComparison.Ordinal);

        var listPane = Regex.Match(
            xaml,
            @"x:Name=""ListPane""[\s\S]*?</Grid>\s*<GridSplitter x:Name=""EntityPaneSplitter""",
            RegexOptions.Singleline);
        Assert.True(listPane.Success, "ListPane region missing");
        Assert.Contains("Cloud list chrome", listPane.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("Cloud Locations", listPane.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("Cloud path strip", listPane.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("NavigateParentCommand", listPane.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("CloudStatusStrip", listPane.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_ListChrome_NoBack_Qbp1_ShellOwnsSlot()
    {
        var xaml = ReadUnder("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        var chrome = Regex.Match(
            xaml,
            @"AutomationProperties\.Name=""Cloud list chrome""(?<block>.*?)</Border>\s*<!-- Listing",
            RegexOptions.Singleline);
        Assert.True(chrome.Success, "Cloud list chrome missing");
        var body = chrome.Groups["block"].Value;
        Assert.DoesNotContain("ShowCompactListBack", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Command=\"{Binding BackCommand}\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"←\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Cloud Locations", body, StringComparison.Ordinal);
        Assert.DoesNotContain("NavigateParentCommand", body, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.Name=\"Up\"", body, StringComparison.Ordinal);
        Assert.Contains("ShowListChrome", body, StringComparison.Ordinal);
        Assert.Contains("QBP1", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudView_ListChrome_DoesNot_Reintroduce_Cif1_Or_Carg1_HeaderChrome()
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
    public void CanNavigateParent_Helper_Still_Matches_Policy(bool isFile, int crumbCount, bool expected)
    {
        Assert.Equal(expected, CloudFolderNavigation.CanNavigateParent(isFile, crumbCount));
    }

    [Fact]
    public void ForPathStrip_AtMyCloudRoot_OmitsHead_EmptyStrip()
    {
        var myCloud = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var trail = new[]
        {
            new Models.CloudBreadcrumbEntry { Index = 0, Id = myCloud, Name = "My Cloud" }
        };

        var strip = CloudFolderNavigation.ForPathStrip(trail, myCloud);

        Assert.Empty(strip);
    }

    [Fact]
    public void ForPathStrip_NestedUnderMyCloud_OmitsHead_KeepsAbsoluteIndex()
    {
        var myCloud = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var docs = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var nested = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var trail = new[]
        {
            new Models.CloudBreadcrumbEntry { Index = 0, Id = myCloud, Name = "Моё облако" },
            new Models.CloudBreadcrumbEntry { Index = 1, Id = docs, Name = "Docs" },
            new Models.CloudBreadcrumbEntry { Index = 2, Id = nested, Name = "Nested" }
        };

        var strip = CloudFolderNavigation.ForPathStrip(trail, myCloud);

        Assert.Equal(2, strip.Count);
        Assert.Equal(docs, strip[0].Id);
        Assert.Equal(1, strip[0].Index);
        Assert.True(strip[0].IsLeading);
        Assert.Equal(nested, strip[1].Id);
        Assert.Equal(2, strip[1].Index);
        Assert.False(strip[1].IsLeading);
        Assert.DoesNotContain(strip, c => c.Name is "My Cloud" or "Моё облако");
    }

    [Fact]
    public void ForPathStrip_SharedWithMe_KeepsVirtualHead()
    {
        var swm = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var share = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var myCloud = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var trail = new[]
        {
            new Models.CloudBreadcrumbEntry { Index = 0, Id = swm, Name = "Shared with me" },
            new Models.CloudBreadcrumbEntry { Index = 1, Id = share, Name = "Team folder" }
        };

        var strip = CloudFolderNavigation.ForPathStrip(trail, myCloud);

        Assert.Equal(2, strip.Count);
        Assert.Equal(swm, strip[0].Id);
        Assert.Equal("Shared with me", strip[0].Name);
        Assert.True(strip[0].IsLeading);
    }

    [Fact]
    public void ForPathStrip_UnresolvedRootId_OmitsByCanonicalLabel()
    {
        var unknown = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
        var child = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
        var trail = new[]
        {
            new Models.CloudBreadcrumbEntry { Index = 0, Id = unknown, Name = "My Cloud" },
            new Models.CloudBreadcrumbEntry { Index = 1, Id = child, Name = "Photos" }
        };

        var strip = CloudFolderNavigation.ForPathStrip(trail, Guid.Empty);

        Assert.Single(strip);
        Assert.Equal(child, strip[0].Id);
        Assert.Equal(1, strip[0].Index);
        Assert.True(strip[0].IsLeading);
    }

    [Fact]
    public void ForEntityHeaderTitle_AtMyCloudRoot_OmitsCanonicalLabel()
    {
        var myCloud = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

        Assert.Equal(
            string.Empty,
            CloudFolderNavigation.ForEntityHeaderTitle(myCloud, "My Cloud", myCloud));
        Assert.Equal(
            string.Empty,
            CloudFolderNavigation.ForEntityHeaderTitle(myCloud, "Моё облако", myCloud));
    }

    [Fact]
    public void ForEntityHeaderTitle_NestedFolder_KeepsName()
    {
        var myCloud = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var nested = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

        Assert.Equal(
            "Docs",
            CloudFolderNavigation.ForEntityHeaderTitle(nested, "Docs", myCloud));
    }

    [Theory]
    [InlineData("11111111-1111-1111-1111-111111111111", "Shared with me")]
    [InlineData("22222222-2222-2222-2222-222222222222", "Shared by me")]
    [InlineData("33333333-3333-3333-3333-333333333333", "Recent")]
    public void ForEntityHeaderTitle_VirtualRoots_KeepOwnTitles(string idText, string name)
    {
        var myCloud = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var id = Guid.Parse(idText);

        Assert.Equal(
            name,
            CloudFolderNavigation.ForEntityHeaderTitle(id, name, myCloud));
    }

    [Fact]
    public void ForEntityHeaderTitle_UnresolvedRootId_OmitsByCanonicalLabel()
    {
        var unknown = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

        Assert.Equal(
            string.Empty,
            CloudFolderNavigation.ForEntityHeaderTitle(unknown, "My Cloud", Guid.Empty));
        Assert.Equal(
            "Photos",
            CloudFolderNavigation.ForEntityHeaderTitle(unknown, "Photos", Guid.Empty));
    }

    [Fact]
    public void ForPathStrip_RejectsSyntheticFolderLabels_Csf1()
    {
        var myCloud = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var docs = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var nested = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var synthetic = $"folder-{nested:N}";
        var trail = new List<Models.CloudBreadcrumbEntry>
        {
            new Models.CloudBreadcrumbEntry { Index = 0, Id = myCloud, Name = "My Cloud" },
            new Models.CloudBreadcrumbEntry { Index = 1, Id = docs, Name = "Docs" },
            new Models.CloudBreadcrumbEntry { Index = 2, Id = nested, Name = synthetic }
        };

        var strip = CloudFolderNavigation.ForPathStrip(trail, myCloud);

        Assert.Equal(2, strip.Count);
        Assert.Equal("Docs", strip[0].Name);
        Assert.Equal(CloudInteractiveListing.UnresolvedFolderUiPlaceholder(nested), strip[1].Name);
        Assert.DoesNotContain(strip, b => b.Name.StartsWith("folder-", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ForEntityHeaderTitle_RejectsSyntheticFolderLabel_Csf1()
    {
        var myCloud = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var nested = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var synthetic = $"folder-{nested:N}";

        var title = CloudFolderNavigation.ForEntityHeaderTitle(nested, synthetic, myCloud);
        Assert.Equal(CloudInteractiveListing.UnresolvedFolderUiPlaceholder(nested), title);
        Assert.DoesNotContain("folder-", title, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CloudViewModel_HeaderTitle_Uses_Cit1_ForEntityHeaderTitle()
    {
        var vm = ReadUnder("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.cs");
        Assert.Contains("ForEntityHeaderTitle", vm, StringComparison.Ordinal);
        Assert.Contains("_myCloudRootId", vm, StringComparison.Ordinal);
        Assert.Contains("CIT1", vm, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudViewModel_HeaderTitle_Omits_CloudHub_Fallback_Qsc1()
    {
        var vm = ReadUnder("ProtoLink.Communicator.Windows", "ViewModels", "CloudViewModel.cs");
        var prop = Regex.Match(
            vm,
            @"public string HeaderTitle =>(?<body>.*?);",
            RegexOptions.Singleline);
        Assert.True(prop.Success, "HeaderTitle property missing");
        Assert.Contains("string.Empty", prop.Groups["body"].Value, StringComparison.Ordinal);
        Assert.DoesNotContain("CloudHub", prop.Groups["body"].Value, StringComparison.Ordinal);
    }
}

using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// MCP1 — Messenger Choose-from-Cloud must not expose in-folder search; list binds unfiltered Items.
/// </summary>
[Trait("Category", "Offline")]
public class MessengerCloudPickerMcp1NoInFolderSearchTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var view = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Views", "CloudPickerWindow.xaml");
            if (File.Exists(view))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Communicator.Windows repo root from " + AppContext.BaseDirectory);
    }

    private static string PickerXaml() =>
        File.ReadAllText(Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "CloudPickerWindow.xaml"));

    private static string PickerViewModel() =>
        File.ReadAllText(Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "ViewModels", "CloudPickerViewModel.cs"));

    [Fact]
    public void CloudPickerWindow_HasNo_FilterTextBox_Or_SearchInFolder()
    {
        var xaml = PickerXaml();
        Assert.DoesNotContain("FilterText", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Search in folder", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("<TextBox", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudPickerWindow_ListBinds_Items()
    {
        var xaml = PickerXaml();
        Assert.Contains("ItemsSource=\"{Binding Items}\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void CloudPickerViewModel_HasNo_FilterPlumbing()
    {
        var cs = PickerViewModel();
        Assert.DoesNotContain("FilterText", cs, StringComparison.Ordinal);
        Assert.DoesNotContain("_filterText", cs, StringComparison.Ordinal);
        Assert.DoesNotContain("ApplyFilter", cs, StringComparison.Ordinal);
        Assert.DoesNotContain("_allItems", cs, StringComparison.Ordinal);
    }

    /// <summary>
    /// Empty Cloud-root list class: bare PickCanonical crowns earliest Drive; picker must use richness + LastOpen.
    /// </summary>
    [Fact]
    public void CloudPickerViewModel_ResolveCloudRoot_UsesRichnessAndLastOpen()
    {
        var cs = PickerViewModel();
        Assert.Contains("PickCanonicalPreferringRichness", cs, StringComparison.Ordinal);
        Assert.Contains("ResolvePreferredCloudRootId", cs, StringComparison.Ordinal);
        Assert.Contains("FolderChildCount", cs, StringComparison.Ordinal);
        Assert.Contains("_lastOpenCloudEntityId", cs, StringComparison.Ordinal);
        // Do not resolve with bare PickCanonical alone (earliest empty Drive).
        Assert.DoesNotContain(
            "CloudRootSelection.PickCanonical(byId",
            cs,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "CloudRootSelection.PickCanonical(roots",
            cs,
            StringComparison.Ordinal);
    }
}

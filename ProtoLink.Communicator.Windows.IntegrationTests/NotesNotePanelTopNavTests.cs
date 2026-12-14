using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using ProtoLink.Communicator.Windows.Views;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>NTC1 + NBP1 — Notes note-panel: no EntityHeader; no lasting note-panel ← (shell XOR hosts Back).</summary>
[Trait("Category", "Offline")]
public class NotesNotePanelTopNavTests
{
    [Fact]
    public void NotesView_Xaml_HasNoEntityHeader_NoNotePanelBackChrome()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "NotesView.xaml"));
        Assert.DoesNotContain("controls:EntityHeader", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("NotesEntityHeader", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("CopyLinkCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("NavigateParentCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowCompactNoteBack", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Notes compact back chrome", xaml, StringComparison.Ordinal);
        Assert.Contains("NBP1", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void EntityHeader_Control_Removed_Ntc1()
    {
        var controls = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Controls");
        Assert.False(File.Exists(Path.Combine(controls, "EntityHeader.xaml")));
        Assert.False(File.Exists(Path.Combine(controls, "EntityHeader.xaml.cs")));
        Assert.False(File.Exists(Path.Combine(
            RepoRoot(), "ProtoLink.Communicator.Windows", "Navigation", "NotesNotePanelTopNav.cs")));
    }

    [Fact]
    public void WideLayout_ShowBackFalse_WithoutHistory()
    {
        var vm = new NotesViewModel(new MemorySettingsService(new AppSettings()));
        vm.IsCompactLayout = false;

        Assert.False(vm.ShowBack);
    }

    [Fact]
    public void NarrowEditorOpen_BackCommand_ReturnsToTree_WithoutNotePanelChrome()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProtoLinkNotesNBP1_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var note = Path.Combine(root, "NoteA");
            Directory.CreateDirectory(note);
            File.WriteAllText(Path.Combine(note, "index.html"), "<html><body>A</body></html>");

            var vm = new NotesViewModel(new MemorySettingsService(new AppSettings { NotesRootPath = root }));
            vm.IsCompactLayout = true;
            vm.ShowEditorInCompact = true;
            vm.RecordOpenedPage(null, note, pushHistory: false, resolveRemote: false);

            Assert.True(vm.ShowBack);

            var returned = false;
            vm.ReturnToListRequested += () => returned = true;
            vm.BackCommand.Execute(null);

            Assert.True(returned);
            Assert.False(vm.ShowEditorInCompact);
            Assert.False(vm.ShowBack);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* NFR-TEST-1 */ }
        }
    }

    [Theory]
    [InlineData(false, CloudExplorerColumnLayout.CompactPanel.Contents, true, true, false)]
    [InlineData(true, CloudExplorerColumnLayout.CompactPanel.Tree, true, true, false)]
    [InlineData(true, CloudExplorerColumnLayout.CompactPanel.Contents, true, true, true)]
    public void Nbp1_OpenNote_ShellBack_MatchesFolderXor(
        bool compact,
        CloudExplorerColumnLayout.CompactPanel panel,
        bool showFolderTree,
        bool canGoBack,
        bool expected)
    {
        Assert.Equal(
            expected,
            QuickStoreShellBackChrome.ShouldShowShellBackForOpenNote(compact, panel, showFolderTree, canGoBack));
        Assert.Equal(
            expected,
            QuickStoreShellBackChrome.ShouldShowShellBack(compact, panel, showFolderTree, canGoBack));
        Assert.Equal(
            expected,
            CloudExplorerColumnLayout.ShouldShowShellBack(compact, panel, showFolderTree, canGoBack));
        Assert.Equal(
            CloudExplorerColumnLayout.MayPaintBackChrome(compact, panel, showFolderTree),
            !CloudExplorerColumnLayout.ShouldShowTreePanel(compact, panel, showFolderTree));
    }

    [Fact]
    public void CompactBreakpoint_Still700()
    {
        Assert.Equal(700, NotesView.CompactBreakpoint);
        Assert.Equal(NotesView.CompactBreakpoint, QuickStoreShellBackChrome.CompactBreakpoint);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows.sln"))
                || File.Exists(Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "ProtoLink.Communicator.Windows.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repo root not found from " + AppContext.BaseDirectory);
    }

    private sealed class MemorySettingsService : ISettingsService
    {
        private AppSettings _settings;

        public MemorySettingsService(AppSettings settings) => _settings = Clone(settings);

        public AppSettings LoadSettings() => Clone(_settings);

        public void SaveSettings(AppSettings settings) => _settings = Clone(settings);

        private static AppSettings Clone(AppSettings s) => new()
        {
            Theme = s.Theme,
            ApiBaseAddress = s.ApiBaseAddress,
            PublicSiteBaseUrl = s.PublicSiteBaseUrl,
            UiLanguage = s.UiLanguage,
            NotesRootPath = s.NotesRootPath,
            NotesRootPaths = s.NotesRootPaths?.ToList() ?? new List<string>(),
            LastSelectedNotesRootPath = s.LastSelectedNotesRootPath,
            LastOpenNotesPagePath = s.LastOpenNotesPagePath,
            LastOpenCloudEntityId = s.LastOpenCloudEntityId,
        };
    }
}

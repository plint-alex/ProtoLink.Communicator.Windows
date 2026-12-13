using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.ViewModels;
using ProtoLink.Communicator.Windows.Views;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>NTC1 — Notes note-panel: no EntityHeader; compact ← only in narrow (offline).</summary>
[Trait("Category", "Offline")]
public class NotesNotePanelTopNavTests
{
    [Fact]
    public void NotesView_Xaml_HasNoEntityHeader_HasCompactBack()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "NotesView.xaml"));
        Assert.DoesNotContain("controls:EntityHeader", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("NotesEntityHeader", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("CopyLinkCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("NavigateParentCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("ShowCompactNoteBack", xaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.Name=\"Back\"", xaml, StringComparison.Ordinal);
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
    public void WideLayout_ShowCompactNoteBackFalse()
    {
        var vm = new NotesViewModel(new MemorySettingsService(new AppSettings()));
        vm.IsCompactLayout = false;

        Assert.False(vm.ShowCompactNoteBack);
        Assert.False(vm.ShowBack);
    }

    [Fact]
    public void NarrowEditorOpen_ShowCompactNoteBack_BackReturnsToTree()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProtoLinkNotesNTC1_" + Guid.NewGuid().ToString("N"));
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

            Assert.True(vm.ShowCompactNoteBack);
            Assert.True(vm.ShowBack);

            var returned = false;
            vm.ReturnToListRequested += () => returned = true;
            vm.BackCommand.Execute(null);

            Assert.True(returned);
            Assert.False(vm.ShowEditorInCompact);
            Assert.False(vm.ShowCompactNoteBack);
            Assert.False(vm.ShowBack);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* NFR-TEST-1 */ }
        }
    }

    [Fact]
    public void CompactBreakpoint_Still700()
    {
        Assert.Equal(700, NotesView.CompactBreakpoint);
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

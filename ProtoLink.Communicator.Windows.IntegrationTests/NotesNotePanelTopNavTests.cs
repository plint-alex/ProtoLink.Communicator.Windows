using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>NNT1 — Notes note-panel top nav: wide hide / narrow show (offline).</summary>
[Trait("Category", "Offline")]
public class NotesNotePanelTopNavTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ShouldShow_WideHide_NarrowShow(bool isCompactLayout, bool expected)
    {
        Assert.Equal(expected, NotesNotePanelTopNav.ShouldShow(isCompactLayout));
    }

    [Fact]
    public void WideLayout_ShowNotePanelTopNavFalse()
    {
        var vm = new NotesViewModel(new MemorySettingsService(new AppSettings()));
        vm.IsCompactLayout = false;

        Assert.False(NotesNotePanelTopNav.ShouldShow(vm.IsCompactLayout));
        Assert.False(vm.ShowNotePanelTopNav);
    }

    [Fact]
    public void NarrowLayout_ShowNotePanelTopNavTrue_ShowBackStillWorks()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProtoLinkNotesNNT1_" + Guid.NewGuid().ToString("N"));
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

            Assert.True(vm.ShowNotePanelTopNav);
            Assert.True(vm.ShowBack);

            var returned = false;
            vm.ReturnToListRequested += () => returned = true;
            vm.BackCommand.Execute(null);

            Assert.True(returned);
            Assert.False(vm.ShowEditorInCompact);
            Assert.True(vm.ShowNotePanelTopNav);
            Assert.False(vm.ShowBack);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* NFR-TEST-1 */ }
        }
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

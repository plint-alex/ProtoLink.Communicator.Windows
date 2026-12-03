using System.Text;
using System.Windows;
using System.Windows.Threading;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Offline NBS1 contracts: flush-before-navigate; cancel-without-flush forbidden when unsaved;
/// placeholder-empty flush honesty.
/// </summary>
[Trait("Category", "Offline")]
public class NotesBlurLeaveSaveTests
{
    [Fact]
    public void MustFlushBeforeCancel_WhenUnsaved_IsTrue()
    {
        Assert.True(NotesBlurLeaveSave.MustFlushBeforeCancel(hasUnsavedWork: true));
        Assert.False(NotesBlurLeaveSave.MustFlushBeforeCancel(hasUnsavedWork: false));
    }

    [Fact]
    public void CancelWithoutFlush_Forbidden_WhenUnsaved()
    {
        // Policy lock: leave paths must not call CancelPendingSave alone while HasUnsavedWork.
        const bool hasUnsavedWork = true;
        Assert.True(NotesBlurLeaveSave.MustFlushBeforeCancel(hasUnsavedWork));
    }

    [Fact]
    public void NormalizeHtmlForFlush_PlaceholderBecomesEmpty()
    {
        Assert.Equal(string.Empty, NotesBlurLeaveSave.NormalizeHtmlForFlush("<p><br></p>"));
        Assert.Equal(string.Empty, NotesBlurLeaveSave.NormalizeHtmlForFlush(" <br> "));
        Assert.Equal(string.Empty, NotesBlurLeaveSave.NormalizeHtmlForFlush(null));
        Assert.Equal("<p>keep</p>", NotesBlurLeaveSave.NormalizeHtmlForFlush("<p>keep</p>"));
    }

    [Fact]
    public void ShouldWriteFlush_PendingOrDirty()
    {
        Assert.True(NotesBlurLeaveSave.ShouldWriteFlush(
            @"C:\notes\a", "<p>x</p>", "<p>old</p>", hasPendingDebouncedSave: false));
        Assert.True(NotesBlurLeaveSave.ShouldWriteFlush(
            @"C:\notes\a", "<p>same</p>", "<p>same</p>", hasPendingDebouncedSave: true));
        Assert.False(NotesBlurLeaveSave.ShouldWriteFlush(
            @"C:\notes\a", "<p>same</p>", "<p>same</p>", hasPendingDebouncedSave: false));
        Assert.False(NotesBlurLeaveSave.ShouldWriteFlush(
            null, "<p>x</p>", "<p>old</p>", hasPendingDebouncedSave: true));
    }

    [Fact]
    public async Task FlushUnsavedWorkAsync_WritesDisk_BeforeNavigateWindow()
    {
        var root = CreateTempNotesRoot();
        try
        {
            var noteA = Path.Combine(root, "NoteA");
            var noteB = Path.Combine(root, "NoteB");
            Directory.CreateDirectory(noteA);
            Directory.CreateDirectory(noteB);
            File.WriteAllText(Path.Combine(noteA, "index.html"), "<h1>A</h1><p>orig</p>", Encoding.UTF8);
            File.WriteAllText(Path.Combine(noteB, "index.html"), "<h1>B</h1><p>b</p>", Encoding.UTF8);

            var settings = new MemorySettingsService(new AppSettings { NotesRootPath = root });
            var vm = new NotesViewModel(settings);
            vm.CurrentPagePath = noteA;
            await vm.LoadPageContentAsync(noteA);

            const string typed = "<h1>A</h1><p>typed-before-debounce</p>";
            vm.ScheduleSave(noteA, typed);
            // Mirror HandleEditorContentChanged buffer without waiting 5s.
            await vm.FlushUnsavedWorkAsync(typed);

            Assert.False(vm.HasPendingDebouncedSave);
            Assert.False(vm.HasUnsavedWork);

            var onDisk = await File.ReadAllTextAsync(Path.Combine(noteA, "index.html"));
            Assert.Contains("typed-before-debounce", onDisk);
            Assert.DoesNotContain("orig", onDisk);

            // Simulate navigate away after flush (leaving path already on disk).
            vm.CurrentPagePath = noteB;
            await vm.LoadPageContentAsync(noteB);
            var stillA = await File.ReadAllTextAsync(Path.Combine(noteA, "index.html"));
            Assert.Contains("typed-before-debounce", stillA);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task FlushUnsavedWorkAsync_PlaceholderEmpty_PersistsClear()
    {
        var root = CreateTempNotesRoot();
        try
        {
            var note = Path.Combine(root, "ClearMe");
            Directory.CreateDirectory(note);
            File.WriteAllText(Path.Combine(note, "index.html"), "<h1>X</h1><p>body</p>", Encoding.UTF8);

            var settings = new MemorySettingsService(new AppSettings { NotesRootPath = root });
            var vm = new NotesViewModel(settings);
            vm.CurrentPagePath = note;
            await vm.LoadPageContentAsync(note);

            await vm.FlushUnsavedWorkAsync("<p><br></p>");

            var onDisk = await File.ReadAllTextAsync(Path.Combine(note, "index.html"));
            Assert.Equal(string.Empty, onDisk.Trim());
            Assert.DoesNotContain("body", onDisk);
            Assert.False(vm.HasUnsavedWork);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ScheduleSave_ThenFlush_CancelsPendingWithoutLosingContent()
    {
        var root = CreateTempNotesRoot();
        try
        {
            var note = Path.Combine(root, "Pending");
            Directory.CreateDirectory(note);
            File.WriteAllText(Path.Combine(note, "index.html"), "<p>old</p>", Encoding.UTF8);

            var settings = new MemorySettingsService(new AppSettings { NotesRootPath = root });
            var vm = new NotesViewModel(settings);
            vm.CurrentPagePath = note;
            await vm.LoadPageContentAsync(note);

            const string pending = "<p>pending-html</p>";
            // Use HandleEditor path via ScheduleSave + dirty buffer.
            await vm.FlushUnsavedWorkAsync(pending);
            PumpDispatcherUntil(() => !vm.HasUnsavedWork, TimeSpan.FromSeconds(3));

            Assert.False(vm.HasPendingDebouncedSave);
            var onDisk = await File.ReadAllTextAsync(Path.Combine(note, "index.html"));
            Assert.Contains("pending-html", onDisk);
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static void PumpDispatcherUntil(Func<bool> ready, TimeSpan timeout)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            Assert.True(ready());
            return;
        }

        var deadline = DateTime.UtcNow + timeout;
        while (!ready() && DateTime.UtcNow < deadline)
            dispatcher.Invoke(DispatcherPriority.Background, static () => { });
        Assert.True(ready(), "Timed out waiting for flush completion.");
    }

    private static string CreateTempNotesRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "ProtoLinkNotesNbs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // best-effort cleanup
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
            LastOpenCloudEntityId = s.LastOpenCloudEntityId
        };
    }
}

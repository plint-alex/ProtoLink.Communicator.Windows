using System.IO;
using ProtoLink.Communicator.Windows.Navigation;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class QuickStoreNotesPaneVisibilityTests
{
    [Fact]
    public void Decide_NullOrMissing_HidesNotes()
    {
        Assert.Equal(QuickStoreNotesPaneMode.HideNotes, QuickStoreNotesPaneVisibility.Decide(null));
        Assert.Equal(QuickStoreNotesPaneMode.HideNotes, QuickStoreNotesPaneVisibility.Decide(@"Z:\no-such-qs1-folder"));
        Assert.False(QuickStoreNotesPaneVisibility.ShowNotesPane(QuickStoreNotesPaneMode.HideNotes));
        Assert.True(QuickStoreNotesPaneVisibility.ShowFolderList(QuickStoreNotesPaneMode.HideNotes));
    }

    [Fact]
    public void Decide_IndexOnly_NotesOnly()
    {
        var dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "index.html"), "<p>hi</p>");
            var mode = QuickStoreNotesPaneVisibility.Decide(dir);
            Assert.Equal(QuickStoreNotesPaneMode.NotesOnly, mode);
            Assert.True(QuickStoreNotesPaneVisibility.ShowNotesPane(mode));
            Assert.False(QuickStoreNotesPaneVisibility.ShowFolderList(mode));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void Decide_IndexPlusSiblingFile_Both()
    {
        var dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "index.html"), "<p>hi</p>");
            File.WriteAllText(Path.Combine(dir, "readme.txt"), "x");
            var mode = QuickStoreNotesPaneVisibility.Decide(dir);
            Assert.Equal(QuickStoreNotesPaneMode.Both, mode);
            Assert.True(QuickStoreNotesPaneVisibility.ShowNotesPane(mode));
            Assert.True(QuickStoreNotesPaneVisibility.ShowFolderList(mode));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void Decide_IndexPlusNotePageSubfolder_StillNotesOnly()
    {
        var dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "index.htm"), "<p>root</p>");
            var child = Path.Combine(dir, "ChildNote");
            Directory.CreateDirectory(child);
            File.WriteAllText(Path.Combine(child, "index.html"), "<p>child</p>");
            var mode = QuickStoreNotesPaneVisibility.Decide(dir);
            Assert.Equal(QuickStoreNotesPaneMode.NotesOnly, mode);
            Assert.False(QuickStoreNotesPaneVisibility.ShowFolderList(mode));
            Assert.False(QuickStoreNotesPaneVisibility.ExpandFolderContentsBrowseRow(mode));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void Decide_IndexPlusTwoNotePageSubfolders_StillNotesOnly()
    {
        var dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "index.html"), "<p>root</p>");
            foreach (var name in new[] { "Alpha", "Beta" })
            {
                var child = Path.Combine(dir, name);
                Directory.CreateDirectory(child);
                File.WriteAllText(Path.Combine(child, "index.html"), $"<p>{name}</p>");
            }

            var mode = QuickStoreNotesPaneVisibility.Decide(dir);
            Assert.Equal(QuickStoreNotesPaneMode.NotesOnly, mode);
            Assert.False(QuickStoreNotesPaneVisibility.ExpandFolderContentsBrowseRow(mode));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void ExpandFolderContentsBrowseRow_OnlyCollapsed_ForNotesOnly()
    {
        Assert.True(QuickStoreNotesPaneVisibility.ExpandFolderContentsBrowseRow(QuickStoreNotesPaneMode.HideNotes));
        Assert.False(QuickStoreNotesPaneVisibility.ExpandFolderContentsBrowseRow(QuickStoreNotesPaneMode.NotesOnly));
        Assert.True(QuickStoreNotesPaneVisibility.ExpandFolderContentsBrowseRow(QuickStoreNotesPaneMode.Both));
    }

    [Fact]
    public void Decide_IndexPlusPlainSubfolder_Both()
    {
        var dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "index.html"), "<p>root</p>");
            Directory.CreateDirectory(Path.Combine(dir, "assets"));
            Assert.Equal(QuickStoreNotesPaneMode.Both, QuickStoreNotesPaneVisibility.Decide(dir));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "qs1-notes-pane-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // best-effort temp cleanup
        }
    }
}

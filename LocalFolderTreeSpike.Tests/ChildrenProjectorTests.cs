using System.IO;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class ChildrenProjectorTests
{
    [Fact]
    public void ProjectDirectChildren_returns_files_and_folders_with_display_columns()
    {
        var stamp = DateTimeOffset.Parse("2026-12-17T08:00:00Z");
        var parent = Path.Combine(Path.GetTempPath(), "lss1-proj-" + Guid.NewGuid().ToString("N"));
        var folderChild = Path.Combine(parent, "sub");
        var fileChild = Path.Combine(parent, "note.txt");

        var doc = new LocalSpikeStateDocument
        {
            RootPaths = { parent },
            Items =
            {
                [parent] = new LocalItemRecord
                {
                    FullPath = parent,
                    Name = "parent",
                    IsDirectory = true,
                    StateUpdatedAt = stamp
                },
                [folderChild] = new LocalItemRecord
                {
                    FullPath = folderChild,
                    Name = "sub",
                    IsDirectory = true,
                    StateUpdatedAt = stamp
                },
                [fileChild] = new LocalItemRecord
                {
                    FullPath = fileChild,
                    Name = "note.txt",
                    IsDirectory = false,
                    SizeBytes = 12,
                    ContentHash = "deadbeef",
                    StateUpdatedAt = stamp
                },
                [Path.Combine(folderChild, "nested.txt")] = new LocalItemRecord
                {
                    FullPath = Path.Combine(folderChild, "nested.txt"),
                    Name = "nested.txt",
                    IsDirectory = false,
                    SizeBytes = 1,
                    ContentHash = "aa",
                    StateUpdatedAt = stamp
                }
            }
        };

        var rows = ChildrenProjector.ProjectDirectChildren(doc, parent);

        Assert.Equal(2, rows.Count);
        Assert.Equal("sub", rows[0].Name);
        Assert.Equal("—", rows[0].SizeDisplay);
        Assert.Equal("—", rows[0].HashDisplay);
        Assert.Equal(stamp, rows[0].StateUpdatedAt);
        Assert.Equal("Incomplete", rows[0].StatusDisplay);
        Assert.Equal("—", rows[0].BytePlanDisplay);

        Assert.Equal("note.txt", rows[1].Name);
        Assert.Equal("12", rows[1].SizeDisplay);
        Assert.Equal("deadbeef", rows[1].HashDisplay);
        Assert.Equal(stamp, rows[1].StateUpdatedAt);
        Assert.Equal("Incomplete", rows[1].StatusDisplay);
    }
}

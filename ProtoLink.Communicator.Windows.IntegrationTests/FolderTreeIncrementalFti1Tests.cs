using System.Collections.ObjectModel;
using ProtoLink.Communicator.Windows.Navigation;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class FolderTreeIncrementalFti1Tests
{
    private sealed class Row
    {
        public Row(Guid id, string name) { Id = id; Name = name; }
        public Guid Id { get; }
        public string Name { get; set; }
    }

    /// <summary>AT-FTI1-2: unchanged ids keep the same row instance.</summary>
    [Fact]
    public void ReconcileById_Fti1_UnchangedIdsKeepInstanceIdentity()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var painted = new ObservableCollection<Row>
        {
            new(a, "A"),
            new(b, "B"),
            new(c, "C")
        };
        var keptA = painted[0];
        var keptB = painted[1];
        var keptC = painted[2];

        FolderTreeRowPatch.ReconcileById(
            painted,
            new[] { a, b, c },
            r => r.Id,
            id => new Row(id, "new"));

        Assert.Equal(3, painted.Count);
        Assert.Same(keptA, painted[0]);
        Assert.Same(keptB, painted[1]);
        Assert.Same(keptC, painted[2]);
    }

    /// <summary>AT-FTI1-2: paint only inserts / removes changed children.</summary>
    [Fact]
    public void ReconcileById_Fti1_InsertsAndRemovesOnlyChangedChildren()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var x = Guid.NewGuid();
        var painted = new ObservableCollection<Row>
        {
            new(a, "A"),
            new(b, "B"),
            new(c, "C")
        };
        var keptA = painted[0];
        var keptC = painted[2];

        FolderTreeRowPatch.ReconcileById(
            painted,
            new[] { a, x, c },
            r => r.Id,
            id => new Row(id, "X"));

        Assert.Equal(3, painted.Count);
        Assert.Same(keptA, painted[0]);
        Assert.Equal(x, painted[1].Id);
        Assert.Same(keptC, painted[2]);
        Assert.DoesNotContain(painted, r => r.Id == b);
    }

    /// <summary>AT-FTI1-2 / AT-FTI1-3: reorder keeps instances; selected id stays.</summary>
    [Fact]
    public void ReconcileById_Fti1_MoveKeepsSelectedInstance()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var painted = new ObservableCollection<Row>
        {
            new(a, "A"),
            new(b, "B"),
            new(c, "C")
        };
        var selected = painted[1];

        FolderTreeRowPatch.ReconcileById(
            painted,
            new[] { c, a, b },
            r => r.Id,
            id => new Row(id, "new"));

        Assert.Equal(new[] { c, a, b }, painted.Select(r => r.Id));
        Assert.Same(selected, painted[2]);
        Assert.Equal(b, painted[2].Id);
    }

    /// <summary>AT-FTI1-2: Sync/status paint must not Clear the visible collection.</summary>
    [Fact]
    public void ReconcileById_Fti1_DoesNotClearPaintedRows()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var painted = new NoClearCollection<Row> { new(a, "A"), new(b, "B") };

        FolderTreeRowPatch.ReconcileById(
            painted,
            new[] { a, b },
            r => r.Id,
            id => new Row(id, "new"));

        Assert.Equal(2, painted.Count);
        Assert.Equal(a, painted[0].Id);
    }

    /// <summary>AT-FTI1-2: mutating chrome on a kept row is a change of that child.</summary>
    [Fact]
    public void ReconcileById_Fti1_KeptRowCanMutateName()
    {
        var a = Guid.NewGuid();
        var painted = new ObservableCollection<Row> { new(a, "Old") };
        var kept = painted[0];

        FolderTreeRowPatch.ReconcileById(
            painted,
            new[] { a },
            r => r.Id,
            id => new Row(id, "New"));
        painted[0].Name = "New";

        Assert.Same(kept, painted[0]);
        Assert.Equal("New", painted[0].Name);
    }

    /// <summary>AT-FTI1-1 / AT-FTI1-2: RebuildFolderTreeRowsCore must not Clear then re-add every visible row.</summary>
    [Fact]
    public void RebuildFolderTreeRowsCore_Fti1_PatchesWithoutWholeTreeClear()
    {
        var src = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.FolderTree.cs");
        var core = ExtractMethod(src, "RebuildFolderTreeRowsCore");
        Assert.Contains("FolderTreeRowPatch.ReconcileById", core, StringComparison.Ordinal);
        Assert.DoesNotContain("FolderTreeRows.Clear()", core, StringComparison.Ordinal);
        Assert.Contains("FolderTreeRows[i]", core, StringComparison.Ordinal);
    }

    /// <summary>AT-FTI1-3: after a Sync paint, ListBox SelectedItem is restored to the kept row.</summary>
    [Fact]
    public void CloudView_Fti1_RestoresFolderTreeSelectedItemAfterPaint()
    {
        var src = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "Views",
            "CloudView.xaml.cs");
        Assert.Contains("RestoreFolderTreeListBoxSelection", src, StringComparison.Ordinal);
        Assert.Contains("FolderTreeRows.CollectionChanged", src, StringComparison.Ordinal);
        var opening = ExtractMethod(src, "OnFolderTreeContextMenuOpening");
        Assert.Contains("FolderTreeListBox.SelectedItem", opening, StringComparison.Ordinal);
    }

    /// <summary>AT-FTI1-2: FTV1 empty-retain while busy stays; ClearFolderTree on unmap stays allowed.</summary>
    [Fact]
    public void FolderTree_Fti1_Ftv1RetainAndClearOnUnmapStay()
    {
        var src = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.FolderTree.cs");
        Assert.Contains("ShouldRetainPaintedFolderTreeRows", src, StringComparison.Ordinal);
        var clear = ExtractMethod(src, "ClearFolderTree");
        Assert.Contains("FolderTreeRows.Clear()", clear, StringComparison.Ordinal);
        var notes = Guid.NewGuid();
        Assert.True(CloudFolderTree.ShouldRetainPaintedFolderTreeRows(
            new[] { notes },
            newVisibleCount: 0,
            refreshOrBusyInFlight: true));
    }

    private sealed class NoClearCollection<T> : ObservableCollection<T>
    {
        protected override void ClearItems() =>
            throw new InvalidOperationException("FTI1 whole-tree Clear");
    }

    private static string ExtractMethod(string src, string name)
    {
        var start = src.IndexOf("void " + name, StringComparison.Ordinal);
        if (start < 0)
            start = src.IndexOf(name + "(", StringComparison.Ordinal);
        Assert.True(start >= 0, "missing " + name);
        var brace = src.IndexOf('{', start);
        Assert.True(brace > start);
        var depth = 0;
        for (var i = brace; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}')
            {
                depth--;
                if (depth == 0)
                    return src.Substring(start, i - start + 1);
            }
        }

        throw new InvalidOperationException("unclosed " + name);
    }

    private static string ReadRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var probe = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
            if (File.Exists(probe))
                return File.ReadAllText(Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray()));
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate Communicator.Windows repo root from " + AppContext.BaseDirectory);
    }
}

using System.IO;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class TreeSelectionPreserveTests
{
    [Fact]
    public void RestoreSelection_after_rebuild_selects_same_path()
    {
        var rootPath = Normalize(@"D:\spike-root");
        var childPath = Normalize(Path.Combine(rootPath, "child"));
        var grandPath = Normalize(Path.Combine(childPath, "grand"));

        var before = BuildTree(rootPath, childPath, grandPath);
        before.Children[0].Children[0].IsSelected = true;

        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        TreeSelectionPreserve.EnsureAncestorsExpanded(expanded, grandPath, new[] { rootPath });
        Assert.Contains(rootPath, expanded);
        Assert.Contains(childPath, expanded);

        // Rebuild: new node instances (same shape as PaintRootsFromState after expand restore).
        var after = BuildTree(rootPath, childPath, grandPath);

        Assert.True(TreeSelectionPreserve.RestoreSelection(new[] { after }, grandPath));
        Assert.False(after.IsSelected);
        Assert.False(after.Children[0].IsSelected);
        Assert.True(after.Children[0].Children[0].IsSelected);
        Assert.Equal(grandPath, TreeSelectionPreserve.FindByPath(new[] { after }, grandPath)!.FullPath);
        Assert.NotSame(before.Children[0].Children[0], after.Children[0].Children[0]);
    }

    [Fact]
    public void EnsureAncestorsExpanded_adds_parents_of_selected_folder()
    {
        var rootPath = Normalize(@"D:\spike-root");
        var childPath = Normalize(Path.Combine(rootPath, "child"));
        var grandPath = Normalize(Path.Combine(childPath, "grand"));
        var expand = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        TreeSelectionPreserve.EnsureAncestorsExpanded(expand, grandPath, new[] { rootPath });

        Assert.Contains(rootPath, expand);
        Assert.Contains(childPath, expand);
        Assert.DoesNotContain(grandPath, expand);
    }

    [Fact]
    public void RestoreSelection_missing_path_clears_prior_flags()
    {
        var rootPath = Normalize(@"D:\spike-root");
        var childPath = Normalize(Path.Combine(rootPath, "child"));
        var tree = BuildTree(rootPath, childPath, Normalize(Path.Combine(childPath, "grand")));
        tree.IsSelected = true;

        Assert.False(TreeSelectionPreserve.RestoreSelection(new[] { tree }, Normalize(@"D:\missing")));
        Assert.False(tree.IsSelected);
    }

    private static FolderNode BuildTree(string rootPath, string childPath, string grandPath)
    {
        var root = new FolderNode(rootPath, "spike-root");
        var child = new FolderNode(childPath, "child");
        var grand = new FolderNode(grandPath, "grand");
        child.Children.Add(grand);
        root.Children.Add(child);
        return root;
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
}

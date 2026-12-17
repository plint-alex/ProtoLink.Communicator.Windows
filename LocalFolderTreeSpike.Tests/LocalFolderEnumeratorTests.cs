using System.IO;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class LocalFolderEnumeratorTests
{
    [Fact]
    public void ListSubfolderPaths_returns_direct_children_sorted()
    {
        var root = CreateTempTree();
        try
        {
            var children = LocalFolderEnumerator.ListSubfolderPaths(root);
            Assert.Equal(2, children.Count);
            Assert.Equal(Path.Combine(root, "alpha"), children[0], ignoreCase: true);
            Assert.Equal(Path.Combine(root, "beta"), children[1], ignoreCase: true);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FolderNode_expand_loads_real_subfolders()
    {
        var root = CreateTempTree();
        try
        {
            var node = new FolderNode(root, "root");
            node.PrepareAsRoot();
            Assert.True(node.Children.Count > 0);

            node.IsExpanded = true;

            Assert.Equal(2, node.Children.Count);
            Assert.Contains(node.Children, c => c.DisplayName.Equals("alpha", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(node.Children, c => c.DisplayName.Equals("beta", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ListSubfolderPaths_missing_folder_returns_empty()
    {
        var missing = Path.Combine(Path.GetTempPath(), "lta1-missing-" + Guid.NewGuid().ToString("N"));
        Assert.Empty(LocalFolderEnumerator.ListSubfolderPaths(missing));
    }

    private static string CreateTempTree()
    {
        var root = Path.Combine(Path.GetTempPath(), "lta1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "beta", "nested"));
        Directory.CreateDirectory(Path.Combine(root, "alpha"));
        File.WriteAllText(Path.Combine(root, "file.txt"), "not a folder");
        return root;
    }
}

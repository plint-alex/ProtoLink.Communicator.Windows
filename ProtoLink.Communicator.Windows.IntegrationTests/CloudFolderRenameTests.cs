using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>Offline QFR1 gates for Quick store folder Rename.</summary>
public class CloudFolderRenameTests
{
    [Fact]
    public void SanitizeFolderName_Trims_And_Replaces_Invalid()
    {
        Assert.Equal("My folder", CloudFolderRename.SanitizeFolderName("  My folder  "));
        Assert.Equal("a_b", CloudFolderRename.SanitizeFolderName("a:b"));
        Assert.Equal(string.Empty, CloudFolderRename.SanitizeFolderName("   "));
    }

    [Fact]
    public void CanRenameFolder_False_For_Virtual_Hub_CloudRoot_ReadOnly()
    {
        var id = Guid.NewGuid();
        var roots = new HashSet<Guid> { id };
        Assert.False(CloudFolderRename.CanRenameFolder(
            isFolder: true, isVirtualEntry: true, itemId: id, allowsWrite: true,
            myCloudRootId: Guid.Empty, knownCloudRootIds: roots));
        Assert.False(CloudFolderRename.CanRenameFolder(
            isFolder: true, isVirtualEntry: false, itemId: CloudVirtualNodes.SharedWithMeId,
            allowsWrite: true, myCloudRootId: Guid.Empty, knownCloudRootIds: new HashSet<Guid>()));
        Assert.False(CloudFolderRename.CanRenameFolder(
            isFolder: true, isVirtualEntry: false, itemId: QuickStoreLocalRoot.BrowseHubId,
            allowsWrite: true, myCloudRootId: Guid.Empty, knownCloudRootIds: new HashSet<Guid>()));
        Assert.False(CloudFolderRename.CanRenameFolder(
            isFolder: true, isVirtualEntry: false, itemId: id, allowsWrite: true,
            myCloudRootId: id, knownCloudRootIds: new HashSet<Guid>()));
        Assert.False(CloudFolderRename.CanRenameFolder(
            isFolder: true, isVirtualEntry: false, itemId: id, allowsWrite: true,
            myCloudRootId: Guid.Empty, knownCloudRootIds: roots));
        Assert.False(CloudFolderRename.CanRenameFolder(
            isFolder: true, isVirtualEntry: false, itemId: Guid.NewGuid(), allowsWrite: false,
            myCloudRootId: Guid.Empty, knownCloudRootIds: new HashSet<Guid>()));
        Assert.False(CloudFolderRename.CanRenameFolder(
            isFolder: false, isVirtualEntry: false, itemId: Guid.NewGuid(), allowsWrite: true,
            myCloudRootId: Guid.Empty, knownCloudRootIds: new HashSet<Guid>()));
    }

    [Fact]
    public void CanRenameFolder_True_For_Writable_Cloud_Folder()
    {
        var id = Guid.NewGuid();
        Assert.True(CloudFolderRename.CanRenameFolder(
            isFolder: true, isVirtualEntry: false, itemId: id, allowsWrite: true,
            myCloudRootId: Guid.NewGuid(), knownCloudRootIds: new HashSet<Guid>()));
    }

    [Fact]
    public void TrySiblingPath_Builds_Dest_And_Rejects_Same()
    {
        var dest = CloudFolderRename.TrySiblingPath(@"C:\Temp\OldName", "NewName");
        Assert.Equal(@"C:\Temp\NewName", dest);
        Assert.Null(CloudFolderRename.TrySiblingPath(@"C:\Temp\Same", "Same"));
        Assert.Null(CloudFolderRename.TrySiblingPath(null, "X"));
    }

    [Fact]
    public void ReplaceRootPath_Swaps_Matching_Entry()
    {
        var roots = new[] { @"C:\Notes\A", @"C:\Notes\B" };
        var next = CloudFolderRename.ReplaceRootPath(roots, @"C:\Notes\A\", @"C:\Notes\A2");
        Assert.Equal(2, next.Count);
        Assert.Contains(@"C:\Notes\A2", next);
        Assert.Contains(@"C:\Notes\B", next);
    }
}

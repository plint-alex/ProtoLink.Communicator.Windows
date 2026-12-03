using ProtoLink.Communicator.Windows.Navigation;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MapLocalFolderPersistTests
{
    [Fact]
    public void Wizard_IgnoresNavigationAncestorMapped_Persists()
    {
        var cloudFolder = Guid.Parse("edbcd1ad-ac92-48b1-bb66-631e6668a1a6");
        var mappedAncestor = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var mapped = new HashSet<Guid> { mappedAncestor };
        Assert.True(MapLocalFolderPersist.ShouldPersistMapping(
            @"D:\tmp\MyNotesFolder",
            directoryExists: true,
            cloudFolder,
            mapped,
            navigationBreadcrumbIds: new[] { mappedAncestor, cloudFolder },
            ignoreNavigationAncestorGuard: true));
    }

    [Fact]
    public void OpenFolderMap_BlocksWhenBreadcrumbUnderMappedAncestor()
    {
        var cloudFolder = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var mappedAncestor = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var mapped = new HashSet<Guid> { mappedAncestor };
        Assert.False(MapLocalFolderPersist.ShouldPersistMapping(
            @"D:\Cloud\child",
            directoryExists: true,
            cloudFolder,
            mapped,
            navigationBreadcrumbIds: new[] { mappedAncestor },
            ignoreNavigationAncestorGuard: false));
    }

    [Fact]
    public void ShouldPersist_FalseWhenLocalMissingOrAlreadyMapped()
    {
        var id = Guid.NewGuid();
        Assert.False(MapLocalFolderPersist.ShouldPersistMapping(
            @"D:\missing", directoryExists: false, id, new HashSet<Guid>(), null, true));
        Assert.False(MapLocalFolderPersist.ShouldPersistMapping(
            @"D:\tmp\MyNotesFolder", directoryExists: true, id, new HashSet<Guid> { id }, null, true));
        Assert.False(MapLocalFolderPersist.ShouldPersistMapping(
            "  ", directoryExists: true, id, new HashSet<Guid>(), null, true));
    }

    [Fact]
    public void EmptyCloud_NonEmptyLocal_TriggersUploadReconcile()
    {
        Assert.True(MapLocalFolderPersist.ShouldStartUploadReconcile(
            remoteChildCount: 0, localTopLevelEntryCount: 19));
        Assert.False(MapLocalFolderPersist.ShouldStartUploadReconcile(
            remoteChildCount: 0, localTopLevelEntryCount: 0));
        Assert.False(MapLocalFolderPersist.ShouldStartUploadReconcile(
            remoteChildCount: 3, localTopLevelEntryCount: 19));
    }
}

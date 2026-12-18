using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;
using Xunit;

// FolderLookMode lives in Services.Cloud.

namespace ProtoLink.Communicator.Windows.IntegrationTests;

public class CombinedFolderDedupeTests
{
    [Fact]
    public void CoalesceCombinedFolderKids_Ftd2_DropsMappedQsl1TwinWhenCloudPresent()
    {
        var mapped = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var qsl1 = QuickStoreLocalRoot.RootId(@"D:\Cloud\User_Test_1");
        var unmapped = QuickStoreLocalRoot.RootId(@"D:\Notes\MyNotesFolder");
        var kids = new[]
        {
            new CloudFolderTree.Node(mapped, "User_Test_1"),
            new CloudFolderTree.Node(qsl1, "User_Test_1"),
            new CloudFolderTree.Node(unmapped, "MyNotesFolder")
        };

        var coalesced = CombinedFolderDedupe.CoalesceCombinedFolderKids(
            kids,
            id => id == qsl1);

        Assert.Equal(2, coalesced.Count);
        Assert.Contains(coalesced, n => n.Id == mapped);
        Assert.Contains(coalesced, n => n.Id == unmapped);
        Assert.DoesNotContain(coalesced, n => n.Id == qsl1);
    }

    [Fact]
    public void CoalesceCombinedFolderKids_Ftd2_UnderMapLocalTwinSameLeaf_KeepsCloudGuid()
    {
        var cloud = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var provisional = CloudInteractiveListing.ProvisionalLocalId("User_Test_1/roles");
        var kids = new[]
        {
            new CloudFolderTree.Node(provisional, "roles"),
            new CloudFolderTree.Node(cloud, "roles"),
            new CloudFolderTree.Node(
                CloudInteractiveListing.ProvisionalLocalId("User_Test_1/local-only"),
                "local-only")
        };

        var coalesced = CombinedFolderDedupe.CoalesceCombinedFolderKids(kids);

        Assert.Equal(2, coalesced.Count);
        Assert.Contains(coalesced, n => n.Id == cloud && n.Name == "roles");
        Assert.DoesNotContain(coalesced, n => n.Id == provisional);
        Assert.Contains(coalesced, n => n.Name == "local-only");
    }

    [Fact]
    public void CoalesceCombinedFolderKids_Ftd2_KeepsTwoCloudSameNameSiblings()
    {
        var a = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeee1");
        var b = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeee2");
        var kids = new[]
        {
            new CloudFolderTree.Node(a, "dup"),
            new CloudFolderTree.Node(b, "dup")
        };

        var coalesced = CombinedFolderDedupe.CoalesceCombinedFolderKids(kids);

        Assert.Equal(2, coalesced.Count);
        Assert.Contains(coalesced, n => n.Id == a);
        Assert.Contains(coalesced, n => n.Id == b);
    }

    [Fact]
    public void CoalesceCombinedFolderKids_Ftd2_UnmappedLocalStaysWhenNoCloudTwin()
    {
        var unmapped = QuickStoreLocalRoot.RootId(@"D:\Notes\MyNotesFolder");
        var kids = new[] { new CloudFolderTree.Node(unmapped, "MyNotesFolder") };

        var coalesced = CombinedFolderDedupe.CoalesceCombinedFolderKids(kids);

        Assert.Single(coalesced);
        Assert.Equal(unmapped, coalesced[0].Id);
    }

    [Fact]
    public void CoalesceCombinedSiblings_Ftd2_ContentsLeafOnce_FilesPassThrough()
    {
        var cloudFolder = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var qsl1 = QuickStoreLocalRoot.RootId(@"D:\Cloud\User_Test_1");
        var file = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
        var rows = new[]
        {
            (Id: cloudFolder, Name: "User_Test_1", Folder: true),
            (Id: qsl1, Name: "User_Test_1", Folder: true),
            (Id: file, Name: "User_Test_1", Folder: false)
        };

        var coalesced = CombinedFolderDedupe.CoalesceCombinedSiblings(
            rows,
            r => r.Id,
            r => r.Name,
            r => r.Folder);

        Assert.Equal(2, coalesced.Count);
        Assert.Contains(coalesced, r => r.Id == cloudFolder);
        Assert.Contains(coalesced, r => r.Id == file);
        Assert.DoesNotContain(coalesced, r => r.Id == qsl1);
    }

    [Fact]
    public void CombinedLook_StaysIdentityOverCoalescedSet()
    {
        var mapped = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var qsl1 = QuickStoreLocalRoot.RootId(@"D:\Cloud\User_Test_1");
        var kids = CombinedFolderDedupe.CoalesceCombinedFolderKids(
            new[]
            {
                new CloudFolderTree.Node(mapped, "User_Test_1"),
                new CloudFolderTree.Node(qsl1, "User_Test_1")
            },
            id => id == qsl1);

        Assert.Single(kids);
        Assert.Equal(mapped, kids[0].Id);
        Assert.True(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.Both,
            FolderLookMode.Combined));
        Assert.False(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.CloudOnly,
            FolderLookMode.Local));
        Assert.False(CloudLookFilter.IsVisible(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            FolderLookMode.Cloud));
    }
}

using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class ShellTabToolbarChromeTests
{
    [Fact]
    public void PermanentActionIds_Empty_ForMessenger()
    {
        Assert.Empty(ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.MessengerTabIndex));
    }

    [Fact]
    public void PermanentActionIds_QuickStore_IsCloudChromeOnly()
    {
        var ids = ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.QuickStoreTabIndex);
        Assert.Equal(3, ids.Count);
        Assert.All(ids, id => Assert.True(ShellTabToolbarChrome.IsQuickStoreChromeAction(id)));
        Assert.Contains(ShellTabToolbarChrome.CloudRefreshActionId, ids);
        Assert.Contains(ShellTabToolbarChrome.CloudAddLocalActionId, ids);
        Assert.Contains(ShellTabToolbarChrome.CloudMapLocalActionId, ids);
        Assert.DoesNotContain(ShellTabToolbarChrome.NotesMapRootActionId, ids);
        Assert.Equal(
            new[]
            {
                ShellTabToolbarChrome.CloudRefreshActionId,
                ShellTabToolbarChrome.CloudAddLocalActionId,
                ShellTabToolbarChrome.CloudMapLocalActionId
            },
            ids);
    }

    [Fact]
    public void PermanentActionIds_LegacyNotesAndCloudAliases_SameAsQuickStore()
    {
        var qs = ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.QuickStoreTabIndex);
        Assert.Equal(qs, ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.NotesTabIndex));
        Assert.Equal(qs, ShellTabToolbarChrome.PermanentActionIds(ShellTabToolbarChrome.CloudTabIndex));
    }

    [Fact]
    public void PermanentCreateAndDownload_StillOffGear()
    {
        Assert.False(ShellTabToolbarChrome.AllowsPermanentCreateActions(ShellTabToolbarChrome.QuickStoreTabIndex));
        Assert.False(ShellTabToolbarChrome.AllowsPermanentDownloadOpenActions(ShellTabToolbarChrome.QuickStoreTabIndex));
    }

    [Fact]
    public void WiredPermanent_OnlyQuickStoreChrome()
    {
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.CloudRefreshActionId));
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.CloudAddLocalActionId));
        Assert.True(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.CloudMapLocalActionId));
        Assert.False(ShellTabToolbarChrome.IsWiredPermanentAction(ShellTabToolbarChrome.NotesAddRootActionId));
        Assert.False(ShellTabToolbarChrome.IsWiredPermanentAction("upload"));
        Assert.False(ShellTabToolbarChrome.IsCloudChromeAction(ShellTabToolbarChrome.NotesAddRootActionId));
    }
}

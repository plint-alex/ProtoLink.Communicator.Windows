using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerGroupLeavePreferApiTests
{
    [Fact]
    public void BuildLeavePath_MatchesLeave1PreferApi()
    {
        var id = Guid.Parse("dcd7703a-1111-2222-3333-444444444444");
        Assert.Equal(
            $"api/Messenger/groups/{id:D}/leave",
            MessengerGroupLeavePreferApi.BuildLeavePath(id));
    }

    [Fact]
    public void AtNdc5_ForbidsSoftHideDeleteEntityParentIdsLeave()
    {
        Assert.False(MessengerGroupLeavePreferApi.IsSoftHideLeaveAllowed());
        Assert.False(MessengerGroupLeavePreferApi.IsDeleteEntityLeaveAllowed());
        Assert.False(MessengerGroupLeavePreferApi.IsClientParentIdsLeaveAllowed());
    }

    [Fact]
    public void ShouldDropChatsRowAfterLeaveHttp_OnlyOnSuccess()
    {
        Assert.True(MessengerGroupLeavePreferApi.ShouldDropChatsRowAfterLeaveHttp(true));
        Assert.False(MessengerGroupLeavePreferApi.ShouldDropChatsRowAfterLeaveHttp(false));
    }
}

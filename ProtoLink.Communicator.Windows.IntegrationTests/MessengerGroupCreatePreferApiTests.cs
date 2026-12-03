using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerGroupCreatePreferApiTests
{
    private static readonly Guid Self = Guid.Parse("38a106af-1111-2222-3333-444444444444");
    private static readonly Guid Alex = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
    private static readonly Guid Tina = Guid.Parse("3a9a71a3-8c00-4b68-bf41-99f4a12245f1");

    [Fact]
    public void CanSubmit_RequiresTwoOthersAndTitle()
    {
        Assert.False(MessengerGroupCreatePreferApi.CanSubmit(new[] { Alex }, "Team"));
        Assert.False(MessengerGroupCreatePreferApi.CanSubmit(new[] { Alex, Tina }, "  "));
        Assert.True(MessengerGroupCreatePreferApi.CanSubmit(new[] { Alex, Tina }, "Team"));
    }

    [Fact]
    public void MemberUserIdsForRequest_IncludesSelf_Dedupes()
    {
        var members = MessengerGroupCreatePreferApi.MemberUserIdsForRequest(
            Self,
            new[] { Alex, Tina, Self, Alex });
        Assert.Equal(3, members.Count);
        Assert.Contains(Self, members);
        Assert.Contains(Alex, members);
        Assert.Contains(Tina, members);
    }

    [Fact]
    public void ParseCreateResponse_ReadsGroupIdAndReused()
    {
        var group = Guid.Parse("dcd7703a-1111-2222-3333-444444444444");
        var json =
            $"{{\"groupId\":\"{group:D}\",\"title\":\"alex+owner+Tina\",\"memberUserIds\":[],\"reused\":true}}";
        var parsed = MessengerGroupCreatePreferApi.ParseCreateResponse(json)!;
        Assert.Equal(group, parsed.GroupId);
        Assert.Equal("alex+owner+Tina", parsed.Title);
        Assert.True(parsed.Reused);
    }

    [Fact]
    public void CreatePath_IsPreferApiGroups()
    {
        Assert.Equal("api/Messenger/groups", MessengerGroupCreatePreferApi.CreatePath);
    }
}

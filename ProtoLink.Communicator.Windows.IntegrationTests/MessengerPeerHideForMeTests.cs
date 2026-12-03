using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerPeerHideForMeTests
{
    private sealed record Row(Guid Id, bool IsGroup);

    private static readonly Guid Self = Guid.Parse("38a106af-1111-2222-3333-444444444444");
    private static readonly Guid Alex = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
    private static readonly Guid Tina = Guid.Parse("3a9a71a3-8c00-4b68-bf41-99f4a12245f1");
    private static readonly Guid Group = Guid.Parse("dcd7703a-1111-2222-3333-444444444444");

    [Fact]
    public void OmitHiddenPeers_HidesPeer_KeepsGroup()
    {
        var next = MessengerPeerHideForMe.OmitHiddenPeers(
            new[] { new Row(Alex, false), new Row(Tina, false), new Row(Group, true) },
            new[] { Alex },
            c => c.IsGroup,
            c => c.Id);
        Assert.Equal(2, next.Count);
        Assert.Contains(next, c => c.Id == Tina);
        Assert.Contains(next, c => c.Id == Group && c.IsGroup);
        Assert.DoesNotContain(next, c => c.Id == Alex);
    }

    [Fact]
    public void WithHiddenPartner_AddsDurableId()
    {
        var set = MessengerPeerHideForMe.WithHiddenPartner(Array.Empty<Guid>(), Alex);
        Assert.Contains(Alex, set);
    }

    [Fact]
    public void CanHidePeer_RejectsGroupAndSelf()
    {
        Assert.True(MessengerPeerHideForMe.CanHidePeer(false, Self, Alex));
        Assert.False(MessengerPeerHideForMe.CanHidePeer(true, Self, Group));
        Assert.False(MessengerPeerHideForMe.CanHidePeer(false, Self, Self));
    }
}

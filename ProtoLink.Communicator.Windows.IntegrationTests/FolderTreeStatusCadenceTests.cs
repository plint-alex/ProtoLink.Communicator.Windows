using ProtoLink.Communicator.Windows.Navigation;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>SMP1 Phase 2: cadenced status updates coalesce overlapping rebuild requests.</summary>
[Trait("Category", "Offline")]
public class FolderTreeStatusCadenceTests
{
    [Fact]
    public void Run_CoalescesOverlappingRequests_IntoFollowUpPass()
    {
        var busy = false;
        var queued = false;
        var runs = 0;
        var nestedQueued = false;

        FolderTreeStatusCadence.Run(ref busy, ref queued, () =>
        {
            runs++;
            if (!nestedQueued)
            {
                nestedQueued = true;
                // Nested request while busy → must queue, not re-enter.
                FolderTreeStatusCadence.Run(ref busy, ref queued, () => runs++);
                Assert.True(queued);
                Assert.Equal(1, runs);
            }
        });

        Assert.False(busy);
        Assert.False(queued);
        Assert.Equal(2, runs);
    }

    [Fact]
    public void Run_Idle_RunsOnce()
    {
        var busy = false;
        var queued = false;
        var runs = 0;
        FolderTreeStatusCadence.Run(ref busy, ref queued, () => runs++);
        Assert.Equal(1, runs);
        Assert.False(busy);
        Assert.False(queued);
    }
}

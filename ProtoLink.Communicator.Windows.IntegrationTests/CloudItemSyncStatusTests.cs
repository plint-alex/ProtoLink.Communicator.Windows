using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class CloudItemSyncStatusTests
{
    [Theory]
    [InlineData(null, "Synced")]
    [InlineData("", "Synced")]
    [InlineData(CloudItemSyncStatus.PhaseSynced, "Synced")]
    [InlineData(CloudItemSyncStatus.PhasePendingMeta, "Pending meta")]
    [InlineData(CloudItemSyncStatus.PhaseTransferring, "Transferring")]
    [InlineData(CloudItemSyncStatus.PhasePendingDelete, "Pending delete")]
    [InlineData(CloudItemSyncStatus.PhaseFailed, "Failed")]
    public void LabelForPhase_ExactEnLabels(string? phase, string expected) =>
        Assert.Equal(expected, CloudItemSyncStatus.LabelForPhase(phase));

    [Fact]
    public void IsAwaitingLocalBytes_SkipsDeleteEntityClass()
    {
        Assert.True(CloudItemSyncStatus.IsAwaitingLocalBytes(CloudItemSyncStatus.PhaseTransferring));
        Assert.True(CloudItemSyncStatus.IsAwaitingLocalBytes(CloudItemSyncStatus.PhasePendingMeta));
        // MSR1: sticky Failed re-awaits materialize (same class as Transferring).
        Assert.True(CloudItemSyncStatus.IsAwaitingLocalBytes(CloudItemSyncStatus.PhaseFailed));
        Assert.False(CloudItemSyncStatus.IsAwaitingLocalBytes(CloudItemSyncStatus.PhaseSynced));
        Assert.False(CloudItemSyncStatus.IsAwaitingLocalBytes(""));
        Assert.False(CloudItemSyncStatus.IsAwaitingLocalBytes(CloudItemSyncStatus.PhasePendingDelete));
    }

    [Fact]
    public void ShowsUnsyncedAffordance_NotForSynced()
    {
        Assert.False(CloudItemSyncStatus.ShowsUnsyncedAffordance(""));
        Assert.False(CloudItemSyncStatus.ShowsUnsyncedAffordance(CloudItemSyncStatus.PhaseSynced));
        Assert.True(CloudItemSyncStatus.ShowsUnsyncedAffordance(CloudItemSyncStatus.PhaseTransferring));
        Assert.True(CloudItemSyncStatus.ShowsUnsyncedAffordance(CloudItemSyncStatus.PhasePendingDelete));
        Assert.True(CloudItemSyncStatus.ShowsUnsyncedAffordance(CloudItemSyncStatus.PhaseFailed));
    }
}

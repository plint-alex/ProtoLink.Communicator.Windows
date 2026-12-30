using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Force lock-wait / download statuses must stay visible over listing Ready/Loading and the
/// network banner (tester FAIL 1.0.87 FORCE_NO_PROGRESS).
/// </summary>
[Trait("Category", "Offline")]
public class ForceProgressStatusTests
{
    [Theory]
    [InlineData("Waiting for sync lock…")]
    [InlineData("Waiting for sync lock")]
    [InlineData("Force download…")]
    [InlineData("Force download complete.")]
    [InlineData("Force upload…")]
    [InlineData("Timed out waiting for sync lock.")]
    public void IsForceProgressStatus_RecognizesForceLane(string status)
    {
        Assert.True(CloudViewModel.IsForceProgressStatus(status));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ready")]
    [InlineData("Loading...")]
    [InlineData("Upload paused.")]
    [InlineData("Uploading local changes…")]
    public void IsForceProgressStatus_RejectsListingAndUploadNoise(string? status)
    {
        Assert.False(CloudViewModel.IsForceProgressStatus(status));
    }

    [Theory]
    [InlineData("Syncing User_Test_1 · local")]
    [InlineData("Syncing Protolink.ru · cloud meta")]
    [InlineData("Syncing Notes · file bytes · download · photo.jpg")]
    [InlineData("Uploading local changes…")]
    [InlineData("Waiting for sync lock…")]
    public void ShouldKeepMappedSyncStatus_ProtectsPipelineAndForce(string status)
    {
        Assert.True(CloudViewModel.ShouldKeepMappedSyncStatus(status));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ready")]
    [InlineData("Loading...")]
    [InlineData("Waiting for network…")]
    public void ShouldKeepMappedSyncStatus_AllowsListingSettle(string? status)
    {
        Assert.False(CloudViewModel.ShouldKeepMappedSyncStatus(status));
    }
}

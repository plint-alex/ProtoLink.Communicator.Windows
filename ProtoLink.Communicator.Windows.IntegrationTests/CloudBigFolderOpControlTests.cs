using ProtoLink.Communicator.Windows.Services;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>Decision BF1 — Cancel/Retry chrome + soft-block helpers (offline).</summary>
[Trait("Category", "Offline")]
public class CloudBigFolderOpControlTests
{
    [Theory]
    [InlineData("Syncing…")]
    [InlineData("Syncing...")]
    [InlineData("Uploading…")]
    [InlineData("Full sync queued…")]
    [InlineData("Waiting for sync lock…")]
    [InlineData("Force download…")]
    [InlineData("Force upload…")]
    [InlineData("Deleting…")]
    public void IsCancellableBusyStatus_TrueForInFlightOps(string status)
    {
        Assert.True(CloudBigFolderOpControl.IsCancellableBusyStatus(status));
        Assert.False(CloudBigFolderOpControl.IsRetryableStatus(status));
    }

    [Theory]
    [InlineData("Ready")]
    [InlineData("Soft Ready")]
    [InlineData("Cancelled")]
    [InlineData("Cancelling…")]
    [InlineData("")]
    [InlineData(null)]
    public void IsCancellableBusyStatus_FalseWhenIdleOrCancelling(string? status)
    {
        Assert.False(CloudBigFolderOpControl.IsCancellableBusyStatus(status));
    }

    [Theory]
    [InlineData("Cancelled")]
    [InlineData("Timed out waiting for sync lock.")]
    [InlineData("Something went wrong. See details.")]
    [InlineData("Sync failed")]
    public void IsRetryableStatus_TrueAfterCancelOrFail(string status)
    {
        Assert.True(CloudBigFolderOpControl.IsRetryableStatus(status));
        Assert.False(CloudBigFolderOpControl.IsCancellableBusyStatus(status));
    }

    [Fact]
    public void SoftBlockBusyMessage_IsNonEmpty()
    {
        Assert.False(string.IsNullOrWhiteSpace(CloudBigFolderOpControl.SoftBlockBusyMessage));
        Assert.Contains("Cancel", CloudBigFolderOpControl.SoftBlockBusyMessage, StringComparison.OrdinalIgnoreCase);
    }
}

using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>CDC1 offline: abort gate + incomplete partial discard (AT-CDC1-1…5 helpers).</summary>
[Trait("Category", "Offline")]
public class CloudDeleteCancelTransfersTests : IDisposable
{
    public CloudDeleteCancelTransfersTests()
    {
        CloudTransferAbortGate.ResetForTests();
    }

    public void Dispose() => CloudTransferAbortGate.ResetForTests();

    [Fact]
    public void AbortTransfers_MarksIdsAndCancelsLinkedItem()
    {
        var id = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
        using var lease = CloudTransferAbortGate.BeginItem(id, CancellationToken.None);
        Assert.False(lease.Token.IsCancellationRequested);
        Assert.False(CloudTransferAbortGate.IsAborted(id));

        CloudTransferAbortGate.AbortTransfers(new[] { id });
        Assert.True(CloudTransferAbortGate.IsAborted(id));
        Assert.True(lease.Token.IsCancellationRequested);
    }

    [Fact]
    public void BeginItem_WhenAlreadyAborted_TokenIsCancelled()
    {
        var id = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
        CloudTransferAbortGate.AbortTransfers(new[] { id });
        using var lease = CloudTransferAbortGate.BeginItem(id, CancellationToken.None);
        Assert.True(lease.Token.IsCancellationRequested);
    }

    [Fact]
    public void ShouldDiscardIncompletePartial_OnlyTransferringWithLocalFile()
    {
        Assert.False(CloudDeleteCancelTransfers.ShouldDiscardIncompletePartial(
            isFolder: false, CloudItemSyncStatus.PhaseTransferring, localFileExists: false));
        Assert.True(CloudDeleteCancelTransfers.ShouldDiscardIncompletePartial(
            isFolder: false, CloudItemSyncStatus.PhaseTransferring, localFileExists: true));
        Assert.False(CloudDeleteCancelTransfers.ShouldDiscardIncompletePartial(
            isFolder: false, CloudItemSyncStatus.PhaseSynced, localFileExists: true));
        Assert.False(CloudDeleteCancelTransfers.ShouldDiscardIncompletePartial(
            isFolder: true, CloudItemSyncStatus.PhaseTransferring, localFileExists: true));
    }

    [Fact]
    public void DiscardIncompletePartialsForIds_DeletesOnlyAbortedTransferring_LeavesSibling()
    {
        var root = Path.Combine(Path.GetTempPath(), "cdc1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var abortedId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
            var siblingId = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
            var partial = Path.Combine(root, "partial.bin");
            var sibling = Path.Combine(root, "sibling.bin");
            File.WriteAllBytes(partial, new byte[] { 1, 2, 3 });
            File.WriteAllBytes(sibling, new byte[] { 9, 9 });

            var discarded = CloudDeleteCancelTransfers.DiscardIncompletePartialsForIds(
                root,
                new (Guid, string, bool, string?)[]
                {
                    (abortedId, "partial.bin", false, CloudItemSyncStatus.PhaseTransferring),
                    (siblingId, "sibling.bin", false, CloudItemSyncStatus.PhaseTransferring),
                    (abortedId, "complete.txt", false, CloudItemSyncStatus.PhaseSynced),
                },
                new HashSet<Guid> { abortedId });

            Assert.Contains("partial.bin", discarded);
            Assert.False(File.Exists(partial));
            Assert.True(File.Exists(sibling));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void ShouldSkipTransfer_WhenAborted()
    {
        var id = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee");
        Assert.False(CloudDeleteCancelTransfers.ShouldSkipTransfer(id, _ => false));
        Assert.True(CloudDeleteCancelTransfers.ShouldSkipTransfer(id, x => x == id));
        Assert.False(CloudDeleteCancelTransfers.ShouldSkipTransfer(Guid.Empty, _ => true));
    }

    [Fact]
    public void ClearAborted_AllowsFutureTransfers()
    {
        var id = Guid.Parse("ffffffff-ffff-4fff-8fff-ffffffffffff");
        CloudTransferAbortGate.AbortTransfers(new[] { id });
        Assert.True(CloudTransferAbortGate.IsAborted(id));
        CloudTransferAbortGate.ClearAborted(new[] { id });
        Assert.False(CloudTransferAbortGate.IsAborted(id));
    }
}

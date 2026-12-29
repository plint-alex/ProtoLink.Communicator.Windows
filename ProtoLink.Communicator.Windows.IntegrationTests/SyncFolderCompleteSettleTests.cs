using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public sealed class SyncFolderCompleteSettleTests
{
    [Fact]
    public void CountUnsetLocalPaths_IgnoresPathsAlreadyInMeta()
    {
        var local = new[] { "a", "a/b", "a/b/file.txt", "orphan.txt" };
        var meta = new[] { "a", "a/b" };
        Assert.Equal(2, SyncFolderCompleteSettle.CountUnsetLocalPaths(local, meta));
    }

    [Fact]
    public void CountUnsetLocalPaths_NormalizesSeparatorsAndCase()
    {
        var local = new[] { @"A\B\File.TXT" };
        var meta = new[] { "a/b/file.txt" };
        Assert.Equal(0, SyncFolderCompleteSettle.CountUnsetLocalPaths(local, meta));
    }

    [Fact]
    public void BoundMetaRelativePaths_IgnoresUnboundLocalOnlyRows()
    {
        var meta = new[]
        {
            new SyncItemMeta { RelativePath = "bound.txt", RemoteId = Guid.NewGuid() },
            new SyncItemMeta { RelativePath = "unbound.txt", RemoteId = Guid.Empty }
        };
        var bound = SyncFolderCompleteSettle.BoundMetaRelativePaths(meta).ToList();
        Assert.Equal(new[] { "bound.txt" }, bound);
        Assert.Equal(1, SyncFolderCompleteSettle.CountUnsetLocalPaths(
            new[] { "bound.txt", "unbound.txt" }, bound));
    }

    [Fact]
    public void ShouldRunAnotherPass_StopsWhenSettled()
    {
        var last = new SyncFolderCompleteSettle.PassResult(Applied: 3, RemainingUnsetLocal: 0, RetriableSkips: 0);
        Assert.False(SyncFolderCompleteSettle.ShouldRunAnotherPass(1, last));
    }

    [Fact]
    public void ShouldRunAnotherPass_ContinuesWhenAppliedUnlockedChildren()
    {
        var last = new SyncFolderCompleteSettle.PassResult(Applied: 1, RemainingUnsetLocal: 2, RetriableSkips: 0);
        Assert.True(SyncFolderCompleteSettle.ShouldRunAnotherPass(1, last));
    }

    [Fact]
    public void ShouldRunAnotherPass_OneRetriableListingRetryOnly()
    {
        var stagnant = new SyncFolderCompleteSettle.PassResult(
            Applied: 0, RemainingUnsetLocal: 3, RetriableSkips: 2);
        Assert.True(SyncFolderCompleteSettle.ShouldRunAnotherPass(1, stagnant));
        Assert.False(SyncFolderCompleteSettle.ShouldRunAnotherPass(2, stagnant));
    }

    [Fact]
    public void ShouldRunAnotherPass_WouldCollapseOnlyDoesNotLoop()
    {
        var collapseOnly = new SyncFolderCompleteSettle.PassResult(
            Applied: 0, RemainingUnsetLocal: 2, RetriableSkips: 0);
        Assert.False(SyncFolderCompleteSettle.ShouldRunAnotherPass(1, collapseOnly));
    }
}

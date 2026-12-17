using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class SerialUpdateGuardTests
{
    [Fact]
    public void TryBegin_second_caller_is_rejected_until_End()
    {
        var guard = new SerialUpdateGuard();
        Assert.True(guard.TryBegin());
        Assert.True(guard.IsRunning);
        Assert.False(guard.TryBegin());

        guard.End();
        Assert.False(guard.IsRunning);
        Assert.True(guard.TryBegin());
        guard.End();
    }
}

using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class NotesQuietReadyStatusTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ready")]
    [InlineData("ready")]
    [InlineData("Notes editor ready")]
    [InlineData("Notes either ready")]
    [InlineData("Notes ready")]
    public void IsQuiet_Hides_Ready_Variants(string? text)
    {
        Assert.True(NotesQuietReadyStatus.IsQuiet(text));
    }

    [Theory]
    [InlineData("Saved at 12:00:00")]
    [InlineData("Syncing…")]
    [InlineData("Error while saving. See details.")]
    [InlineData("Opened")]
    public void IsQuiet_Keeps_Busy_Statuses(string text)
    {
        Assert.False(NotesQuietReadyStatus.IsQuiet(text));
    }
}

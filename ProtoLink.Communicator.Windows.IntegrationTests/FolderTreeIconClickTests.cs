using ProtoLink.Communicator.Windows.Navigation;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>FIC1: composite icon toggles when expandable; name opens; leaves open via icon.</summary>
[Trait("Category", "Offline")]
public class FolderTreeIconClickTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Chevron_AlwaysToggles(bool showExpandAffordance)
    {
        var intent = FolderTreeIconClick.Resolve(
            FolderTreeIconClick.Target.ExpandChevron,
            showExpandAffordance);
        Assert.Equal(FolderTreeIconClick.Intent.ToggleExpand, intent);
    }

    [Fact]
    public void CompositeIcon_Expandable_Toggles()
    {
        var intent = FolderTreeIconClick.Resolve(
            FolderTreeIconClick.Target.CompositeIcon,
            showExpandAffordance: true);
        Assert.Equal(FolderTreeIconClick.Intent.ToggleExpand, intent);
    }

    [Fact]
    public void CompositeIcon_Leaf_Opens()
    {
        var intent = FolderTreeIconClick.Resolve(
            FolderTreeIconClick.Target.CompositeIcon,
            showExpandAffordance: false);
        Assert.Equal(FolderTreeIconClick.Intent.Open, intent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NameOrBody_AlwaysOpens(bool showExpandAffordance)
    {
        var intent = FolderTreeIconClick.Resolve(
            FolderTreeIconClick.Target.NameOrBody,
            showExpandAffordance);
        Assert.Equal(FolderTreeIconClick.Intent.Open, intent);
    }
}

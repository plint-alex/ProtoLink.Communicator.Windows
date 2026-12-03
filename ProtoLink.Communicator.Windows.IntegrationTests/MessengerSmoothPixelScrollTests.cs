using System.Text.RegularExpressions;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Messenger chat list must scroll by pixels (smooth), not one ListBox item per notch,
/// while keeping UI virtualization honest (VirtualizingPanel.ScrollUnit=Pixel — not CanContentScroll=False).
/// </summary>
[Trait("Category", "Offline")]
public class MessengerSmoothPixelScrollTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var view = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
            if (File.Exists(view))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Communicator.Windows repo root from " + AppContext.BaseDirectory);
    }

    private static string NamedElementOpenTag(string viewText, string elementName)
    {
        var named = Regex.Match(
            viewText,
            $@"x:Name=""{Regex.Escape(elementName)}""[^>]*>",
            RegexOptions.Singleline);
        Assert.True(named.Success, $"missing {elementName}");
        return named.Value;
    }

    [Fact]
    public void MessagesList_Uses_Pixel_ScrollUnit_With_Virtualization()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        var text = File.ReadAllText(path);
        var open = NamedElementOpenTag(text, "MessagesList");

        Assert.Contains("VirtualizingPanel.ScrollUnit=\"Pixel\"", open, StringComparison.Ordinal);
        Assert.Contains("VirtualizingPanel.IsVirtualizing=\"True\"", open, StringComparison.Ordinal);
        Assert.Contains("ScrollViewer.CanContentScroll=\"True\"", open, StringComparison.Ordinal);
        Assert.DoesNotContain("ScrollViewer.CanContentScroll=\"False\"", open, StringComparison.Ordinal);
    }
}

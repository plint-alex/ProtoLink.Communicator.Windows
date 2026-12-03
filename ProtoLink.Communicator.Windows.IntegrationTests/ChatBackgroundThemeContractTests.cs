using System.Text.RegularExpressions;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// CBG1-REVERT: Notes/Cloud content panes use white ListBackground/ContentBackground;
/// Messenger message list keeps ChatBackgroundBrush (#EFEAE2 light / #0E1621 dark).
/// </summary>
[Trait("Category", "Offline")]
public class ChatBackgroundThemeContractTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var theme = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Themes", "Theme.Light.xaml");
            if (File.Exists(theme))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Communicator.Windows repo root from " + AppContext.BaseDirectory);
    }

    private static string BrushColor(string themeText, string key)
    {
        var m = Regex.Match(
            themeText,
            $@"<SolidColorBrush\s+x:Key=""{Regex.Escape(key)}""\s+Color=""([^""]+)""",
            RegexOptions.CultureInvariant);
        Assert.True(m.Success, $"Missing SolidColorBrush {key}");
        return m.Groups[1].Value;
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
    public void Light_ListBackground_IsWhite_NotChatBeige()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Themes", "Theme.Light.xaml");
        var text = File.ReadAllText(path);
        Assert.Equal("#FFEFEAE2", BrushColor(text, "ChatBackgroundBrush"));
        Assert.Equal("#FFFFFFFF", BrushColor(text, "ListBackground"));
        Assert.Equal("#FFFFFFFF", BrushColor(text, "ContentBackground"));
    }

    [Fact]
    public void Dark_ChatBackgroundBrush_Stays_TelegramDark()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Themes", "Theme.Dark.xaml");
        var text = File.ReadAllText(path);
        Assert.Equal("#FF0E1621", BrushColor(text, "ChatBackgroundBrush"));
    }

    [Theory]
    [InlineData("NotesView.xaml", "TreePane", "ListBackground")]
    [InlineData("NotesView.xaml", "SiblingPanel", "ListBackground")]
    [InlineData("CloudView.xaml", "TreePane", "ListBackground")]
    [InlineData("CloudView.xaml", "ListPane", "ListBackground")]
    public void ContentPanes_Use_PreChatListOrContentFill(string viewFile, string elementName, string expectedBrush)
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", viewFile);
        var text = File.ReadAllText(path);
        var open = NamedElementOpenTag(text, elementName);
        Assert.Contains(
            $"Background=\"{{DynamicResource {expectedBrush}}}\"",
            open,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Background=\"{DynamicResource ChatBackgroundBrush}\"",
            open,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NotesView.xaml", "EditorHost")]
    [InlineData("CloudView.xaml", "EntityPane")]
    public void ContentPanes_WithoutExplicitFill_DoNotUse_ChatBackgroundBrush(string viewFile, string elementName)
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", viewFile);
        var text = File.ReadAllText(path);
        var open = NamedElementOpenTag(text, elementName);
        Assert.DoesNotContain(
            "Background=\"{DynamicResource ChatBackgroundBrush}\"",
            open,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Messenger_MessagesList_Keeps_ChatBackgroundBrush()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        var text = File.ReadAllText(path);
        var open = NamedElementOpenTag(text, "MessagesList");
        Assert.Contains(
            "Background=\"{DynamicResource ChatBackgroundBrush}\"",
            open,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Messenger_ContactsList_Uses_ListBackground_NotChat()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        var text = File.ReadAllText(path);
        var open = NamedElementOpenTag(text, "ContactsList");
        Assert.Contains(
            "Background=\"{DynamicResource ListBackground}\"",
            open,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Background=\"{DynamicResource ChatBackgroundBrush}\"",
            open,
            StringComparison.Ordinal);
    }
}

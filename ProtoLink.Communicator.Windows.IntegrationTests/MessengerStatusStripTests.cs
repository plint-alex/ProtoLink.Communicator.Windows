using System.Text.RegularExpressions;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// MLS1/MLS2/MLS4 — loading ⇒ bottom status visible; idle strip collapsed; no Ready text; center overlay absent.
/// </summary>
[Trait("Category", "Offline")]
public class MessengerStatusStripTests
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

    [Theory]
    [InlineData(true, false, null, MessengerStatusStrip.LoadingStatus)]
    [InlineData(false, true, null, MessengerStatusStrip.UpdatingStatus)]
    [InlineData(true, true, null, MessengerStatusStrip.LoadingStatus)]
    [InlineData(false, false, null, "")]
    [InlineData(false, false, "Copied", "Copied")]
    public void ResolveBottomStatus_LoadingGoesToBottom(
        bool chatLoading,
        bool contactsLoading,
        string? ephemeral,
        string expected)
    {
        Assert.Equal(
            expected,
            MessengerStatusStrip.ResolveBottomStatus(chatLoading, contactsLoading, ephemeral));
    }

    [Fact]
    public void ResolveBottomStatus_IdleDoesNotPaintReady()
    {
        var idle = MessengerStatusStrip.ResolveBottomStatus(false, false);
        Assert.Equal(string.Empty, idle);
        Assert.NotEqual(MessengerStatusStrip.ReadyStatus, idle);
    }

    [Fact]
    public void CenterOverlays_AlwaysAbsent()
    {
        Assert.False(MessengerStatusStrip.ShowCenterChatLoading(true));
        Assert.False(MessengerStatusStrip.ShowCenterChatLoading(false));
        Assert.False(MessengerStatusStrip.ShowCenterContactsLoading(true));
        Assert.False(MessengerStatusStrip.ShowCenterContactsLoading(false));
    }

    [Fact]
    public void BottomStrip_CollapsedWhenIdle_VisibleWhenBusy()
    {
        // MLS4: supersedes MLS2 reserved idle height.
        Assert.False(MessengerStatusStrip.ShowBottomStatusStrip(false, false));
        Assert.True(MessengerStatusStrip.ShowBottomStatusStrip(true, false));
        Assert.True(MessengerStatusStrip.ShowBottomStatusStrip(false, true));
        Assert.True(MessengerStatusStrip.ShowBottomStatusStrip(false, false, "Copied"));
    }

    [Fact]
    public void MessengerView_DocksStatusBottom_NoCenterChatLoadingOverlay()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        var text = File.ReadAllText(path);

        Assert.Contains("x:Name=\"ChatStatusStrip\"", text, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ContactsStatusStrip\"", text, StringComparison.Ordinal);
        Assert.Contains("BottomStatusText", text, StringComparison.Ordinal);
        Assert.Contains("ShowBottomStatusStrip", text, StringComparison.Ordinal);

        // Chat loading AutomationProperties must live on the bottom strip, not a centered overlay.
        var chatLoading = Regex.Match(
            text,
            @"AutomationProperties\.Name=""Chat loading""[\s\S]{0,200}",
            RegexOptions.Multiline);
        Assert.True(chatLoading.Success, "Chat loading a11y name missing");
        Assert.DoesNotContain("VerticalAlignment=\"Center\"", chatLoading.Value, StringComparison.Ordinal);

        // No IsChatLoading-bound centered Loading… TextBlock remains.
        Assert.DoesNotMatch(
            new Regex(
                @"Text=""Loading…""[\s\S]{0,280}IsChatLoading",
                RegexOptions.Singleline),
            text);
        Assert.DoesNotMatch(
            new Regex(
                @"IsChatLoading[\s\S]{0,280}Text=""Loading…""",
                RegexOptions.Singleline),
            text);
    }

    [Fact]
    public void MessengerView_ChatStatusStrip_UnderComposer()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        var text = File.ReadAllText(path);

        // MLS3: composer (ComposerBox) precedes ChatStatusStrip in ChatPane; strip is Grid.Row=3.
        var composerIdx = text.IndexOf("x:Name=\"ComposerBox\"", StringComparison.Ordinal);
        var stripIdx = text.IndexOf("x:Name=\"ChatStatusStrip\"", StringComparison.Ordinal);
        Assert.True(composerIdx >= 0, "ComposerBox missing");
        Assert.True(stripIdx >= 0, "ChatStatusStrip missing");
        Assert.True(composerIdx < stripIdx, "MLS3: ChatStatusStrip must be under composer (after ComposerBox in XAML)");
        Assert.Contains("x:Name=\"ChatStatusStrip\" Grid.Row=\"3\"", text, StringComparison.Ordinal);
        Assert.Contains("MinHeight=\"28\"", text, StringComparison.Ordinal);
    }
}

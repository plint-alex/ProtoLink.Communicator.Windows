using System.Text.RegularExpressions;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// MLS1/MLS2/MLS4/MLS5 — loading ⇒ bottom status visible; idle strip collapsed; no Ready;
/// concurrent candidates rotate one-by-one.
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
    public void ListConcurrentCandidates_ListsAllHonestStatuses_NoConcat()
    {
        var both = MessengerStatusStrip.ListConcurrentCandidates(true, true);
        Assert.Equal(
            new[] { MessengerStatusStrip.LoadingStatus, MessengerStatusStrip.UpdatingStatus },
            both);

        var withSoft = MessengerStatusStrip.ListConcurrentCandidates(true, true, "Copied");
        Assert.Equal(
            new[]
            {
                MessengerStatusStrip.LoadingStatus,
                MessengerStatusStrip.UpdatingStatus,
                "Copied"
            },
            withSoft);

        Assert.DoesNotContain(" / ", string.Join("", withSoft), StringComparison.Ordinal);
        Assert.DoesNotContain("\n", string.Join("", withSoft), StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveVisibleStatus_RotatesOneByOne_WhileMulti()
    {
        var candidates = MessengerStatusStrip.ListConcurrentCandidates(true, true, "Copied");
        Assert.Equal(3, candidates.Count);

        Assert.Equal(
            MessengerStatusStrip.LoadingStatus,
            MessengerStatusStrip.ResolveVisibleStatus(candidates, 0));
        Assert.Equal(
            MessengerStatusStrip.UpdatingStatus,
            MessengerStatusStrip.ResolveVisibleStatus(candidates, MessengerStatusStrip.RotateIntervalMs));
        Assert.Equal(
            "Copied",
            MessengerStatusStrip.ResolveVisibleStatus(candidates, MessengerStatusStrip.RotateIntervalMs * 2L));
        Assert.Equal(
            MessengerStatusStrip.LoadingStatus,
            MessengerStatusStrip.ResolveVisibleStatus(candidates, MessengerStatusStrip.RotateIntervalMs * 3L));

        // Never concatenates — always exactly one of the candidates.
        for (var i = 0; i < 10; i++)
        {
            var visible = MessengerStatusStrip.ResolveVisibleStatus(
                candidates,
                i * (long)MessengerStatusStrip.RotateIntervalMs);
            Assert.Contains(visible, candidates);
            Assert.DoesNotContain(" / ", visible, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ResolveVisibleStatus_SingleCandidate_ShowsImmediately()
    {
        var one = MessengerStatusStrip.ListConcurrentCandidates(true, false);
        Assert.Equal(
            MessengerStatusStrip.LoadingStatus,
            MessengerStatusStrip.ResolveVisibleStatus(one, MessengerStatusStrip.RotateIntervalMs * 99L));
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

    [Fact]
    public void MessengerViewModel_WiresMls5RotateTimer()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "ViewModels", "MessengerViewModel.cs");
        var text = File.ReadAllText(path);
        Assert.Contains("EnsureStatusRotateTimer", text, StringComparison.Ordinal);
        Assert.Contains("ListConcurrentCandidates", text, StringComparison.Ordinal);
        Assert.Contains("RotateIntervalMs", text, StringComparison.Ordinal);
        Assert.Contains("clockMs: _statusClockMs", text, StringComparison.Ordinal);
    }
}

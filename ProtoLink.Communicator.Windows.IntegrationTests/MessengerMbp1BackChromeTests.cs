using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>MBP1 — Messenger ← in Settings/actions panel; hide when chat list visible (offline).</summary>
[Trait("Category", "Offline")]
public class MessengerMbp1BackChromeTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void ShouldShowShellBack_OnlyNarrowOpenConversation(
        bool compact, bool hasContact, bool expected)
    {
        Assert.Equal(expected, MessengerShellBackChrome.ShouldShowShellBack(compact, hasContact));
    }

    [Fact]
    public void CompactBreakpoint_MatchesMessengerView()
    {
        Assert.Equal(600, MessengerShellBackChrome.CompactBreakpoint);
        Assert.Equal(600, Views.MessengerView.CompactBreakpoint);
    }

    [Fact]
    public void ViewModel_ShowChatBackButton_FollowsMbp1Gate()
    {
        using var http = new HttpClient { BaseAddress = new Uri("http://localhost/") };
        var vm = new MessengerViewModel(new StubAuth(), http);

        vm.IsCompactLayout = false;
        Assert.False(vm.ShowChatBackButton);

        vm.IsCompactLayout = true;
        Assert.False(vm.ShowChatBackButton);

        var peer = new Contact
        {
            Id = Guid.Parse("8f3a1111-2222-3333-4444-555555555555"),
            Name = "Ada"
        };
        vm.SelectedContact = peer;
        Assert.True(vm.ShowChatBackButton);
        Assert.True(vm.BackToContactsCommand.CanExecute(null));

        vm.BackToContactsCommand.Execute(null);
        Assert.Null(vm.SelectedContact);
        Assert.False(vm.ShowChatBackButton);
    }

    [Fact]
    public void MessengerView_NoChatHeaderBackButton_ShellOwnsSlot()
    {
        var messengerXaml = ReadSource("ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        Assert.DoesNotContain("BackToContactsCommand", messengerXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowChatBackButton", messengerXaml, StringComparison.Ordinal);
        Assert.Contains("MBP1", messengerXaml, StringComparison.Ordinal);

        var mainXaml = ReadSource("ProtoLink.Communicator.Windows", "MainWindow.xaml");
        var toolbarIdx = mainXaml.IndexOf("TabToolbarPanel", StringComparison.Ordinal);
        var settingsIdx = mainXaml.IndexOf("SettingsButtonInTemplate", StringComparison.Ordinal);
        Assert.True(toolbarIdx >= 0 && settingsIdx > toolbarIdx,
            "TabToolbarPanel (← host) must sit left of SettingsButtonInTemplate");

        var chrome = ReadSource(
            "ProtoLink.Communicator.Windows", "Utilities", "ShellTabToolbarChrome.cs");
        Assert.Contains("MessengerBackActionId", chrome, StringComparison.Ordinal);
        Assert.Contains("messenger-back", chrome, StringComparison.Ordinal);
    }

    private static string ReadSource(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(
                new[] { dir.FullName }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = dir.Parent;
        }

        throw new FileNotFoundException(string.Join(Path.DirectorySeparatorChar, relativeParts));
    }

    private sealed class StubAuth : IAuthService
    {
        public bool IsAuthenticated => false;
        public TokenData? CurrentToken => null;

        public Task<LoginResult> LoginAsync(string login, string password) =>
            throw new NotSupportedException();

        public Task<RegisterResult> RegisterAsync(string email, string password, string lang) =>
            throw new NotSupportedException();

        public Task<ChangePasswordResult> ChangePasswordAsync(string currentPassword, string newPassword) =>
            throw new NotSupportedException();

        public Task<bool> RefreshTokenAsync() => Task.FromResult(false);

        public Task<TokenRefreshOutcome> RefreshTokenOutcomeAsync() =>
            Task.FromResult(TokenRefreshOutcome.Rejected);

        public void Logout() { }
    }
}

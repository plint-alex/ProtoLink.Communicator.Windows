using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>Messenger message Copy text (M14) — label + can-execute gate + body ≠ Guid (offline; no clipboard).</summary>
[Trait("Category", "Offline")]
public class MessengerCopyTextTests
{
    [Fact]
    public void CopyTextLabel_EnglishAndRussian_DistinctFromCopyId()
    {
        Assert.Equal("Copy text", ShareAccountStrings.CopyTextLabel("en"));
        Assert.Equal("Копировать текст", ShareAccountStrings.CopyTextLabel("ru"));
        Assert.NotEqual(
            ShareAccountStrings.CopyIdLabel("en"),
            ShareAccountStrings.CopyTextLabel("en"));
        Assert.NotEqual(
            ShareAccountStrings.CopyIdLabel("ru"),
            ShareAccountStrings.CopyTextLabel("ru"));
        Assert.NotEqual(
            ShareAccountStrings.CopyContactIdLabel("en"),
            ShareAccountStrings.CopyTextLabel("en"));

        using var http = new HttpClient { BaseAddress = new Uri("http://localhost/") };
        var vm = new MessengerViewModel(new StubAuth(), http);
        Assert.Equal(ShareAccountStrings.CopyTextLabel(null), vm.CopyTextLabel);
    }

    [Fact]
    public void CopyTextCommand_CanExecute_RequiresNonWhitespaceBody_NotDateSeparator()
    {
        using var http = new HttpClient { BaseAddress = new Uri("http://localhost/") };
        var vm = new MessengerViewModel(new StubAuth(), http);

        Assert.False(vm.CopyTextCommand.CanExecute(null));

        var empty = new MessageViewModel { EntityId = Guid.NewGuid(), Text = "" };
        Assert.False(vm.CopyTextCommand.CanExecute(empty));
        Assert.False(MessengerViewModel.CanCopyMessageText(empty));
        Assert.Null(MessengerViewModel.TryGetMessageTextForClipboard(empty));

        var whitespace = new MessageViewModel { EntityId = Guid.NewGuid(), Text = "   \t" };
        Assert.False(vm.CopyTextCommand.CanExecute(whitespace));

        var dateChip = MessageViewModel.DateHeader("Today");
        Assert.False(vm.CopyTextCommand.CanExecute(dateChip));

        var attachmentOnly = new MessageViewModel { EntityId = Guid.NewGuid(), Text = string.Empty };
        Assert.False(vm.CopyTextCommand.CanExecute(attachmentOnly));
    }

    [Fact]
    public void TryGetMessageTextForClipboard_ReturnsBody_NotGuid()
    {
        var id = Guid.Parse("a1b2c3d4-e5f6-7890-abcd-ef1234567890");
        var lasting = new MessageViewModel { EntityId = id, Text = "Hello peer\nline 2" };

        using var http = new HttpClient { BaseAddress = new Uri("http://localhost/") };
        var vm = new MessengerViewModel(new StubAuth(), http);

        Assert.True(vm.CopyTextCommand.CanExecute(lasting));
        Assert.Equal("Hello peer\nline 2", MessengerViewModel.TryGetMessageTextForClipboard(lasting));
        Assert.NotEqual(
            ShareAccountStrings.FormatEntityIdForClipboard(id),
            MessengerViewModel.TryGetMessageTextForClipboard(lasting));

        // Copy id still independently gated by Guid (M13 coexistence).
        Assert.True(vm.CopyIdCommand.CanExecute(lasting));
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
        public Task<ProtoLink.Communicator.Windows.Utilities.TokenRefreshOutcome> RefreshTokenOutcomeAsync() => Task.FromResult(ProtoLink.Communicator.Windows.Utilities.TokenRefreshOutcome.Rejected);

        public void Logout() { }
    }
}

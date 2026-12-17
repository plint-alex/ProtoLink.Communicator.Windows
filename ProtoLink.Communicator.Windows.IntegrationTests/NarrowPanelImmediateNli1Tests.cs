using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>NLI1 — Win narrow panel switch paints immediately (offline AT-NLI1-1…4).</summary>
[Trait("Category", "Offline")]
public class NarrowPanelImmediateNli1Tests
{
    [Fact]
    public void AtNli1_1_Messenger_NarrowOpenChat_ShowsMessagesPaneAndHidesList()
    {
        using var http = new HttpClient { BaseAddress = new Uri("http://localhost/") };
        var vm = new MessengerViewModel(new StubAuth(), http);
        vm.IsCompactLayout = true;
        Assert.True(vm.ShowContactsPane);
        Assert.False(vm.ShowChatPane);

        vm.SelectedContact = new Contact
        {
            Id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            Name = "NLI1"
        };

        Assert.False(vm.ShowContactsPane);
        Assert.True(vm.ShowChatPane);

        var open = MessengerNarrowColumnLayout.Resolve(isCompactLayout: true, hasSelectedContact: true);
        Assert.False(open.ShowContacts);
        Assert.True(open.ShowChat);
        Assert.True(open.ContactsFill);
        Assert.False(open.ChatColumnOpen);
        Assert.Equal(0, open.ChatGridColumn);

        var list = MessengerNarrowColumnLayout.Resolve(isCompactLayout: true, hasSelectedContact: false);
        Assert.True(list.ShowContacts);
        Assert.False(list.ShowChat);
        Assert.True(list.ContactsFill);
        Assert.False(list.ChatColumnOpen);
        Assert.Equal(0, list.ChatGridColumn);

        var wide = MessengerNarrowColumnLayout.Resolve(isCompactLayout: false, hasSelectedContact: true);
        Assert.True(wide.ShowContacts);
        Assert.True(wide.ShowChat);
        Assert.False(wide.ContactsFill);
        Assert.True(wide.ChatColumnOpen);
        Assert.Equal(1, wide.ChatGridColumn);
    }

    [Fact]
    public void AtNli1_2_Messenger_NarrowOpenChat_ShellBackVisible()
    {
        using var http = new HttpClient { BaseAddress = new Uri("http://localhost/") };
        var vm = new MessengerViewModel(new StubAuth(), http);
        vm.IsCompactLayout = true;
        Assert.False(vm.ShowChatBackButton);

        vm.SelectedContact = new Contact
        {
            Id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            Name = "NLI1"
        };

        Assert.True(vm.ShowChatBackButton);
        Assert.True(MessengerShellBackChrome.ShouldShowShellBack(true, true));
    }

    [Theory]
    [InlineData(CloudExplorerColumnLayout.CompactPanel.Tree, true, false, false)]
    [InlineData(CloudExplorerColumnLayout.CompactPanel.Contents, false, true, true)]
    public void AtNli1_3_QuickStore_NarrowPanelAndBackXor(
        CloudExplorerColumnLayout.CompactPanel panel,
        bool expectTree,
        bool expectContents,
        bool expectBack)
    {
        Assert.Equal(
            expectTree,
            CloudExplorerColumnLayout.ShouldShowTreePanel(true, panel, showFolderTree: true));
        Assert.Equal(
            expectContents,
            CloudExplorerColumnLayout.ShouldShowContentsPanel(true, panel, showFolderTree: true));
        Assert.Equal(
            expectBack,
            QuickStoreShellBackChrome.ShouldShowShellBack(
                isCompactLayout: true,
                panel,
                showFolderTree: true,
                canGoBack: true));
        Assert.True(
            CloudExplorerColumnLayout.TreeXorBackHolds(true, panel, showFolderTree: true));
    }

    [Fact]
    public void AtNli1_4_Soft_ClosedXorAndWiresStillHold()
    {
        Assert.True(
            CloudExplorerColumnLayout.TreeXorBackHolds(
                true, CloudExplorerColumnLayout.CompactPanel.Tree, true));
        Assert.True(
            CloudExplorerColumnLayout.TreeXorBackHolds(
                true, CloudExplorerColumnLayout.CompactPanel.Contents, true));
        Assert.False(MessengerShellBackChrome.ShouldShowShellBack(false, true));
        Assert.Equal(600, Views.MessengerView.CompactBreakpoint);
        Assert.Equal(700, CloudExplorerColumnLayout.CompactBreakpoint);
    }

    [Fact]
    public void Views_CallNarrowPanelLayoutInvalidate_AfterColumnSwitch()
    {
        var helper = ReadSource(
            "ProtoLink.Communicator.Windows", "Utilities", "NarrowPanelLayoutInvalidate.cs");
        Assert.Contains("AfterPanelSwitch", helper, StringComparison.Ordinal);
        Assert.Contains("InvalidateMeasure", helper, StringComparison.Ordinal);
        Assert.Contains("UpdateLayout", helper, StringComparison.Ordinal);
        Assert.Contains("NLI1", helper, StringComparison.Ordinal);

        var messenger = ReadSource(
            "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml.cs");
        Assert.Contains("NarrowPanelLayoutInvalidate.AfterPanelSwitch", messenger, StringComparison.Ordinal);
        Assert.Contains("MessengerNarrowColumnLayout.Resolve", messenger, StringComparison.Ordinal);
        Assert.Contains("SetCurrentValue", messenger, StringComparison.Ordinal);
        Assert.Contains("Grid.SetColumn(ChatPane", messenger, StringComparison.Ordinal);
        Assert.Contains("ChatGridColumn", messenger, StringComparison.Ordinal);
        Assert.Contains("DispatcherPriority.Send", messenger, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "BeginInvoke(ApplyColumnWidths, DispatcherPriority.Loaded)",
            messenger,
            StringComparison.Ordinal);

        var columnHelper = ReadSource(
            "ProtoLink.Communicator.Windows", "Utilities", "MessengerNarrowColumnLayout.cs");
        Assert.Contains("Resolve", columnHelper, StringComparison.Ordinal);
        Assert.Contains("NLI1", columnHelper, StringComparison.Ordinal);
        Assert.Contains("ChatGridColumn", columnHelper, StringComparison.Ordinal);
        Assert.Contains("overlay", columnHelper, StringComparison.OrdinalIgnoreCase);

        var cloud = ReadSource(
            "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml.cs");
        Assert.Contains("NarrowPanelLayoutInvalidate.AfterPanelSwitch", cloud, StringComparison.Ordinal);

        var notes = ReadSource(
            "ProtoLink.Communicator.Windows", "Views", "NotesView.xaml.cs");
        Assert.Contains("NarrowPanelLayoutInvalidate.AfterPanelSwitch", notes, StringComparison.Ordinal);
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

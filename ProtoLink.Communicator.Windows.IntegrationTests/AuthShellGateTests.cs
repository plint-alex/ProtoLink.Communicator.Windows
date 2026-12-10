using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Offline coverage for Quick store / Notes-without-login shell gate (QS1 · #notes-without-login).
/// </summary>
[Trait("Category", "Offline")]
public class AuthShellGateTests
{
    [Fact]
    public void HideTabsUntilAuthenticated_IsFalse()
    {
        Assert.False(AuthShellGate.HideTabsUntilAuthenticated);
    }

    [Theory]
    [InlineData(AuthShellGate.MessengerTabIndex, true)]
    [InlineData(AuthShellGate.QuickStoreTabIndex, false)]
    public void TabRequiresLogin_OnlyMessenger(int tab, bool expected)
    {
        Assert.Equal(expected, AuthShellGate.TabRequiresLogin(tab));
    }

    [Fact]
    public void ShouldPromptLoginForTab_WhenUnsignedMessengerOnly()
    {
        Assert.True(AuthShellGate.ShouldPromptLoginForTab(false, AuthShellGate.MessengerTabIndex));
        Assert.False(AuthShellGate.ShouldPromptLoginForTab(false, AuthShellGate.QuickStoreTabIndex));
        Assert.False(AuthShellGate.ShouldPromptLoginForTab(true, AuthShellGate.MessengerTabIndex));
        Assert.False(AuthShellGate.ShouldPromptLoginForTab(true, AuthShellGate.QuickStoreTabIndex));
    }

    [Fact]
    public void SignedIn_MessengerOrQuickStore_NeverOpensSettingsForLogin()
    {
        Assert.False(AuthShellGate.ShouldOpenSettingsForLogin(true, AuthShellGate.MessengerTabIndex));
        Assert.False(AuthShellGate.ShouldOpenSettingsForLogin(true, AuthShellGate.QuickStoreTabIndex));
        Assert.Equal(
            AuthShellGate.MessengerTabIndex,
            AuthShellGate.ResolveTabAfterLoginGate(true, AuthShellGate.MessengerTabIndex));
        Assert.Equal(
            AuthShellGate.QuickStoreTabIndex,
            AuthShellGate.ResolveTabAfterLoginGate(true, AuthShellGate.QuickStoreTabIndex));
    }

    [Fact]
    public void Unsigned_Messenger_StillPromptsLoginWithHonestBanner()
    {
        Assert.True(AuthShellGate.ShouldOpenSettingsForLogin(false, AuthShellGate.MessengerTabIndex));
        Assert.False(AuthShellGate.ShouldOpenSettingsForLogin(false, AuthShellGate.QuickStoreTabIndex));
        Assert.Equal(
            AuthShellGate.QuickStoreTabIndex,
            AuthShellGate.ResolveTabAfterLoginGate(false, AuthShellGate.MessengerTabIndex));
        Assert.Contains("Sign in", AuthShellGate.LoginRequiredSettingsTitle, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Messenger", AuthShellGate.LoginRequiredMessageForTab(AuthShellGate.MessengerTabIndex));
        Assert.Contains("Quick store", AuthShellGate.LoginRequiredMessageForTab(AuthShellGate.MessengerTabIndex));
    }

    [Fact]
    public void ResolveTabAfterAuthChange_BouncesMessengerToQuickStoreWhenUnsigned()
    {
        Assert.Equal(
            AuthShellGate.QuickStoreTabIndex,
            AuthShellGate.ResolveTabAfterAuthChange(false, AuthShellGate.MessengerTabIndex));
        Assert.Equal(
            AuthShellGate.QuickStoreTabIndex,
            AuthShellGate.ResolveTabAfterAuthChange(false, AuthShellGate.QuickStoreTabIndex));
        Assert.Equal(
            AuthShellGate.MessengerTabIndex,
            AuthShellGate.ResolveTabAfterAuthChange(true, AuthShellGate.MessengerTabIndex));
    }

    [Fact]
    public void UnsignedDefaultTab_IsQuickStore()
    {
        Assert.Equal(AuthShellGate.QuickStoreTabIndex, AuthShellGate.UnsignedDefaultTabIndex);
    }

    [Fact]
    public void SignedInDefaultTab_IsMessenger()
    {
        Assert.Equal(AuthShellGate.MessengerTabIndex, AuthShellGate.SignedInDefaultTabIndex);
    }

    [Theory]
    [InlineData(true, AuthShellGate.MessengerTabIndex)]
    [InlineData(false, AuthShellGate.QuickStoreTabIndex)]
    public void ResolveInitialTab_SignedInMessenger_UnsignedQuickStore(bool authenticated, int expected)
    {
        Assert.Equal(expected, AuthShellGate.ResolveInitialTab(authenticated));
    }

    [Fact]
    public void ResolveTabAfterAuthChange_KeepsQuickStoreWhenSignedIn()
    {
        Assert.Equal(
            AuthShellGate.QuickStoreTabIndex,
            AuthShellGate.ResolveTabAfterAuthChange(true, AuthShellGate.QuickStoreTabIndex));
    }

    [Fact]
    public void LegacyAliases_PointAtQuickStore()
    {
        Assert.Equal(AuthShellGate.QuickStoreTabIndex, AuthShellGate.NotesTabIndex);
        Assert.Equal(AuthShellGate.QuickStoreTabIndex, AuthShellGate.CloudTabIndex);
    }
}

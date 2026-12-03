namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Notes-without-login shell policy (<c>#notes-without-login</c>) + signed-in Messenger main tab
/// (<c>#messenger-startup-priority</c>).
/// Unsigned users keep the tab shell; Messenger / Cloud require login (Settings/Auth).
/// Signed-in users must land on the chosen tab — never Settings
/// (<c>#windows-communicator-messenger-cloud-opens-settings</c>).
/// </summary>
public static class AuthShellGate
{
    public const int MessengerTabIndex = 0;
    public const int NotesTabIndex = 1;
    public const int CloudTabIndex = 2;

    /// <summary>
    /// Legacy full-screen AuthFlow over the tab strip is retired — Notes must stay reachable signed-out.
    /// </summary>
    public static bool HideTabsUntilAuthenticated => false;

    public static bool TabRequiresLogin(int tabIndex) =>
        tabIndex is MessengerTabIndex or CloudTabIndex;

    public static bool ShouldPromptLoginForTab(bool isAuthenticated, int tabIndex) =>
        !isAuthenticated && TabRequiresLogin(tabIndex);

    /// <summary>
    /// When authenticated, Messenger/Cloud selection must stay on that tab (never open Settings).
    /// </summary>
    public static bool ShouldOpenSettingsForLogin(bool isAuthenticated, int tabIndex) =>
        ShouldPromptLoginForTab(isAuthenticated, tabIndex);

    /// <summary>Settings chrome title when login is required for a gated tab.</summary>
    public static string LoginRequiredSettingsTitle => "Sign in required";

    /// <summary>Honest banner so Settings open is not mistaken for wrong-tab navigation.</summary>
    public static string LoginRequiredMessageForTab(int tabIndex) => tabIndex switch
    {
        MessengerTabIndex =>
            "Sign in to open Messenger. Notes stay available without login.",
        CloudTabIndex =>
            "Sign in to open Cloud. Notes stay available without login.",
        _ => "Sign in required for this feature. Notes stay available without login.",
    };

    public static int UnsignedDefaultTabIndex => NotesTabIndex;

    /// <summary>Cold start / after login: Messenger is the main signed-in tab (Job #2).</summary>
    public static int SignedInDefaultTabIndex => MessengerTabIndex;

    /// <summary>
    /// Initial tab for a fresh shell: signed-in → Messenger; unsigned → Notes.
    /// Does not bounce intentional Notes/Cloud selection while already authenticated.
    /// </summary>
    public static int ResolveInitialTab(bool isAuthenticated) =>
        isAuthenticated ? SignedInDefaultTabIndex : UnsignedDefaultTabIndex;

    /// <summary>
    /// After logout (or unsigned boot), bounce Messenger/Cloud selection to Notes.
    /// Signed-in users keep their current tab (Notes stays reachable after cold Messenger land).
    /// </summary>
    public static int ResolveTabAfterAuthChange(bool isAuthenticated, int currentTabIndex) =>
        ShouldPromptLoginForTab(isAuthenticated, currentTabIndex)
            ? UnsignedDefaultTabIndex
            : currentTabIndex;

    /// <summary>
    /// Tab index that remains selected after a login-gated click:
    /// signed-in → requested tab; unsigned → Notes (Settings opens separately with banner).
    /// </summary>
    public static int ResolveTabAfterLoginGate(bool isAuthenticated, int requestedTabIndex) =>
        ShouldPromptLoginForTab(isAuthenticated, requestedTabIndex)
            ? UnsignedDefaultTabIndex
            : requestedTabIndex;
}

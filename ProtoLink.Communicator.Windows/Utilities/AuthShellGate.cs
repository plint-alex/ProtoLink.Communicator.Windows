namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Quick store / Notes-without-login shell policy (QS1 · <c>#notes-without-login</c>)
/// + signed-in Messenger main tab (<c>#messenger-startup-priority</c>).
/// Unsigned users keep the tab shell; Messenger requires login (Settings/Auth).
/// Quick store allows local browse + Notes edit unsigned; Map/Sync/remote stay op-gated.
/// Signed-in users must land on the chosen tab — never Settings
/// (<c>#windows-communicator-messenger-cloud-opens-settings</c>).
/// </summary>
public static class AuthShellGate
{
    public const int MessengerTabIndex = 0;
    /// <summary>QS1 single surface (was Notes tab index 1 + Cloud tab index 2).</summary>
    public const int QuickStoreTabIndex = 1;

    /// <summary>Legacy alias — Quick store (was standalone Notes).</summary>
    public const int NotesTabIndex = QuickStoreTabIndex;

    /// <summary>Legacy alias — Quick store (was standalone Cloud at index 2).</summary>
    public const int CloudTabIndex = QuickStoreTabIndex;

    /// <summary>
    /// Legacy full-screen AuthFlow over the tab strip is retired — Quick store must stay reachable signed-out.
    /// </summary>
    public static bool HideTabsUntilAuthenticated => false;

    public static bool TabRequiresLogin(int tabIndex) =>
        tabIndex == MessengerTabIndex;

    public static bool ShouldPromptLoginForTab(bool isAuthenticated, int tabIndex) =>
        !isAuthenticated && TabRequiresLogin(tabIndex);

    /// <summary>
    /// When authenticated, Messenger/Quick store selection must stay on that tab (never open Settings).
    /// </summary>
    public static bool ShouldOpenSettingsForLogin(bool isAuthenticated, int tabIndex) =>
        ShouldPromptLoginForTab(isAuthenticated, tabIndex);

    /// <summary>Settings chrome title when login is required for a gated tab.</summary>
    public static string LoginRequiredSettingsTitle => "Sign in required";

    /// <summary>Honest banner so Settings open is not mistaken for wrong-tab navigation.</summary>
    public static string LoginRequiredMessageForTab(int tabIndex) => tabIndex switch
    {
        MessengerTabIndex =>
            "Sign in to open Messenger. Quick store (local Notes) stays available without login.",
        QuickStoreTabIndex =>
            "Sign in for Cloud map, sync, and remote folders. Local Quick store stays available without login.",
        _ => "Sign in required for this feature. Quick store stays available without login.",
    };

    public static int UnsignedDefaultTabIndex => QuickStoreTabIndex;

    /// <summary>Cold start / after login: Messenger is the main signed-in tab (Job #2).</summary>
    public static int SignedInDefaultTabIndex => MessengerTabIndex;

    /// <summary>
    /// Initial tab for a fresh shell: signed-in → Messenger; unsigned → Quick store.
    /// Does not bounce intentional Quick store selection while already authenticated.
    /// </summary>
    public static int ResolveInitialTab(bool isAuthenticated) =>
        isAuthenticated ? SignedInDefaultTabIndex : UnsignedDefaultTabIndex;

    /// <summary>
    /// After logout (or unsigned boot), bounce Messenger selection to Quick store.
    /// Signed-in users keep their current tab.
    /// </summary>
    public static int ResolveTabAfterAuthChange(bool isAuthenticated, int currentTabIndex) =>
        ShouldPromptLoginForTab(isAuthenticated, currentTabIndex)
            ? UnsignedDefaultTabIndex
            : currentTabIndex;

    /// <summary>
    /// Tab index that remains selected after a login-gated click:
    /// signed-in → requested tab; unsigned → Quick store (Settings opens separately with banner).
    /// </summary>
    public static int ResolveTabAfterLoginGate(bool isAuthenticated, int requestedTabIndex) =>
        ShouldPromptLoginForTab(isAuthenticated, requestedTabIndex)
            ? UnsignedDefaultTabIndex
            : requestedTabIndex;
}

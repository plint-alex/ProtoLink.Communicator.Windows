namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Chrome-minimal cycle-1: create + Download/Open must not live on the
/// permanent shell TabToolbar (FAB / empty / context / entity ⋮ / Info own those jobs).
/// QS1/QSL1: Quick store gear chrome = CARG1 Refresh + Add-local + Map-to-Cloud.
/// MBP1: Messenger ← Back lives left of Settings in this same panel (visibility-bound).
/// MCA1: Messenger New group icon in this same panel (no contacts Chats/Refresh header).
/// QBP1: Quick store ← Back last in QS actions (immediately left of Settings).
/// Notes-only Add/Remove/Map gear actions are deleted with the dual-tab IA.
/// </summary>
public static class ShellTabToolbarChrome
{
    public const int MessengerTabIndex = 0;
    public const int QuickStoreTabIndex = 1;

    /// <summary>Legacy alias — Quick store.</summary>
    public const int NotesTabIndex = QuickStoreTabIndex;

    /// <summary>Legacy alias — Quick store.</summary>
    public const int CloudTabIndex = QuickStoreTabIndex;

    // Kept as id strings for any leftover wiring; PermanentActionIds no longer emits them (QS1).
    public const string NotesAddRootActionId = "notes-add-root";
    public const string NotesRemoveRootActionId = "notes-remove-root";
    public const string NotesMapRootActionId = "notes-map-root";

    public const string CloudRefreshActionId = "cloud-refresh";
    public const string CloudAddLocalActionId = "cloud-add-local";
    /// <summary>QSL1: explicit E6 Map affordance (auth-gated) beside local-only Add.</summary>
    public const string CloudMapLocalActionId = "cloud-map-local";

    /// <summary>QBP1: ← Back to Folders — left of Settings; visibility = tree off-screen.</summary>
    public const string QuickStoreBackActionId = "quick-store-back";

    /// <summary>MCA1: New group icon — left of MBP1 ← / Settings (always on Messenger tab).</summary>
    public const string MessengerNewGroupActionId = "messenger-new-group";

    /// <summary>MBP1: ← Back to chats — immediately left of Settings; visibility = list off-screen.</summary>
    public const string MessengerBackActionId = "messenger-back";

    private static readonly string[] MessengerChromeActions =
    {
        MessengerNewGroupActionId,
        // Last = immediately left of Settings gear (MBP1).
        MessengerBackActionId
    };

    private static readonly string[] QuickStoreChromeActions =
    {
        CloudRefreshActionId,
        CloudAddLocalActionId,
        CloudMapLocalActionId,
        // Last = immediately left of Settings gear (QBP1).
        QuickStoreBackActionId
    };

    /// <summary>
    /// Permanent TabToolbar actions for a shell tab.
    /// Messenger: MCA1 New group + MBP1 ← Back (visibility-bound).
    /// Quick store: Refresh + Add-local + Map + QBP1 ← Back.
    /// </summary>
    public static IReadOnlyList<string> PermanentActionIds(int selectedTabIndex) =>
        selectedTabIndex == QuickStoreTabIndex
            ? QuickStoreChromeActions
            : selectedTabIndex == MessengerTabIndex
                ? MessengerChromeActions
                : Array.Empty<string>();

    public static bool AllowsPermanentCreateActions(int selectedTabIndex) =>
        PermanentActionIds(selectedTabIndex).Any(static id =>
            id is "new-folder" or "upload" or "add-local");

    public static bool AllowsPermanentDownloadOpenActions(int selectedTabIndex) =>
        PermanentActionIds(selectedTabIndex).Any(static id =>
            id is "download" or "open-in-browser");

    public static bool IsNotesRootChromeAction(string actionId) =>
        actionId is NotesAddRootActionId or NotesRemoveRootActionId or NotesMapRootActionId;

    public static bool IsCloudChromeAction(string actionId) =>
        actionId is CloudRefreshActionId or CloudAddLocalActionId or CloudMapLocalActionId
            or QuickStoreBackActionId;

    public static bool IsQuickStoreChromeAction(string actionId) =>
        IsCloudChromeAction(actionId);

    public static bool IsMessengerChromeAction(string actionId) =>
        actionId is MessengerNewGroupActionId or MessengerBackActionId;

    public static bool IsWiredPermanentAction(string actionId) =>
        IsQuickStoreChromeAction(actionId) || IsMessengerChromeAction(actionId);
}

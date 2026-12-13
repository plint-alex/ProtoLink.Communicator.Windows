namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// STP1 — shell tab panel always stays visible; Messenger + Cloud/Quick store status texts live
/// in that same panel. Idle/Ready hides only the status text (never the tabs; never paint Ready).
/// Supersedes MLS3 under-composer / CSB2 under-info display placement; MLS4/CSB3 hide-Ready intent
/// remains as text-only hide. MLS5 rotate feeds this slot via Messenger bottom status.
/// </summary>
public static class ShellTabStatusPanel
{
    public const string NetworkStatusText = "Waiting for network…";

    /// <summary>STP1 — tab chrome must never collapse for idle/Ready status.</summary>
    public static bool TabsAlwaysVisible => true;

    /// <summary>Whether the status text row inside the tabs panel should paint.</summary>
    public static bool ShowStatusText(string? displayText) =>
        !string.IsNullOrWhiteSpace(displayText);

    /// <summary>
    /// Resolve the single status string for the shell tabs-panel slot from the active tab.
    /// Quiet Ready / blank ⇒ null (hide text only). Network banner owns Cloud slot unless Force
    /// already won via <paramref name="cloudShowStatusBanner"/>.
    /// </summary>
    public static string? ResolveDisplayText(
        int selectedTabIndex,
        string? messengerBottomStatus,
        string? cloudStatusText,
        bool cloudShowNetworkBanner,
        bool cloudShowStatusBanner)
    {
        if (selectedTabIndex == AuthShellGate.MessengerTabIndex)
        {
            var msg = messengerBottomStatus?.Trim();
            return string.IsNullOrEmpty(msg) ? null : msg;
        }

        if (selectedTabIndex == AuthShellGate.QuickStoreTabIndex)
        {
            if (cloudShowNetworkBanner)
                return NetworkStatusText;
            if (cloudShowStatusBanner)
            {
                var cloud = cloudStatusText?.Trim();
                return string.IsNullOrEmpty(cloud) ? null : cloud;
            }

            return null;
        }

        return null;
    }
}

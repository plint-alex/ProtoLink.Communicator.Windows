namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Durable login contracts (Gap #windows-communicator-messenger-cloud-opens-settings).
/// <c>token.dat</c> must survive normal close/restart and must not be wiped on transient
/// refresh failures or during shutdown — silent ClearToken makes Notes-without-login look
/// like a Messenger/Cloud → Settings nav bug.
/// </summary>
public static class AuthSessionDurability
{
    public const string TokenFileName = "token.dat";

    /// <summary>Shutdown / Closing must never delete the durable session file.</summary>
    public static bool MustPreserveTokenDuringShutdown => true;

    /// <summary>
    /// Clear session (Logout / ClearToken) only on definitive auth rejection while not shutting down.
    /// </summary>
    public static bool ShouldClearSessionOnUnauthorized(
        bool isShuttingDown,
        TokenRefreshOutcome refreshOutcome)
    {
        if (isShuttingDown && MustPreserveTokenDuringShutdown)
            return false;

        return refreshOutcome == TokenRefreshOutcome.Rejected;
    }

    /// <summary>
    /// Classify HTTP refresh response status when the refresh call itself completed.
    /// </summary>
    public static TokenRefreshOutcome ClassifyRefreshHttpStatus(int statusCode)
    {
        if (statusCode >= 200 && statusCode < 300)
            return TokenRefreshOutcome.Success;

        // Auth rejection — safe to sign out.
        if (statusCode is 401 or 403 or 400)
            return TokenRefreshOutcome.Rejected;

        // 408/429/5xx and other non-success — keep durable token.
        return TokenRefreshOutcome.TransientFailure;
    }
}

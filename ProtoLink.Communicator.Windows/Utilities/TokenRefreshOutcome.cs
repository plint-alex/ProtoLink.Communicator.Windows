namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Result of an access-token refresh attempt.
/// Distinguishes definitive auth rejection (safe to clear session) from transient failures
/// (keep <c>token.dat</c> so login survives network blips / zombie-exit races).
/// </summary>
public enum TokenRefreshOutcome
{
    /// <summary>New access token saved.</summary>
    Success = 0,

    /// <summary>Server rejected refresh (401/403 or empty invalid body) — session may be cleared.</summary>
    Rejected = 1,

    /// <summary>Connectivity / 5xx / unexpected transport — do not ClearToken.</summary>
    TransientFailure = 2,
}

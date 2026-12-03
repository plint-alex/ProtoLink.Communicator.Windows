namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Sick-connection UI policy (#comm-win-sick-connection): prefer online when reachable,
/// paint last-good local cache when not, write cache ASAP on success.
/// </summary>
public static class PreferOnlineUiCache
{
    /// <summary>Always attempt Api refresh after a cache paint (cache is never a stale-only mode).</summary>
    public static bool ShouldRefreshOnlineAfterCachePaint => true;

    /// <summary>
    /// After disk/memory paint, contact display names must be re-fetched from Api —
    /// do not treat painted login strings as authoritative memory-cache hits.
    /// </summary>
    public static bool ShouldForceLoginRefreshAfterCachePaint => ShouldRefreshOnlineAfterCachePaint;

    /// <summary>
    /// Interactive budget abandon is not a connectivity failure. Sticky OfflineBanner would
    /// leave healthy Api sessions stuck on Waiting for network after a slow StartupFast.
    /// </summary>
    public static bool ShouldShowOfflineBannerOnInteractiveBudgetElapsed => false;

    /// <summary>
    /// Cold start may open last-good UserContacts bag id from disk before page-all escalate —
    /// avoids self-only while ~100+ thin bags are listed (SELF_ONLY_TINA_MISSING).
    /// </summary>
    public static bool ShouldPreferCachedUserContactsBag => true;

    /// <summary>
    /// Persist bag id only when the list is partner-bearing — never stamp a self-only thin bag
    /// as the cold-start authority.
    /// </summary>
    public static bool ShouldPersistUserContactsBagId(int contactCount) =>
        contactCount >= UserContactsBagHelpers.PartnerRowThreshold;

    /// <summary>Paint disk/memory cache before waiting on network when a prior payload exists.</summary>
    public static bool ShouldPaintCacheBeforeOnline(bool hasCachedPayload) => hasCachedPayload;

    /// <summary>
    /// Cold Cloud LastOpen: when Api resolve fails/sick and a listing disk payload exists for
    /// LastOpen, open that folder offline so TryPaintListingFromDisk can run (not blank Loading).
    /// </summary>
    public static bool ShouldOpenLastOpenFromListingDisk(bool hasListingDiskPayload) =>
        ShouldPaintCacheBeforeOnline(hasListingDiskPayload);

    /// <summary>
    /// After listing soft-fail, do not EnsureRoot/hub-fallback when last-good rows are painted —
    /// hub navigate would wipe Cloud sick paint (CACHE_PAINT_CLOUD).
    /// </summary>
    public static bool ShouldFallbackToHubAfterListingSoftFail(
        bool isKnownCloudRoot,
        bool hasPaintedListingRows) =>
        isKnownCloudRoot && !hasPaintedListingRows;

    /// <summary>Write/refresh local cache immediately when Api returns success (not deferred to idle/shutdown).</summary>
    public static bool ShouldWriteCacheAsap(bool onlineFetchSucceeded) => onlineFetchSucceeded;

    /// <summary>
    /// Soft-fail expected connectivity: keep painted cache / do not blank chrome.
    /// Unexpected failures may still clear or show error paths at the call site.
    /// </summary>
    public static bool ShouldKeepCacheOnSoftFail(bool isExpectedConnectivityFailure, bool hasCachedPayload) =>
        isExpectedConnectivityFailure && hasCachedPayload;

    /// <summary>
    /// Navigate/list start: prefer painting cache over clearing to empty when cache exists.
    /// </summary>
    public static bool ShouldClearChromeForLoad(bool hasCachedPayloadForTarget) => !hasCachedPayloadForTarget;

    /// <summary>
    /// Replace painted Messenger contacts only when online is at least as complete.
    /// Blocks thin StartupFast / self-only bags from wiping a richer disk paint (Tina).
    /// </summary>
    public static bool ShouldReplaceContactsList(int onlineContactCount, int paintedContactCount) =>
        onlineContactCount >= paintedContactCount;

    /// <summary>
    /// Persist contacts cache when the peer list is not a shrink vs last-good disk.
    /// Group-only shrink (Prefer Api omit / leave — NDC1 CACHE1) is allowed; Tina thin-bag
    /// peer wipe is not. Compare peer counts, not total rows (groups may drop).
    /// </summary>
    public static bool ShouldReplaceContactsCache(int incomingPeerCount, int existingPeerCount) =>
        incomingPeerCount >= existingPeerCount;

    /// <summary>
    /// Count peer rows (non-group) for <see cref="ShouldReplaceContactsCache"/>.
    /// </summary>
    public static int CountPeerContacts<T>(IEnumerable<T> contacts, Func<T, bool> isGroup) =>
        contacts.Count(c => !isGroup(c));
}

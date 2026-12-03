namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Conversation message history windowing: newest-first Skip/Take on GetEntities
/// (ConversationUserIds). Open chat fetches one recent page; older pages use NextOlderSkip.
/// </summary>
public static class MessengerMessageHistoryPage
{
    /// <summary>Bounded open-chat / older-page size. Do not raise without Skip paging.</summary>
    public const int PageSize = 100;

    /// <summary>True when a newest-first page was full — more older rows may exist.</summary>
    public static bool HasMoreOlder(int pageRowCount, int pageSize = PageSize) =>
        pageRowCount >= pageSize;

    /// <summary>Skip for the next older page after <paramref name="fetchedNewestFirstCount"/> rows.</summary>
    public static int NextOlderSkip(int fetchedNewestFirstCount) =>
        fetchedNewestFirstCount < 0 ? 0 : fetchedNewestFirstCount;

    /// <summary>
    /// After Skip=0 recent fetch: keep a higher water mark if older pages were already loaded.
    /// </summary>
    public static int AfterRecentFetch(int priorFetchedCount, int recentRowCount)
    {
        var recent = recentRowCount < 0 ? 0 : recentRowCount;
        var prior = priorFetchedCount < 0 ? 0 : priorFetchedCount;
        return Math.Max(prior, recent);
    }

    /// <summary>After an older-page fetch: advance the newest-first high-water mark.</summary>
    public static int AfterOlderFetch(int priorFetchedCount, int olderRowCount)
    {
        var prior = priorFetchedCount < 0 ? 0 : priorFetchedCount;
        var older = olderRowCount < 0 ? 0 : olderRowCount;
        return prior + older;
    }

    /// <summary>
    /// Near-top scroll threshold (px) to request the next older page.
    /// </summary>
    public const double LoadOlderScrollThresholdPx = 80;

    /// <summary>
    /// True only for a real user scroll toward older messages near the top.
    /// Layout/open settle (extent change with VerticalOffset still 0) must not auto-page.
    /// WPF: <paramref name="verticalChange"/> is negative when the user scrolls up.
    /// </summary>
    public static bool ShouldRequestOlderOnScroll(
        bool stickToBottom,
        bool loadingOlder,
        bool canLoadOlder,
        double verticalOffset,
        double verticalChange,
        double thresholdPx = LoadOlderScrollThresholdPx)
    {
        if (stickToBottom || loadingOlder || !canLoadOlder) return false;
        // Ignore extent-only / settle noise — require upward user scroll.
        if (verticalChange >= -0.1) return false;
        if (thresholdPx < 0) thresholdPx = 0;
        return verticalOffset <= thresholdPx;
    }
}

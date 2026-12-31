namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// LDS1: Sync writes the local store and bytes; Cloud/Quick store UI paints that store.
/// Click/nav must not await live GetEntities or a mapped/local disk walk when the store
/// already has the folder. Exclusive Sync must not marshal LoadCurrent as a pipeline step.
/// </summary>
public static class UiLocalDbSyncLds1
{
    /// <summary>AT-LDS1-3: exclusive Sync / Force must not reload listing as a pipeline step.</summary>
    public static bool ExclusiveSyncReloadsListingAsPipelineStep => false;

    /// <summary>AT-LDS1-3: LocalStore / CloudMeta must not marshal UI listing refresh.</summary>
    public static bool PipelineStepMarshalsUiRefresh => false;

    /// <summary>
    /// AT-LDS1-2: when listing-cache or sync metadata already knows the folder, nav paints
    /// that store and does not await GetEntities. Unknown store may still GetEntities.
    /// </summary>
    public static bool ShouldAwaitLiveGetEntitiesOnNav(bool listingCachePresent, bool metaKnown) =>
        !listingCachePresent && !metaKnown;

    /// <summary>
    /// AT-LDS1-4: mapped/local disk scan is background when the store already has the folder.
    /// Unknown store still does not block the click on a disk walk.
    /// </summary>
    public static bool ShouldScanMappedDiskOnClickPath(bool storeHasFolder) => false;

    /// <summary>AT-LDS1-2: known-empty listing-cache is a store hit (paint empty, no GetEntities).</summary>
    public static bool StoreKnowsListing(bool listingCachePresent, bool metaKnown) =>
        listingCachePresent || metaKnown;

    /// <summary>AT-LDS1-5: paint displays stored chrome; do not recalc when the store has the field.</summary>
    public static bool ShouldRecalcStoredChromeOnPaint(bool storeHasField) =>
        FolderTreeStoredChrome.ShouldRecalcOnPaint(storeHasField);

    /// <summary>AT-LDS1-5: click does not re-probe disk when the store has the row.</summary>
    public static bool ShouldProbeDiskForStoredChromeOnClick(bool storeHasRow) =>
        FolderTreeStoredChrome.ShouldProbeDiskOnClick(storeHasRow);

    /// <summary>AT-LDS1-5: do not rehash on paint when the store already has the hash.</summary>
    public static bool ShouldRehashOnPaint(bool storeHasHash) =>
        FolderTreeStoredChrome.ShouldRehashOnPaint(storeHasHash);

    /// <summary>
    /// AT-LDS1-2: after a store listing paint, settle contents IsEmpty chrome.
    /// CloudView hides the ListBox while IsEmpty is true.
    /// </summary>
    public static bool MustSettleEmptyChromeAfterStorePaint => true;
}

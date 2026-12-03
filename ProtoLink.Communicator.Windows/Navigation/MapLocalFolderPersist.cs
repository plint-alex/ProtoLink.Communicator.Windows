namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// Pure guards for E6 map persist + first reconcile. Wizard create-then-map must not inherit
/// the open-folder “breadcrumb already under a mapping” refuse — that left empty Cloud folders
/// with LastOpen and no <c>cloud-sync-mappings.json</c> row (Gap #map-local-empty-cloud-no-mapping).
/// </summary>
public static class MapLocalFolderPersist
{
    /// <summary>
    /// Whether <c>AddMapping</c> should write CloudFolderId→local path and start sync.
    /// </summary>
    /// <param name="ignoreNavigationAncestorGuard">
    /// True for local-first wizard: current Cloud BreadcrumbPath is unrelated to the new folder
    /// (Notes nudge / Add-local while browsing a mapped tree). False for open-folder Map.
    /// </param>
    public static bool ShouldPersistMapping(
        string? localPath,
        bool directoryExists,
        Guid cloudFolderId,
        IReadOnlyCollection<Guid> alreadyMappedCloudFolderIds,
        IEnumerable<Guid>? navigationBreadcrumbIds,
        bool ignoreNavigationAncestorGuard)
    {
        if (string.IsNullOrWhiteSpace(localPath) || !directoryExists)
            return false;
        if (cloudFolderId == Guid.Empty)
            return false;
        if (alreadyMappedCloudFolderIds != null && alreadyMappedCloudFolderIds.Contains(cloudFolderId))
            return false;
        if (!ignoreNavigationAncestorGuard
            && navigationBreadcrumbIds != null
            && alreadyMappedCloudFolderIds != null
            && navigationBreadcrumbIds.Any(id => alreadyMappedCloudFolderIds.Contains(id)))
            return false;
        return true;
    }

    /// <summary>
    /// Empty Cloud folder + non-empty local tree → first reconcile must take the upload path
    /// (never silent empty forever).
    /// </summary>
    public static bool ShouldStartUploadReconcile(int remoteChildCount, int localTopLevelEntryCount) =>
        remoteChildCount <= 0 && localTopLevelEntryCount > 0;
}

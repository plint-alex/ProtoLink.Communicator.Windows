namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// Pure helpers for QSL1 Add-local + E6 Map discoverability (AT-QSL1 / AT-MAP-1/5).
/// </summary>
public static class MapLocalFolderCta
{
    /// <summary>
    /// QSL1: Add local folder (local-only root) — unsigned OK; hide only on Shared browse-only.
    /// </summary>
    public static bool ShouldShowAddLocal(bool showSharedBrowseOnlyHint) =>
        !showSharedBrowseOnlyHint;

    /// <summary>
    /// E6 Map hub CTA: Hub / writable folder / inside an already-mapped tree.
    /// Shared browse-only stays hidden (AT-MAP-5). Auth required.
    /// </summary>
    public static bool ShouldShow(
        bool isAuthenticated,
        bool showSharedBrowseOnlyHint,
        bool isCloudHubListing,
        bool canMutateListedFolder,
        bool isInsideMappedTree) =>
        isAuthenticated
        && !showSharedBrowseOnlyHint
        && (isCloudHubListing || canMutateListedFolder || isInsideMappedTree);

    /// <summary>Legacy alias — E6 Map CTA (not QSL1 Add).</summary>
    public static bool ShouldShowMap(
        bool isAuthenticated,
        bool showSharedBrowseOnlyHint,
        bool isCloudHubListing,
        bool canMutateListedFolder,
        bool isInsideMappedTree) =>
        ShouldShow(
            isAuthenticated,
            showSharedBrowseOnlyHint,
            isCloudHubListing,
            canMutateListedFolder,
            isInsideMappedTree);
}

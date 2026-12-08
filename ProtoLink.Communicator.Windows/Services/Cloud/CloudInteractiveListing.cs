using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services.Sync;

namespace ProtoLink.Communicator.Windows.Services;

/// <summary>
/// Interactive Cloud folder listing policy: first-page paint must stay under the Cloud UI
/// HttpClient timeout even for bloated MyNotesFolder (~380 children). Values-heavy
/// <c>GetEntities</c> Take=200 can run ~15s alone / ~57s under cold-start contention and soft-fail
/// the whole list; values-light + smaller Take + deferred hydrate keeps structure Ready first.
/// </summary>
public static class CloudInteractiveListing
{
    /// <summary>
    /// Prefer StringValues name when present; else alternate (sync-meta leaf / mapping
    /// <c>CloudFolderName</c> / already-hydrated UI); else for folders a short non-guid
    /// placeholder (CSF1 — never lasting <c>folder-{id}</c> in Cloud UI). Files still use
    /// <c>file-{id}</c> from <see cref="CloudApiService.GetDisplayName"/>.
    /// </summary>
    public static string ResolveRowName(
        GetEntitiesResult entity,
        Func<Guid, string?>? syncMetaLeafNameByRemoteId = null)
    {
        var fromValues = CloudApiService.GetDisplayName(entity);
        if (!IsSyntheticCloudDisplayName(entity, fromValues))
            return fromValues;

        var fromMeta = syncMetaLeafNameByRemoteId?.Invoke(entity.Id);
        if (!string.IsNullOrWhiteSpace(fromMeta))
            return fromMeta.Trim();

        // CSF1: Cloud chrome must not lasting-paint folder-{guid}. Sync still uses GetDisplayName.
        if (CloudEntityClassify.IsFolder(entity.TypeEntityId, entity.Code)
            && !CloudEntityClassify.IsCloudRootCode(entity.Code))
            return UnresolvedFolderUiPlaceholder(entity.Id);

        return fromValues;
    }

    /// <summary>
    /// Short non-guid UI stand-in when Name/Code/sync-meta are missing (CSF1).
    /// Same 8-hex leaf Soft Ready uses when RelativePath is empty.
    /// </summary>
    public static string UnresolvedFolderUiPlaceholder(Guid folderId) =>
        folderId == Guid.Empty ? "Folder" : folderId.ToString("N")[..8];

    /// <summary>
    /// True for Values-less <c>folder-{id:N}</c> or bare Guid-as-name matching
    /// <paramref name="folderId"/> — never lasting in Cloud chrome (CSF1).
    /// </summary>
    public static bool IsSyntheticFolderUiLabel(Guid folderId, string? name)
    {
        if (folderId == Guid.Empty || string.IsNullOrWhiteSpace(name))
            return false;
        var t = name.Trim();
        if (string.Equals(t, $"folder-{folderId:N}", StringComparison.OrdinalIgnoreCase))
            return true;
        return Guid.TryParse(t, out var parsed) && parsed == folderId;
    }

    /// <summary>
    /// Path-strip / header / crumb sanitizer: keep human names; replace synthetic folder
    /// labels with <see cref="UnresolvedFolderUiPlaceholder"/>.
    /// </summary>
    public static string SanitizeFolderUiName(Guid folderId, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return UnresolvedFolderUiPlaceholder(folderId);
        var t = name.Trim();
        return IsSyntheticFolderUiLabel(folderId, t)
            ? UnresolvedFolderUiPlaceholder(folderId)
            : t;
    }

    /// <summary>
    /// True when <paramref name="name"/> is the CSF1 short placeholder (not a lasting human Name).
    /// Hydrate must not push this into the Folders tree as a “human” name.
    /// </summary>
    public static bool IsUnresolvedFolderPlaceholder(Guid folderId, string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && string.Equals(
            name.Trim(),
            UnresolvedFolderUiPlaceholder(folderId),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Values-light alternate name: sync-meta leaf, then mapping <c>CloudFolderName</c>,
    /// then a non-synthetic UI name already known (listing hydrate). Used by tree + listing
    /// so Folders tree never sticks on <c>folder-{id}</c> when map/Api Name is known.
    /// </summary>
    public static string? ResolveAlternateFolderName(
        Guid remoteId,
        string? syncMetaLeafName,
        string? mappingCloudFolderName,
        string? knownUiName = null)
    {
        if (!string.IsNullOrWhiteSpace(syncMetaLeafName))
            return syncMetaLeafName.Trim();
        if (!string.IsNullOrWhiteSpace(mappingCloudFolderName))
            return mappingCloudFolderName.Trim();
        if (!string.IsNullOrWhiteSpace(knownUiName)
            && !IsSyntheticFolderUiLabel(remoteId, knownUiName)
            && !IsUnresolvedFolderPlaceholder(remoteId, knownUiName))
            return knownUiName.Trim();
        return null;
    }

    public static bool IsSyntheticCloudDisplayName(GetEntitiesResult entity, string displayName)
    {
        if (CloudApiService.IsSyntheticCloudFileDisplayName(entity, displayName))
            return true;
        return CloudApiService.IsSyntheticCloudFolderDisplayName(entity, displayName);
    }

    /// <summary>
    /// Count only CloudFolder/CloudRoot — junk CloudFiles must not win SameNamed heal.
    /// Live FAIL: twin 0bc549dd ~132 files beat folder-rich 898c1453 when raw .Count was used.
    /// </summary>
    public static int FolderChildCount(IEnumerable<GetEntitiesResult> children) =>
        children.Count(e => CloudEntityClassify.IsFolder(e.TypeEntityId, e.Code));

    /// <summary>CloudFile children only — used with <see cref="HealRichnessScore"/>.</summary>
    public static int FileChildCount(IEnumerable<GetEntitiesResult> children) =>
        children.Count(e => CloudEntityClassify.IsFile(e.TypeEntityId, e.Code));

    /// <summary>
    /// SameNamed heal score: folders×10 − files so near-clone junk twin
    /// (29 folders + 86 dumps) loses to owner canonical 898c1453 (28+25).
    /// </summary>
    public static int HealRichnessScore(int folderCount, int fileCount)
    {
        var folders = Math.Max(0, folderCount);
        var files = Math.Max(0, fileCount);
        return folders * 10 - files;
    }

    /// <summary>Leaf segment of a sync RelativePath without lowercasing (UI label).</summary>
    public static string LeafName(string relativePath)
    {
        var n = relativePath.Replace('\\', '/').Trim('/');
        if (n.Length == 0) return "";
        var i = n.LastIndexOf('/');
        return i < 0 ? n : n[(i + 1)..];
    }

    /// <summary>
    /// True when the same non-empty id appears more than once (Soft Ready / MergeListing crash class).
    /// </summary>
    public static bool HasDuplicateIds(IEnumerable<Guid> ids)
    {
        var seen = new HashSet<Guid>();
        foreach (var id in ids)
        {
            if (id == Guid.Empty) continue;
            if (!seen.Add(id))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Keep first occurrence of each id (MergeListing must not Insert past Count on duplicate Soft Ready).
    /// </summary>
    public static List<T> DedupeByIdKeepOrder<T>(IEnumerable<T> items, Func<T, Guid> idOf)
    {
        var seen = new HashSet<Guid>();
        var list = new List<T>();
        foreach (var item in items)
        {
            var id = idOf(item);
            if (id != Guid.Empty && !seen.Add(id))
                continue;
            list.Add(item);
        }

        return list;
    }

    /// <summary>
    /// Soft Ready rows from sync-meta children of <paramref name="folderRemoteId"/> (mapped Notes).
    /// Empty when mappings/meta are absent — caller still needs GetEntities for unmapped folders.
    /// Refuses paint when sibling RemoteIds collide (Notes map Soft Ready crash tip 1.1.26).
    /// </summary>
    public static IReadOnlyList<(Guid Id, string Name, bool IsFolder, DateTime UpdateTime)> BuildSoftReadyRows(
        Guid folderRemoteId,
        IEnumerable<SyncItemMeta> children,
        int maxRows)
    {
        if (folderRemoteId == Guid.Empty || maxRows < 1)
            return Array.Empty<(Guid, string, bool, DateTime)>();

        var matched = children
            .Where(c => c.ParentRemoteId == folderRemoteId && c.RemoteId != Guid.Empty)
            .ToList();
        if (HasDuplicateIds(matched.Select(c => c.RemoteId)))
            return Array.Empty<(Guid, string, bool, DateTime)>();

        return matched
            .Select(c => (
                c.RemoteId,
                string.IsNullOrWhiteSpace(c.RelativePath) ? c.RemoteId.ToString("N")[..8] : LeafName(c.RelativePath),
                c.IsFolder,
                c.RemoteUpdateTime ?? DateTime.MinValue))
            .OrderByDescending(x => x.Item3)
            .ThenByDescending(x => x.Item4)
            .ThenBy(x => x.Item2, StringComparer.OrdinalIgnoreCase)
            .Take(maxRows)
            .ToList();
    }

    /// <summary>
    /// Android <c>preferApiOrSoftReady</c>: Api kids always win; Soft Ready paints when Api is empty
    /// (timeout race / sick GetEntities returning []). Catch-path Soft Ready alone is not enough.
    /// </summary>
    public static IReadOnlyList<T> PreferApiOrSoftReady<T>(
        IReadOnlyList<T>? apiRows,
        IReadOnlyList<T>? softReadyRows)
    {
        if (apiRows is { Count: > 0 })
            return apiRows;
        return softReadyRows is { Count: > 0 }
            ? softReadyRows
            : Array.Empty<T>();
    }

    /// <summary>
    /// Soft Ready after a successful GetEntities must use the <em>raw</em> Api count, not the
    /// post-tombstone count. When Api still echoes deleted ids and session tombstones empty the
    /// list, Soft Ready/mappings must not repaint those rows (Win Cloud delete no-op on 1.0.118+).
    /// </summary>
    public static bool ShouldSoftReadyAfterApiListing(int rawApiCount) => rawApiCount == 0;

    /// <summary>
    /// IncludeValues hydrate must not blank Soft Ready / values-light Ready when the values
    /// page returns [] (Android <c>mergeHydrateById</c> empty→keep light).
    /// </summary>
    public static bool ShouldKeepListingOverEmptyHydrate(int paintedCount, int hydrateCount) =>
        paintedCount > 0 && hydrateCount == 0;

    /// <summary>
    /// CloudRoot for mapping Soft Ready: known set, My Cloud id, or legacy Code=CloudRoot.
    /// Known-only missed LastOpen Soft Ready when kind-parent discover timed out under AutoPush.
    /// </summary>
    public static bool IsCloudRootForMappingSoftReady(
        Guid folderRemoteId,
        IReadOnlySet<Guid>? knownCloudRootIds,
        Guid myCloudRootId = default,
        string? folderCode = null)
    {
        if (folderRemoteId == Guid.Empty) return false;
        if (myCloudRootId != Guid.Empty && myCloudRootId == folderRemoteId)
            return true;
        if (CloudEntityClassify.IsCloudRootCode(folderCode))
            return true;
        return knownCloudRootIds != null && knownCloudRootIds.Contains(folderRemoteId);
    }

    /// <summary>
    /// Soft Ready when sync-meta is empty/quarantined under a CloudRoot: paint mapped folders
    /// so CloudRoot Soft Ready is not sticky-empty while Api kids exist (WIN_CLOUD_SOFTREADY_EMPTY_LISTING).
    /// </summary>
    public static IReadOnlyList<(Guid Id, string Name, bool IsFolder, DateTime UpdateTime)> BuildSoftReadyRowsFromMappings(
        Guid folderRemoteId,
        IEnumerable<(Guid CloudFolderId, string CloudFolderName)> mappings,
        IReadOnlySet<Guid>? knownCloudRootIds,
        int maxRows,
        Guid myCloudRootId = default,
        string? folderCode = null)
    {
        if (folderRemoteId == Guid.Empty || maxRows < 1 || mappings == null)
            return Array.Empty<(Guid, string, bool, DateTime)>();

        if (!IsCloudRootForMappingSoftReady(folderRemoteId, knownCloudRootIds, myCloudRootId, folderCode))
            return Array.Empty<(Guid, string, bool, DateTime)>();

        return mappings
            .Where(m => m.CloudFolderId != Guid.Empty && m.CloudFolderId != folderRemoteId)
            .Select(m => (
                m.CloudFolderId,
                string.IsNullOrWhiteSpace(m.CloudFolderName)
                    ? UnresolvedFolderUiPlaceholder(m.CloudFolderId)
                    : SanitizeFolderUiName(m.CloudFolderId, m.CloudFolderName),
                true,
                DateTime.MinValue))
            .OrderBy(x => x.Item2, StringComparer.OrdinalIgnoreCase)
            .Take(maxRows)
            .ToList();
    }
}

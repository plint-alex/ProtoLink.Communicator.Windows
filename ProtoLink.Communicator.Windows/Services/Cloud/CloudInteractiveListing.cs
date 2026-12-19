using System.IO;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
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

    /// <summary>CML1 presence: on disk only / on cloud only / both sides.</summary>
    public enum CloudPresenceKind
    {
        Unknown = 0,
        LocalOnly = 1,
        CloudOnly = 2,
        Both = 3
    }

    /// <summary>
    /// FPI1 Folders-tree human chrome (distinct from CML1 browse short labels).
    /// Local / Cloud / Mapped / Mapped-but-not-synced.
    /// </summary>
    public enum FolderTreeChromeKind
    {
        Unknown = 0,
        Local = 1,
        Cloud = 2,
        Mapped = 3,
        MappedNotSynced = 4
    }

    /// <summary>Immediate local-disk child under a mapped folder (CML1).</summary>
    public readonly record struct LocalDiskChild(string LeafName, bool IsFolder, DateTime LastWriteUtc);

    /// <summary>One union row after matching cloud kids ∪ local disk kids by leaf name.</summary>
    public readonly record struct MappedUnionMatch<T>(
        string LeafName,
        bool IsFolder,
        CloudPresenceKind Presence,
        T? CloudRow,
        LocalDiskChild? Local);

    public static string PresenceLabel(CloudPresenceKind presence) => presence switch
    {
        CloudPresenceKind.LocalOnly => "Local only",
        CloudPresenceKind.CloudOnly => "Cloud only",
        CloudPresenceKind.Both => "On disk + cloud",
        _ => ""
    };

    /// <summary>Compact presence cue (distinct from CMS1 ✓/⌫/!/⟳).</summary>
    public static string PresenceGlyph(CloudPresenceKind presence) => presence switch
    {
        CloudPresenceKind.LocalOnly => "⌂",
        CloudPresenceKind.CloudOnly => "☁",
        CloudPresenceKind.Both => "⇄",
        _ => ""
    };

    /// <summary>
    /// FPI1/FTM1: map CML1 presence + under-SyncMapping into Folders-tree chrome.
    /// Unmapped LocalOnly → Local; unmapped CloudOnly → Cloud; under map Both → Mapped;
    /// under map LocalOnly/CloudOnly → MappedNotSynced.
    /// FTM1: under map Unknown → Unknown (gray) — never premature Mapped green.
    /// SNL1: under map never returns Local (LocalOnly → MappedNotSynced).
    /// </summary>
    public static FolderTreeChromeKind ResolveFolderTreeChrome(
        CloudPresenceKind presence,
        bool underSyncMap)
    {
        if (underSyncMap)
        {
            return presence switch
            {
                CloudPresenceKind.Both => FolderTreeChromeKind.Mapped,
                CloudPresenceKind.LocalOnly or CloudPresenceKind.CloudOnly =>
                    FolderTreeChromeKind.MappedNotSynced,
                _ => FolderTreeChromeKind.Unknown
            };
        }

        return presence switch
        {
            CloudPresenceKind.LocalOnly => FolderTreeChromeKind.Local,
            CloudPresenceKind.CloudOnly => FolderTreeChromeKind.Cloud,
            CloudPresenceKind.Both => FolderTreeChromeKind.Mapped,
            _ => FolderTreeChromeKind.Unknown
        };
    }

    /// <summary>
    /// UAM1: LocalOnly under a SyncMapping / mapped subtree = must sync (upload debt).
    /// Distinct from FPI1 MappedNotSynced chrome (which also covers CloudOnly download pending).
    /// </summary>
    public static bool NeedsSyncAttention(CloudPresenceKind presence, bool underSyncMap) =>
        underSyncMap && presence == CloudPresenceKind.LocalOnly;

    /// <summary>
    /// LNA1 / AT-UAM1-8: resolved Local (yellow) chrome must never show UAM1 bang — even when
    /// debtIds / rollup / provisional races would otherwise set attention. Bang remains only for
    /// LocalOnly-under-map (MappedNotSynced debt) per CLOSED UAM1.
    /// </summary>
    public static bool ShowSyncAttentionForResolvedChrome(
        FolderTreeChromeKind chrome,
        bool attentionAfterRollup) =>
        attentionAfterRollup && chrome != FolderTreeChromeKind.Local;

    /// <summary>UAM1 trailing attention glyph (tree + contents).</summary>
    public const string SyncAttentionGlyph = "!";

    /// <summary>UAM1 AutomationName / contentDescription.</summary>
    public const string SyncAttentionAutomationName = "Needs sync";

    /// <summary>UAM1 tooltip / a11y long form.</summary>
    public const string SyncAttentionToolTip =
        "Not synced — on disk, missing from cloud";

    /// <summary>
    /// UAM1: true when any local-disk <em>file</em> has no cloud leaf match (LocalOnly file debt).
    /// Folders ignored — SNL1/FPI1 chrome covers folder kids. NFR-SYNC-1 soft empty → false.
    /// </summary>
    public static bool HasLocalOnlyFileDebt(
        IReadOnlyList<LocalDiskChild> localChildren,
        IEnumerable<string>? cloudLeafNames)
    {
        if (localChildren == null || localChildren.Count == 0)
            return false;

        var cloud = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (cloudLeafNames != null)
        {
            foreach (var name in cloudLeafNames)
            {
                var leaf = (name ?? "").Trim();
                if (leaf.Length > 0)
                    cloud.Add(leaf);
            }
        }

        foreach (var local in localChildren)
        {
            if (local.IsFolder) continue;
            if (string.IsNullOrWhiteSpace(local.LeafName)) continue;
            if (!cloud.Contains(local.LeafName))
                return true;
        }

        return false;
    }

    /// <summary>
    /// UAM1: bottom-up OR of self attention (incl. file-debt) onto ancestors (immediate kids = depth+1).
    /// </summary>
    public static bool[] ApplySyncAttentionRollup(
        IReadOnlyList<int> depths,
        IReadOnlyList<bool> selfAttention)
    {
        ArgumentNullException.ThrowIfNull(depths);
        ArgumentNullException.ThrowIfNull(selfAttention);
        if (depths.Count != selfAttention.Count)
            throw new ArgumentException("depths and selfAttention length mismatch.");

        var result = new bool[selfAttention.Count];
        for (var i = 0; i < selfAttention.Count; i++)
            result[i] = selfAttention[i];

        for (var i = result.Length - 1; i >= 0; i--)
        {
            if (result[i]) continue;
            var d = depths[i];
            for (var j = i + 1; j < result.Length; j++)
            {
                if (depths[j] <= d)
                    break;
                if (depths[j] == d + 1 && result[j])
                {
                    result[i] = true;
                    break;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// UAM1: walk cached (possibly collapsed) kids — true when any descendant has self attention.
    /// Visible DFS rollup alone misses debt under collapsed Mapped ancestors (AT-UAM1-4).
    /// </summary>
    public static bool HasCachedDescendantSyncAttention(
        Guid rootId,
        Func<Guid, IEnumerable<Guid>?> childrenOf,
        Func<Guid, bool> nodeHasSelfAttention,
        int maxNodes = 4096)
    {
        ArgumentNullException.ThrowIfNull(childrenOf);
        ArgumentNullException.ThrowIfNull(nodeHasSelfAttention);
        if (rootId == Guid.Empty || maxNodes <= 0)
            return false;

        var stack = new Stack<Guid>();
        var direct = childrenOf(rootId);
        if (direct != null)
        {
            foreach (var kid in direct)
            {
                if (kid != Guid.Empty)
                    stack.Push(kid);
            }
        }

        var seen = 0;
        while (stack.Count > 0 && seen < maxNodes)
        {
            seen++;
            var id = stack.Pop();
            if (nodeHasSelfAttention(id))
                return true;
            var nested = childrenOf(id);
            if (nested == null) continue;
            foreach (var kid in nested)
            {
                if (kid != Guid.Empty)
                    stack.Push(kid);
            }
        }

        return false;
    }

    /// <summary>
    /// FSC1: walk cached (possibly collapsed) kids — true when any descendant base chrome
    /// would roll a Mapped parent to MappedNotSynced (Local / MappedNotSynced / Cloud).
    /// Visible DFS <see cref="ApplyFolderTreeChromeRollup"/> alone misses collapsed debt
    /// (AT-FSC1-1/3): expand must not be the first time the parent turns red.
    /// </summary>
    public static bool HasCachedDescendantNotSyncedChrome(
        Guid rootId,
        Func<Guid, IEnumerable<Guid>?> childrenOf,
        Func<Guid, FolderTreeChromeKind> nodeBaseChrome,
        int maxNodes = 4096)
    {
        ArgumentNullException.ThrowIfNull(childrenOf);
        ArgumentNullException.ThrowIfNull(nodeBaseChrome);
        if (rootId == Guid.Empty || maxNodes <= 0)
            return false;

        var stack = new Stack<Guid>();
        var direct = childrenOf(rootId);
        if (direct != null)
        {
            foreach (var kid in direct)
            {
                if (kid != Guid.Empty)
                    stack.Push(kid);
            }
        }

        var seen = 0;
        while (stack.Count > 0 && seen < maxNodes)
        {
            seen++;
            var id = stack.Pop();
            var chrome = nodeBaseChrome(id);
            if (chrome is FolderTreeChromeKind.Local
                or FolderTreeChromeKind.MappedNotSynced
                or FolderTreeChromeKind.Cloud)
                return true;
            var nested = childrenOf(id);
            if (nested == null) continue;
            foreach (var kid in nested)
            {
                if (kid != Guid.Empty)
                    stack.Push(kid);
            }
        }

        return false;
    }

    /// <summary>
    /// FSC1 + MQI1: after visible rollup, Mapped parents still fold collapsed cache chrome.
    /// Unknown descendants demote to Unknown (gray); debt demotes to MappedNotSynced.
    /// Non-Mapped kinds unchanged.
    /// </summary>
    public static FolderTreeChromeKind ApplyCachedChromeRollupIfMapped(
        FolderTreeChromeKind visibleRolled,
        Guid rowId,
        Func<Guid, IEnumerable<Guid>?> childrenOf,
        Func<Guid, FolderTreeChromeKind> nodeBaseChrome)
    {
        if (visibleRolled != FolderTreeChromeKind.Mapped)
            return visibleRolled;
        if (HasCachedDescendantUnknownChrome(rowId, childrenOf, nodeBaseChrome))
            return FolderTreeChromeKind.Unknown;
        if (HasCachedDescendantNotSyncedChrome(rowId, childrenOf, nodeBaseChrome))
            return FolderTreeChromeKind.MappedNotSynced;
        return visibleRolled;
    }

    /// <summary>
    /// MQI1: walk cached (possibly collapsed) kids — true when any descendant base chrome is Unknown.
    /// </summary>
    public static bool HasCachedDescendantUnknownChrome(
        Guid rootId,
        Func<Guid, IEnumerable<Guid>?> childrenOf,
        Func<Guid, FolderTreeChromeKind> nodeBaseChrome,
        int maxNodes = 4096)
    {
        ArgumentNullException.ThrowIfNull(childrenOf);
        ArgumentNullException.ThrowIfNull(nodeBaseChrome);
        if (rootId == Guid.Empty || maxNodes <= 0)
            return false;

        var stack = new Stack<Guid>();
        var direct = childrenOf(rootId);
        if (direct != null)
        {
            foreach (var kid in direct)
            {
                if (kid != Guid.Empty)
                    stack.Push(kid);
            }
        }

        var seen = 0;
        while (stack.Count > 0 && seen < maxNodes)
        {
            seen++;
            var id = stack.Pop();
            var chrome = nodeBaseChrome(id);
            if (chrome == FolderTreeChromeKind.Unknown)
                return true;
            var nested = childrenOf(id);
            if (nested == null) continue;
            foreach (var kid in nested)
            {
                if (kid != Guid.Empty)
                    stack.Push(kid);
            }
        }

        return false;
    }

    /// <summary>
    /// SNL1 + MQI1: Mapped parent with Unknown kids paints Unknown (gray Incomplete);
    /// else any not-synced child (Local / MappedNotSynced / Cloud) paints MappedNotSynced.
    /// Other parent kinds unchanged (QSL1 Local stays Local).
    /// </summary>
    public static FolderTreeChromeKind RollupFolderTreeChrome(
        FolderTreeChromeKind parent,
        IEnumerable<FolderTreeChromeKind> children)
    {
        if (parent != FolderTreeChromeKind.Mapped)
            return parent;
        if (children == null)
            return parent;

        var hasUnknown = false;
        var hasDebt = false;
        foreach (var child in children)
        {
            if (child == FolderTreeChromeKind.Unknown)
                hasUnknown = true;
            else if (child is FolderTreeChromeKind.Local
                or FolderTreeChromeKind.MappedNotSynced
                or FolderTreeChromeKind.Cloud)
                hasDebt = true;

            if (hasUnknown && hasDebt)
                break;
        }

        if (hasUnknown)
            return FolderTreeChromeKind.Unknown;
        if (hasDebt)
            return FolderTreeChromeKind.MappedNotSynced;
        return parent;
    }

    /// <summary>
    /// SNL1: DFS-visible rows inherit UnderSyncMap from the nearest ancestor (depth−1).
    /// Soft Ready / stamp leaks that miss nested map kids still never paint Local under Mapped.
    /// </summary>
    public static bool[] PropagateUnderSyncMapByDepth(
        IReadOnlyList<int> depths,
        IReadOnlyList<bool> stampedUnderMap)
    {
        ArgumentNullException.ThrowIfNull(depths);
        ArgumentNullException.ThrowIfNull(stampedUnderMap);
        if (depths.Count != stampedUnderMap.Count)
            throw new ArgumentException("depths and stampedUnderMap length mismatch.");

        var result = new bool[depths.Count];
        if (depths.Count == 0)
            return result;

        var maxDepth = 0;
        for (var i = 0; i < depths.Count; i++)
            if (depths[i] > maxDepth)
                maxDepth = depths[i];
        var underAtDepth = new bool[maxDepth + 1];

        for (var i = 0; i < depths.Count; i++)
        {
            var d = depths[i];
            if (d < 0)
                d = 0;
            if (d > maxDepth)
                d = maxDepth;
            var inherited = d > 0 && underAtDepth[d - 1];
            result[i] = stampedUnderMap[i] || inherited;
            underAtDepth[d] = result[i];
        }

        return result;
    }

    /// <summary>
    /// SNL1: bottom-up rollup on a DFS-visible flat tree (immediate kids = depth+1).
    /// </summary>
    public static FolderTreeChromeKind[] ApplyFolderTreeChromeRollup(
        IReadOnlyList<int> depths,
        IReadOnlyList<FolderTreeChromeKind> baseChrome)
    {
        ArgumentNullException.ThrowIfNull(depths);
        ArgumentNullException.ThrowIfNull(baseChrome);
        if (depths.Count != baseChrome.Count)
            throw new ArgumentException("depths and baseChrome length mismatch.");

        var result = new FolderTreeChromeKind[baseChrome.Count];
        for (var i = 0; i < baseChrome.Count; i++)
            result[i] = baseChrome[i];

        for (var i = result.Length - 1; i >= 0; i--)
        {
            var d = depths[i];
            var kids = new List<FolderTreeChromeKind>();
            for (var j = i + 1; j < result.Length; j++)
            {
                if (depths[j] <= d)
                    break;
                if (depths[j] == d + 1)
                    kids.Add(result[j]);
            }

            result[i] = RollupFolderTreeChrome(result[i], kids);
        }

        return result;
    }

    public static string FolderTreeChromeGlyph(FolderTreeChromeKind chrome) => chrome switch
    {
        FolderTreeChromeKind.Local => "⌂",
        FolderTreeChromeKind.Cloud => "☁",
        FolderTreeChromeKind.Mapped => "⇄",
        FolderTreeChromeKind.MappedNotSynced => "⇅",
        _ => ""
    };

    public static string FolderTreeChromeLabel(FolderTreeChromeKind chrome) => chrome switch
    {
        FolderTreeChromeKind.Local => "Local",
        FolderTreeChromeKind.Cloud => "Cloud",
        FolderTreeChromeKind.Mapped => "Mapped",
        FolderTreeChromeKind.MappedNotSynced => "Mapped · not synced",
        _ => ""
    };

    /// <summary>
    /// RSC1 content-type for Folders-tree leading glyph (shape). Maps QS1 pane Decide:
    /// NotesOnly→Note, Both→NoteMixed, HideNotes→Plain.
    /// </summary>
    public enum FolderContentKind
    {
        Plain = 0,
        Note = 1,
        NoteMixed = 2
    }

    /// <summary>RSC1 / RSI1 plain folder silhouette (non-note / missing path soft default).</summary>
    public const string FolderTreePlainGlyph = "📁";

    /// <summary>RSC1 note-only content glyph.</summary>
    public const string FolderTreeNoteGlyph = "📄";

    /// <summary>RSC1 note + sibling files content glyph.</summary>
    public const string FolderTreeNoteMixedGlyph = "📑";

    /// <summary>FTC1/RSC1/CCB1 paint tokens (ARGB). Cloud = locked blue #1E88E5 (both chrome).</summary>
    public const uint FolderTreeStatusLocalArgb = 0xFFF0C000;
    public const uint FolderTreeStatusCloudArgb = 0xFF1E88E5;
    /// <summary>CCB1: Cloud blue; aliases kept for Soft Ready RSC1 call sites.</summary>
    public const uint FolderTreeStatusCloudDarkArgb = FolderTreeStatusCloudArgb;
    public const uint FolderTreeStatusCloudLightArgb = FolderTreeStatusCloudArgb;
    public const uint FolderTreeStatusMappedArgb = 0xFF43A047;
    public const uint FolderTreeStatusMappedNotSyncedArgb = 0xFFE53935;
    public const uint FolderTreeStatusUnknownArgb = 0xFF8E8E8E;

    /// <summary>
    /// RSC1/CCB1: map FPI1 chrome → status ARGB. Cloud is blue #1E88E5 on light and dark tree.
    /// </summary>
    public static uint FolderTreeStatusArgb(FolderTreeChromeKind chrome, bool darkChrome) => chrome switch
    {
        FolderTreeChromeKind.Local => FolderTreeStatusLocalArgb,
        FolderTreeChromeKind.Cloud => FolderTreeStatusCloudArgb,
        FolderTreeChromeKind.Mapped => FolderTreeStatusMappedArgb,
        FolderTreeChromeKind.MappedNotSynced => FolderTreeStatusMappedNotSyncedArgb,
        _ => FolderTreeStatusUnknownArgb
    };

    /// <summary>RSC1: QS1 pane mode → lasting content kind (AT-RSC1-3).</summary>
    public static FolderContentKind FolderContentKindFromQuickStoreMode(
        QuickStoreNotesPaneMode mode) => mode switch
    {
        QuickStoreNotesPaneMode.NotesOnly => FolderContentKind.Note,
        QuickStoreNotesPaneMode.Both => FolderContentKind.NoteMixed,
        _ => FolderContentKind.Plain
    };

    /// <summary>RSC1 content glyph for the one leading slot (no FPI1 status marks).</summary>
    public static string FolderTreeContentGlyph(FolderContentKind content) => content switch
    {
        FolderContentKind.Note => FolderTreeNoteGlyph,
        FolderContentKind.NoteMixed => FolderTreeNoteMixedGlyph,
        _ => FolderTreePlainGlyph
    };

    /// <summary>
    /// RSC1: text-style content glyph so platform Foreground/tint applies (color-emoji fonts
    /// would ignore brush). Never appends FPI1 marks ⌂☁⇄⇅.
    /// </summary>
    public static string FolderTreeContentGlyphTintable(FolderContentKind content)
    {
        var raw = FolderTreeContentGlyph(content);
        return raw.Replace("📁", "📁\uFE0E", StringComparison.Ordinal)
            .Replace("📄", "📄\uFE0E", StringComparison.Ordinal)
            .Replace("📑", "📑\uFE0E", StringComparison.Ordinal);
    }

    public static string FolderContentLabel(FolderContentKind content) => content switch
    {
        FolderContentKind.Note => "Note",
        FolderContentKind.NoteMixed => "Note + files",
        _ => "Folder"
    };

    /// <summary>RSC1 accessible name: content kind + FPI1 status when known (AT-RSC1-6).</summary>
    public static string FolderTreeContentAutomationName(
        FolderContentKind content,
        FolderTreeChromeKind chrome)
    {
        var contentLabel = FolderContentLabel(content);
        var status = FolderTreeChromeLabel(chrome);
        return string.IsNullOrEmpty(status) ? contentLabel : $"{contentLabel} · {status}";
    }

    /// <summary>
    /// RSI1 residual: content glyphs must never include lasting status marks for any chrome kind.
    /// </summary>
    public static string FolderTreePlainGlyphFor(FolderTreeChromeKind chrome)
    {
        _ = chrome;
        return FolderTreePlainGlyph;
    }

    /// <summary>
    /// FPI2: coalesce Folders-tree presence stamps. True local-browse (QSL1) always LocalOnly;
    /// Soft Ready / listing must never overwrite LocalOnly → CloudOnly.
    /// </summary>
    public static CloudPresenceKind CoalesceFolderTreePresence(
        CloudPresenceKind existing,
        CloudPresenceKind incoming,
        bool isLocalBrowseId)
    {
        if (isLocalBrowseId)
            return CloudPresenceKind.LocalOnly;
        if (incoming == CloudPresenceKind.Unknown)
            return existing == CloudPresenceKind.Unknown ? CloudPresenceKind.Unknown : existing;
        if (existing == CloudPresenceKind.LocalOnly
            && incoming == CloudPresenceKind.CloudOnly)
            return CloudPresenceKind.LocalOnly;
        return incoming;
    }

    /// <summary>FPI2 Info popup Presence fact — FPI1 chrome vocabulary when known.</summary>
    public static string InfoPresenceLabel(CloudPresenceKind presence, bool underSyncMap)
    {
        var chrome = ResolveFolderTreeChrome(presence, underSyncMap);
        return FolderTreeChromeLabel(chrome);
    }

    /// <summary>
    /// Deterministic provisional UI Guid for a local-only child (relative path under the map).
    /// Marker bytes distinguish from Api Guids — must not be posted as CreateEntity.
    /// </summary>
    public static Guid ProvisionalLocalId(string relativePathUnderMap)
    {
        var norm = (relativePathUnderMap ?? "").Replace('\\', '/').Trim('/').ToLowerInvariant();
        var hash = System.Security.Cryptography.SHA1.HashData(
            System.Text.Encoding.UTF8.GetBytes("cml1:" + norm));
        var bytes = new byte[16];
        Buffer.BlockCopy(hash, 0, bytes, 0, 16);
        // Fixed CML1 marker in first two bytes (Guid Data1/Data2 endian-safe via ToByteArray round-trip).
        bytes[0] = 0xC1;
        bytes[1] = 0x01;
        return new Guid(bytes);
    }

    public static bool IsProvisionalLocalId(Guid id)
    {
        if (id == Guid.Empty) return false;
        var bytes = id.ToByteArray();
        return bytes[0] == 0xC1 && bytes[1] == 0x01;
    }

    /// <summary>
    /// NFR-SYNC-1: enumerate immediate children of a mapped local directory. Missing path /
    /// per-item IO soft-fail and continue — never throw to blank the whole listing.
    /// </summary>
    public static IReadOnlyList<LocalDiskChild> TryListLocalChildren(string? localDirectory)
    {
        if (string.IsNullOrWhiteSpace(localDirectory))
            return Array.Empty<LocalDiskChild>();

        var list = new List<LocalDiskChild>();
        try
        {
            if (!Directory.Exists(localDirectory))
                return Array.Empty<LocalDiskChild>();

            foreach (var dir in Directory.EnumerateDirectories(localDirectory))
            {
                try
                {
                    var name = Path.GetFileName(dir);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var write = Directory.GetLastWriteTimeUtc(dir);
                    list.Add(new LocalDiskChild(name, IsFolder: true, write));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine($"CML1 local dir soft-fail: {ex.Message}");
                }
            }

            foreach (var file in Directory.EnumerateFiles(localDirectory))
            {
                try
                {
                    var name = Path.GetFileName(file);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var write = File.GetLastWriteTimeUtc(file);
                    list.Add(new LocalDiskChild(name, IsFolder: false, write));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine($"CML1 local file soft-fail: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"CML1 list local soft-fail: {ex.Message}");
        }

        return list;
    }

    /// <summary>
    /// CML1: union cloud/graph children with local-disk children by leaf name (case-insensitive).
    /// Unmapped callers pass empty local → presence stays Unknown (E8 unchanged).
    /// </summary>
    public static IReadOnlyList<MappedUnionMatch<T>> MergeMappedLocalUnion<T>(
        IReadOnlyList<T> cloudRows,
        Func<T, string> nameOf,
        Func<T, bool> isFolderOf,
        IReadOnlyList<LocalDiskChild> localChildren)
    {
        cloudRows ??= Array.Empty<T>();
        localChildren ??= Array.Empty<LocalDiskChild>();
        if (cloudRows.Count == 0 && localChildren.Count == 0)
            return Array.Empty<MappedUnionMatch<T>>();

        var comparer = StringComparer.OrdinalIgnoreCase;
        var localByName = new Dictionary<string, LocalDiskChild>(comparer);
        foreach (var local in localChildren)
        {
            if (string.IsNullOrWhiteSpace(local.LeafName)) continue;
            // First wins on duplicate leaf names (same as Sync same-name helpers).
            if (!localByName.ContainsKey(local.LeafName))
                localByName[local.LeafName] = local;
        }

        var matchedLocal = new HashSet<string>(comparer);
        var result = new List<MappedUnionMatch<T>>();

        foreach (var cloud in cloudRows)
        {
            var leaf = (nameOf(cloud) ?? "").Trim();
            if (leaf.Length == 0) continue;
            var isFolder = isFolderOf(cloud);
            if (localByName.TryGetValue(leaf, out var local))
            {
                matchedLocal.Add(leaf);
                result.Add(new MappedUnionMatch<T>(leaf, isFolder, CloudPresenceKind.Both, cloud, local));
            }
            else
            {
                result.Add(new MappedUnionMatch<T>(
                    leaf, isFolder, CloudPresenceKind.CloudOnly, cloud, null));
            }
        }

        foreach (var kv in localByName)
        {
            if (matchedLocal.Contains(kv.Key)) continue;
            var local = kv.Value;
            result.Add(new MappedUnionMatch<T>(
                local.LeafName,
                local.IsFolder,
                CloudPresenceKind.LocalOnly,
                default,
                local));
        }

        // Soft Only Soft Ready live UT1 FIC1: mapped contents LastWrite-desc left disk-present
        // at_fic1_* below the ~24-row viewport (tester dump starts at_fnu1) while the Folders
        // tree stayed name-sorted. Folders-first + leaf name matches the tree and keeps
        // human fixtures in the first contents a11y page.
        return result
            .OrderByDescending(r => r.IsFolder)
            .ThenBy(r => r.LeafName, comparer)
            .ToList();
    }

    /// <summary>
    /// CTV1: one Folders-tree child after mapped local∪cloud folder merge (files ignored).
    /// </summary>
    public readonly record struct FolderTreeUnionRow(
        Guid Id,
        string Name,
        CloudPresenceKind Presence,
        string? LocalRelativePath);

    /// <summary>
    /// FTD1: one cloud folder kid per leaf name (OrdinalIgnoreCase). Prefer non-provisional
    /// Api Guid when provisional + Api share a leaf; first wins among same class.
    /// </summary>
    public static IReadOnlyList<(Guid Id, string Name)> DedupeCloudFolderKidsByLeafName(
        IReadOnlyList<(Guid Id, string Name)> cloudFolderKids)
    {
        cloudFolderKids ??= Array.Empty<(Guid, string)>();
        if (cloudFolderKids.Count <= 1)
            return cloudFolderKids;

        var comparer = StringComparer.OrdinalIgnoreCase;
        var byLeaf = new Dictionary<string, (Guid Id, string Name)>(comparer);
        foreach (var kid in cloudFolderKids)
        {
            var leaf = (kid.Name ?? "").Trim();
            if (leaf.Length == 0) continue;
            if (!byLeaf.TryGetValue(leaf, out var existing))
            {
                byLeaf[leaf] = (kid.Id, leaf);
                continue;
            }

            // Prefer Api Guid over provisional twin for the same leaf.
            if (IsProvisionalLocalId(existing.Id) && !IsProvisionalLocalId(kid.Id))
                byLeaf[leaf] = (kid.Id, leaf);
        }

        // Preserve first-seen leaf order from input.
        var result = new List<(Guid Id, string Name)>(byLeaf.Count);
        var emitted = new HashSet<string>(comparer);
        foreach (var kid in cloudFolderKids)
        {
            var leaf = (kid.Name ?? "").Trim();
            if (leaf.Length == 0 || !emitted.Add(leaf)) continue;
            result.Add(byLeaf[leaf]);
        }

        return result;
    }

    /// <summary>
    /// CTV1: union GetEntities folder kids with local-disk <em>folders</em> under a mapping.
    /// Local-only → provisional UI Guid by relative path (same CML1 marker). Unmapped callers
    /// must skip this helper (E8 / Unknown). File local kids are ignored (tree is folders-only).
    /// FTD1: cloud kids are leaf-name deduped (prefer Api over provisional) before union.
    /// </summary>
    public static IReadOnlyList<FolderTreeUnionRow> MergeMappedLocalFolderTreeKids(
        IReadOnlyList<(Guid Id, string Name)> cloudFolderKids,
        IReadOnlyList<LocalDiskChild> localChildren,
        string mapRelPrefix)
    {
        cloudFolderKids ??= Array.Empty<(Guid, string)>();
        localChildren ??= Array.Empty<LocalDiskChild>();
        var folderLocals = localChildren.Where(c => c.IsFolder).ToList();
        var dedupedCloud = DedupeCloudFolderKidsByLeafName(cloudFolderKids);
        if (dedupedCloud.Count == 0 && folderLocals.Count == 0)
            return Array.Empty<FolderTreeUnionRow>();

        var matches = MergeMappedLocalUnion(
            dedupedCloud,
            nameOf: r => r.Name,
            isFolderOf: _ => true,
            folderLocals);

        var result = new List<FolderTreeUnionRow>(matches.Count);
        foreach (var m in matches)
        {
            if (!m.IsFolder) continue;
            if (m.Presence == CloudPresenceKind.LocalOnly)
            {
                if (m.Local is not { } local) continue;
                var rel = string.IsNullOrEmpty(mapRelPrefix)
                    ? local.LeafName
                    : mapRelPrefix.Trim('/') + "/" + local.LeafName;
                result.Add(new FolderTreeUnionRow(
                    ProvisionalLocalId(rel),
                    local.LeafName,
                    CloudPresenceKind.LocalOnly,
                    rel));
                continue;
            }

            // Both / CloudOnly — CloudRow is the GetEntities folder kid (struct; default = LocalOnly).
            var cloud = m.CloudRow;
            if (cloud.Id == Guid.Empty) continue;
            result.Add(new FolderTreeUnionRow(
                cloud.Id,
                cloud.Name,
                m.Presence,
                LocalRelativePath: null));
        }

        return result;
    }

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
    /// FSC1 Soft Ready Soft Only: empty Soft Ready cloud inventory must not invent
    /// LocalOnly-under-map debt (empty ∪ local → MappedNotSynced red) over SyncMapping Mapped green.
    /// </summary>
    public static bool ShouldSoftReadyUnionLocalUnderMapKids(int softReadyCloudFolderKidCount) =>
        softReadyCloudFolderKidCount > 0;

    /// <summary>
    /// Soft Ready Soft Only FNE1/SMP1/FIC1: when Soft Ready cloud folder kids are empty, still
    /// list local folder leaves for expand affordance. Returns provisional ids + rel paths only —
    /// callers must <em>not</em> stamp LocalOnly presence (keep Unknown Incomplete gray; do not
    /// invent MappedNotSynced red over SyncMapping Mapped green). Distinct from
    /// <see cref="MergeMappedLocalFolderTreeKids"/> which stamps LocalOnly.
    /// Callers <em>should</em> mark returned ids under-map (no LocalOnly) so Soft Ready BFS
    /// visits nested parents for ▸ (<see cref="ShouldSoftReadyBfsVisitForExpandHonesty"/>).
    /// </summary>
    public static IReadOnlyList<(Guid Id, string Name, string RelPath)> SoftReadyLocalExpandKidsWithoutPresenceDebt(
        IReadOnlyList<LocalDiskChild> localChildren,
        string mapRelPrefix)
    {
        localChildren ??= Array.Empty<LocalDiskChild>();
        var result = new List<(Guid Id, string Name, string RelPath)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var local in localChildren)
        {
            if (!local.IsFolder || string.IsNullOrWhiteSpace(local.LeafName)) continue;
            if (!seen.Add(local.LeafName)) continue;
            var rel = string.IsNullOrEmpty(mapRelPrefix)
                ? local.LeafName
                : mapRelPrefix.Trim('/') + "/" + local.LeafName;
            result.Add((ProvisionalLocalId(rel), local.LeafName, rel));
        }

        return result;
    }

    /// <summary>
    /// Soft Ready Soft Only FIC1: Soft Ready BFS must visit SyncMapping roots, under-map flags,
    /// provisional local expand kids, <em>and</em> rows that already have a cached local mirror
    /// directory. Soft Ready Soft Only PreferIncoming can paint a cloud Guid Mapped row before
    /// under-map is stamped; skipping those left <c>at_fic1_parent_with_kid_test</c> Expand=0
    /// after 1.2.56 even when disk kids existed.
    /// </summary>
    public static bool ShouldSoftReadyBfsVisitForExpandHonesty(
        bool isFolderSynced,
        bool markedUnderMap,
        bool isProvisionalLocalId,
        bool hasCachedLocalDirectory = false) =>
        isFolderSynced || markedUnderMap || isProvisionalLocalId || hasCachedLocalDirectory;

    /// <summary>
    /// FSC1 Soft Ready Soft Only: force My Cloud as tree root when resolve picked a nested
    /// mapped leaf (otherwise Soft Ready Soft Only leaves Folders tree empty of SyncMapping roots).
    /// </summary>
    public static bool ShouldPinMyCloudForSoftReadyTreeSeed(
        Guid resolvedTreeRootId,
        Guid myCloudRootId,
        int mappingCount)
    {
        if (mappingCount <= 0) return false;
        if (myCloudRootId == Guid.Empty || resolvedTreeRootId == Guid.Empty) return false;
        return resolvedTreeRootId != myCloudRootId;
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

    /// <summary>
    /// FTD2: mapped listing must keep Cloud inventory Guids when Api/Soft Ready is empty
    /// or disk-first. Append inventory rows whose leaf is missing so CML1 union stamps Both
    /// and Cloud look does not hide LocalOnly provisional twins.
    /// </summary>
    public static List<T> FillMissingCloudInventoryRows<T>(
        IReadOnlyList<T>? current,
        IEnumerable<T>? inventory,
        Func<T, string> nameOf,
        Func<T, bool> isFolderOf)
    {
        ArgumentNullException.ThrowIfNull(nameOf);
        ArgumentNullException.ThrowIfNull(isFolderOf);

        var merged = current == null ? new List<T>() : current.ToList();
        if (inventory == null)
            return merged;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in merged)
        {
            var leaf = (nameOf(row) ?? "").Trim();
            if (leaf.Length == 0) continue;
            seen.Add((isFolderOf(row) ? "d:" : "f:") + leaf);
        }

        foreach (var row in inventory)
        {
            var leaf = (nameOf(row) ?? "").Trim();
            if (leaf.Length == 0) continue;
            var key = (isFolderOf(row) ? "d:" : "f:") + leaf;
            if (!seen.Add(key)) continue;
            merged.Add(row);
        }

        return merged;
    }
}

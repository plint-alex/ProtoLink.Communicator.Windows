namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// Guard: one RemoteId must not back multiple RelativePaths in the same mapping
/// (live 1.1.26 Soft Ready RemoteId collapse under Notes map).
/// </summary>
public static class SyncMetaRemoteIdUniqueness
{
    /// <summary>
    /// True when <paramref name="remoteId"/> is already stored for a different relative path
    /// under <paramref name="mappingId"/>.
    /// </summary>
    public static bool WouldCollapse(
        IEnumerable<SyncItemMeta> existing,
        string mappingId,
        string relativePath,
        Guid remoteId)
    {
        if (remoteId == Guid.Empty || string.IsNullOrWhiteSpace(mappingId))
            return false;

        var path = SyncPathUtil.Normalize(relativePath);
        foreach (var m in existing)
        {
            if (m.RemoteId != remoteId) continue;
            if (!string.Equals(m.MappingId, mappingId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (SyncPathUtil.Normalize(m.RelativePath) != path)
                return true;
        }

        return false;
    }

    /// <summary>
    /// MSR1: meta rows that already claim <paramref name="remoteId"/> under a different path
    /// (WouldCollapse peers). Caller may release ghosts when local FS path is gone.
    /// </summary>
    public static IReadOnlyList<SyncItemMeta> ConflictingRows(
        IEnumerable<SyncItemMeta> existing,
        string mappingId,
        string relativePath,
        Guid remoteId)
    {
        if (remoteId == Guid.Empty || string.IsNullOrWhiteSpace(mappingId))
            return Array.Empty<SyncItemMeta>();

        var path = SyncPathUtil.Normalize(relativePath);
        var list = new List<SyncItemMeta>();
        foreach (var m in existing)
        {
            if (m.RemoteId != remoteId) continue;
            if (!string.Equals(m.MappingId, mappingId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (SyncPathUtil.Normalize(m.RelativePath) == path) continue;
            list.Add(m);
        }

        return list;
    }

    /// <summary>
    /// True when any RemoteId appears on two+ distinct RelativePaths in <paramref name="items"/>.
    /// </summary>
    public static bool HasCollapsedRemoteIds(IEnumerable<SyncItemMeta> items)
    {
        var firstPathById = new Dictionary<Guid, string>();
        foreach (var m in items)
        {
            if (m.RemoteId == Guid.Empty) continue;
            var path = SyncPathUtil.Normalize(m.RelativePath);
            if (!firstPathById.TryGetValue(m.RemoteId, out var prior))
            {
                firstPathById[m.RemoteId] = path;
                continue;
            }

            if (prior != path)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Parent for a local create/rename/ForcePush: empty parent path → map root;
    /// non-empty missing parent → null (caller must skip — do not hoist under map root,
    /// which flattens nested disk folders to Cloud root and can PreferExisting-match
    /// a same-named sibling under the wrong parent).
    /// </summary>
    public static Guid? ResolveCreateParentId(
        Guid mapRootId,
        string parentPath,
        Guid? pendingOrMetaParentId)
    {
        if (string.IsNullOrEmpty(SyncPathUtil.Normalize(parentPath ?? "")))
            return mapRootId == Guid.Empty ? null : mapRootId;
        return pendingOrMetaParentId is { } id && id != Guid.Empty ? id : null;
    }
}

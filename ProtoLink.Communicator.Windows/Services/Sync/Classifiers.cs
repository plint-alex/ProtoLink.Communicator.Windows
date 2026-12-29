namespace ProtoLink.Communicator.Windows.Services.Sync;

public abstract record LocalChange
{
    public sealed record Renamed(SyncItemMeta Meta, string NewRelativePath, string NewName) : LocalChange;
    public sealed record Added(FsEntry Entry) : LocalChange;
    public sealed record Removed(SyncItemMeta Meta) : LocalChange;
    public sealed record Updated(SyncItemMeta Meta, long NewSize) : LocalChange;
}

public abstract record RemoteChange
{
    public sealed record Renamed(SyncItemMeta Meta, RemoteEntryInfo Remote, string NewRelativePath) : RemoteChange;
    public sealed record Added(RemoteEntryInfo Remote, string RelativePath) : RemoteChange;
    public sealed record Removed(SyncItemMeta Meta) : RemoteChange;
    public sealed record Updated(SyncItemMeta Meta, RemoteEntryInfo Remote) : RemoteChange;
}

public sealed class LocalChangeClassifier
{
    public List<LocalChange> Classify(IReadOnlyList<FsEntry> fs, IReadOnlyList<SyncItemMeta> store)
    {
        var fsByPath = fs
            .GroupBy(e => SyncPathUtil.Normalize(e.RelativePath), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        // LFB1: unbound LocalOnly inventory rows are not last-sync binds — still ApplyLocal Adds.
        var storeByPath = store
            .Where(e => e.RemoteId != Guid.Empty)
            .GroupBy(e => SyncPathUtil.Normalize(e.RelativePath), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var onlyFs = fsByPath.Keys.Except(storeByPath.Keys).ToList();
        var onlyStore = storeByPath.Keys.Except(fsByPath.Keys).ToList();
        var both = fsByPath.Keys.Intersect(storeByPath.Keys).ToList();

        var unpairedFs = onlyFs.Select(k => fsByPath[k]).ToList();
        var unpairedStore = onlyStore.Select(k => storeByPath[k]).ToList();
        var sizeCounts = new Dictionary<long, int>();
        foreach (var e in unpairedFs)
            sizeCounts[e.SizeBytes] = sizeCounts.GetValueOrDefault(e.SizeBytes) + 1;
        foreach (var m in unpairedStore)
            sizeCounts[m.SizeBytes] = sizeCounts.GetValueOrDefault(m.SizeBytes) + 1;

        var usedFs = new HashSet<string>(StringComparer.Ordinal);
        var usedStore = new HashSet<string>(StringComparer.Ordinal);
        var changes = new List<LocalChange>();

        foreach (var missing in unpairedStore)
        {
            var key = SyncPathUtil.Normalize(missing.RelativePath);
            if (usedStore.Contains(key)) continue;
            var matches = unpairedFs
                .Where(e => !usedFs.Contains(SyncPathUtil.Normalize(e.RelativePath))
                            && e.IsFolder == missing.IsFolder
                            && e.SizeBytes == missing.SizeBytes)
                .ToList();
            var unique = matches.Count == 1 && sizeCounts.GetValueOrDefault(missing.SizeBytes) == 2;
            if (!unique) continue;
            var neu = matches[0];
            var newPath = SyncPathUtil.Normalize(neu.RelativePath);
            usedFs.Add(newPath);
            usedStore.Add(key);
            // Folder rename must carry bound descendants. Size uniqueness otherwise
            // classifies nested evidence as Removed+Added; AutoPush empty walk then
            // DeleteEntity those Cloud kids while local meta keeps the old RemoteIds.
            if (missing.IsFolder)
                MarkDescendantsUsed(unpairedStore, unpairedFs, usedStore, usedFs, key, newPath);
            changes.Add(new LocalChange.Renamed(missing, newPath, SyncPathUtil.NameOf(neu.RelativePath)));
        }

        // MSC3 live PLRU: AgentTeam queue moves keep the same leaf name. Size uniqueness
        // fails when many task folders share index.html-sized trees, so pair by role+leaf.
        PairQueueTaskFolderMoves(unpairedStore, unpairedFs, usedStore, usedFs, changes);

        foreach (var path in onlyFs)
        {
            if (usedFs.Contains(path)) continue;
            changes.Add(new LocalChange.Added(fsByPath[path]));
        }
        foreach (var path in onlyStore)
        {
            if (usedStore.Contains(path)) continue;
            changes.Add(new LocalChange.Removed(storeByPath[path]));
        }
        foreach (var path in both)
        {
            var f = fsByPath[path];
            var s = storeByPath[path];
            if (f.IsFolder != s.IsFolder) continue;
            var sizeChanged = f.SizeBytes != s.SizeBytes;
            var hashChanged = !f.IsFolder
                && ContentHashUtil.IsLocalContentChanged(s.ContentHash, f.ContentHash);
            if (sizeChanged || hashChanged)
                changes.Add(new LocalChange.Updated(s, f.SizeBytes));
        }
        return changes;
    }

    private static void PairQueueTaskFolderMoves(
        List<SyncItemMeta> unpairedStore,
        List<FsEntry> unpairedFs,
        HashSet<string> usedStore,
        HashSet<string> usedFs,
        List<LocalChange> changes)
    {
        foreach (var missing in unpairedStore)
        {
            if (!missing.IsFolder) continue;
            var oldPath = SyncPathUtil.Normalize(missing.RelativePath);
            if (usedStore.Contains(oldPath)) continue;
            if (!AgentsRoleQueuePaths.TryParseQueueTaskFolder(oldPath, out var scope, out _, out var leaf))
                continue;

            var storePeers = unpairedStore.Count(m =>
                m.IsFolder
                && !usedStore.Contains(SyncPathUtil.Normalize(m.RelativePath))
                && AgentsRoleQueuePaths.TryParseQueueTaskFolder(m.RelativePath, out var s, out _, out var l)
                && s.Equals(scope, StringComparison.Ordinal)
                && l.Equals(leaf, StringComparison.Ordinal));
            if (storePeers != 1) continue;

            var fsMatches = unpairedFs
                .Where(e => e.IsFolder
                            && !usedFs.Contains(SyncPathUtil.Normalize(e.RelativePath))
                            && AgentsRoleQueuePaths.SameQueueTaskLeaf(oldPath, e.RelativePath))
                .ToList();
            if (fsMatches.Count != 1) continue;

            var neu = fsMatches[0];
            var newPath = SyncPathUtil.Normalize(neu.RelativePath);
            usedStore.Add(oldPath);
            usedFs.Add(newPath);
            MarkDescendantsUsed(unpairedStore, unpairedFs, usedStore, usedFs, oldPath, newPath);
            changes.Add(new LocalChange.Renamed(missing, newPath, SyncPathUtil.NameOf(newPath)));
        }
    }

    private static void MarkDescendantsUsed(
        List<SyncItemMeta> unpairedStore,
        List<FsEntry> unpairedFs,
        HashSet<string> usedStore,
        HashSet<string> usedFs,
        string oldPrefix,
        string newPrefix)
    {
        var storeSuffixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in unpairedStore)
        {
            var path = SyncPathUtil.Normalize(row.RelativePath);
            if (!path.StartsWith(oldPrefix + "/", StringComparison.Ordinal))
                continue;
            usedStore.Add(path);
            storeSuffixes.Add(path[oldPrefix.Length..]);
        }

        // Only descendants that already had meta move with the folder. New nested
        // files (evidence written after the task folder bound) must stay Added.
        foreach (var entry in unpairedFs)
        {
            var path = SyncPathUtil.Normalize(entry.RelativePath);
            if (!path.StartsWith(newPrefix + "/", StringComparison.Ordinal))
                continue;
            if (storeSuffixes.Contains(path[newPrefix.Length..]))
                usedFs.Add(path);
        }
    }
}

public sealed class RemoteLocated
{
    public required RemoteEntryInfo Entry { get; init; }
    public required string MappingId { get; init; }
    public required string RelativePath { get; init; }
}

public sealed class RemoteChangeClassifier
{
    public List<RemoteChange> Classify(
        IReadOnlyList<SyncItemMeta> store,
        IReadOnlyList<RemoteLocated> remoteLocated,
        HashSet<Guid> allStoreRemoteIds,
        HashSet<string> dirtyLocalPaths)
    {
        var remoteById = remoteLocated
            .GroupBy(r => r.Entry.Id)
            .ToDictionary(g => g.Key, g => g.First());
        var changes = new List<RemoteChange>();

        foreach (var meta in store)
        {
            if (meta.RemoteId == Guid.Empty)
                continue;
            var dirty = dirtyLocalPaths.Contains(SyncPathUtil.Normalize(meta.RelativePath));
            if (!remoteById.TryGetValue(meta.RemoteId, out var remote))
            {
                if (!dirty) changes.Add(new RemoteChange.Removed(meta));
                continue;
            }
            if (remote.MappingId != meta.MappingId
                || SyncPathUtil.Normalize(remote.RelativePath) != SyncPathUtil.Normalize(meta.RelativePath))
            {
                if (!dirty)
                    changes.Add(new RemoteChange.Renamed(meta, remote.Entry, SyncPathUtil.Normalize(remote.RelativePath)));
                continue;
            }
            var sizeDiffers = remote.Entry.SizeBytes is long rs && rs != meta.SizeBytes;
            var updateNewer = remote.Entry.UpdateTime is DateTime ru
                              && meta.RemoteUpdateTime is DateTime mu
                              && ToUtcTicks(ru) > ToUtcTicks(mu);
            if (!dirty && !meta.IsFolder && (sizeDiffers || updateNewer))
                changes.Add(new RemoteChange.Updated(meta, remote.Entry));
        }

        foreach (var located in remoteLocated)
        {
            if (allStoreRemoteIds.Contains(located.Entry.Id)) continue;
            changes.Add(new RemoteChange.Added(located.Entry, SyncPathUtil.Normalize(located.RelativePath)));
        }
        return changes;
    }

    private static long ToUtcTicks(DateTime dt) =>
        (dt.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            : dt.ToUniversalTime()).Ticks;
}

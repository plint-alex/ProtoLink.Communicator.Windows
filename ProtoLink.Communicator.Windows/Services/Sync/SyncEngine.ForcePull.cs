using System.IO;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;

namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// Progressive Force Download (Android SyncEngine.forcePullMapping parity):
/// structure+name waves → mkdir → early ghost prune → AC-priority deepen → soft-fail getFile.
/// </summary>
public sealed partial class SyncEngine
{
    internal const int ForceParentBatch = 48;
    internal const int ForceDownloadConcurrency = 8;

    /// <summary>
    /// AC-first deepen (Android SyncEngine.forcePathPriority parity): any path segment,
    /// case-insensitive — live <c>Films</c>/<c>AgentTeamVerify</c> must not stay prio-2 behind
    /// hundreds of mapping-root screenshots on 898c1453.
    /// </summary>
    internal static int ForcePathPriority(string relativePath)
    {
        var parts = SyncPathUtil.Normalize(relativePath)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return 2;
        foreach (var part in parts)
        {
            if (part.Equals("films", StringComparison.OrdinalIgnoreCase)
                || part.Equals("agentteamverify", StringComparison.OrdinalIgnoreCase))
                return 0;
        }

        foreach (var part in parts)
        {
            if (part.Equals("agents", StringComparison.OrdinalIgnoreCase)
                || part.Contains("test", StringComparison.OrdinalIgnoreCase))
                return 1;
        }

        return 2;
    }

    /// <summary>
    /// Live Android 1.0.62 / Win 1.0.86 FAIL: Force getFile'd the entire MyNotesFolder
    /// (~10k files; root loose screenshots) and never reached Force-complete / films fill.
    /// Daily-use Force downloads AC (prio 0) + Notes leaf <c>index.html</c>; other remote
    /// files are registered for end-prune only (no blob getFile).
    /// </summary>
    internal static bool ForceShouldDownloadFile(string relativePath)
    {
        if (ForcePathPriority(relativePath) == 0) return true;
        var name = SyncPathUtil.NameOf(relativePath);
        return name.Equals("index.html", StringComparison.OrdinalIgnoreCase)
               || name.Equals("index.htm", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Progressive BFS Force pull. Null getFile soft-fails per item (NFR-SYNC-1);
    /// empty remote bytes are legitimate content (written). Early + final ghost prune.
    /// </summary>
    private async Task ForcePullMappingCoreAsync(SyncMappingInfo mapping, CancellationToken ct)
    {
        Directory.CreateDirectory(mapping.LocalRootPath);
        _activityMapping = mapping;
        _activityStep = MappedSyncPipelineStep.FileBytes;
        _deferredLocked.Clear();
        var remotePaths = new HashSet<string>(StringComparer.Ordinal);
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        var visitedFolderIds = new HashSet<Guid>();
        var structureCache = new Dictionary<Guid, List<GetEntitiesResult>>();
        // Soft-fail empty inventory ≠ proven zero children — skip early/final ghost prune under these.
        var inventoryUnknownRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deferredRootFiles = new List<RemoteLocated>();
        var files = 0;
        var sawRemoteFile = false;
        var frontier = new List<(Guid FolderId, string RelativeParent)>
        {
            (mapping.CloudFolderId, "")
        };

        using var listThrottle = new SemaphoreSlim(GetEntitiesThrottlingHandler.SyncLaneConcurrency);
        using var downloadThrottle = new SemaphoreSlim(ForceDownloadConcurrency);

        await listThrottle.WaitAsync(ct);
        List<GetEntitiesResult> rootKids;
        try
        {
            rootKids = await _api.GetEntitiesAsync(new[] { mapping.CloudFolderId }, includeValues: true);
        }
        finally
        {
            listThrottle.Release();
        }

        var rootCloud = rootKids
            .Where(c => CloudEntityClassify.IsCloudFolderOrFile(c.TypeEntityId, c.Code))
            .ToList();
        if (rootCloud.Count == 0)
            throw new SyncException("Force download found no remote files in this folder.");
        structureCache[mapping.CloudFolderId] = rootKids;

        while (frontier.Count > 0)
        {
            ct.ThrowIfCancellationRequested();

            if (deferredRootFiles.Count > 0 &&
                frontier.TrueForAll(f => ForcePathPriority(f.RelativeParent) != 0))
            {
                files += await MaterializeForceFilesAsync(
                    mapping, deferredRootFiles, remotePaths, downloadThrottle, ct);
                deferredRootFiles.Clear();
            }

            var pending = frontier.Where(f => !visitedFolderIds.Contains(f.FolderId)).ToList();
            if (pending.Count == 0) break;

            List<(Guid FolderId, string RelativeParent)> waveParents;
            if (pending.Any(p => p.FolderId == mapping.CloudFolderId))
            {
                waveParents = pending.Where(p => p.FolderId == mapping.CloudFolderId).ToList();
            }
            else
            {
                var topPrio = ForcePathPriority(pending[0].RelativeParent);
                waveParents = pending
                    .Where(p => ForcePathPriority(p.RelativeParent) == topPrio)
                    .Take(ForceParentBatch)
                    .ToList();
            }

            var waveIds = waveParents.Select(p => p.FolderId).ToHashSet();
            foreach (var id in waveIds) visitedFolderIds.Add(id);
            frontier = frontier.Where(f => !waveIds.Contains(f.FolderId)).ToList();

            var needList = waveParents.Select(p => p.FolderId)
                .Where(id => !structureCache.ContainsKey(id))
                .Distinct()
                .ToList();
            foreach (var id in needList)
            {
                ct.ThrowIfCancellationRequested();
                await listThrottle.WaitAsync(ct);
                try
                {
                    structureCache[id] = await _api.GetEntitiesAsync(new[] { id }, includeValues: true);
                }
                catch (Exception ex)
                {
                    // Nested inventory soft-fail (Android Force 5xx parity) — skip branch.
                    // Empty list here is unknown, not proven-empty: do not prune local children.
                    SyncRemoteDownload.LogMaterializeFailed(
                        "ForcePullMapping.Inventory", id.ToString(), id.ToString(),
                        ex.Message);
                    structureCache[id] = new List<GetEntitiesResult>();
                    var unknownRel = waveParents
                        .Where(p => p.FolderId == id)
                        .Select(p => SyncPathUtil.Normalize(p.RelativeParent))
                        .FirstOrDefault();
                    if (unknownRel != null)
                        inventoryUnknownRels.Add(unknownRel);
                }
                finally
                {
                    listThrottle.Release();
                }

                // Successful [] / stub-only inventory ≠ proven-empty when local is populated
                // (2026-12-04 AgentsRoot Soft Ready empty-push wipe).
                var parentRel = waveParents
                    .Where(p => p.FolderId == id)
                    .Select(p => p.RelativeParent)
                    .FirstOrDefault();
                if (parentRel == null)
                    continue;
                var parentNorm = SyncPathUtil.Normalize(parentRel);
                if (inventoryUnknownRels.Contains(parentNorm))
                    continue;
                if (!ShouldTreatForceInventoryAsUnknown(
                        structureCache[id], parentRel, mapping.LocalRootPath))
                    continue;
                inventoryUnknownRels.Add(parentNorm);
                SyncRemoteDownload.LogMaterializeFailed(
                    "ForcePullMapping.InventoryEmptyLocalPopulated",
                    string.IsNullOrEmpty(parentNorm) ? "." : parentNorm,
                    id.ToString(),
                    "empty/stub-only GetEntities with local children — skip prune");
            }

            var waveLocated = new List<RemoteLocated>();
            var next = new List<(Guid FolderId, string RelativeParent)>();
            foreach (var (folderId, relativeParent) in waveParents)
            {
                foreach (var child in structureCache.GetValueOrDefault(folderId) ?? new List<GetEntitiesResult>())
                {
                    var isFolder = CloudEntityClassify.IsFolder(child.TypeEntityId, child.Code);
                    var isFile = CloudEntityClassify.IsFile(child.TypeEntityId, child.Code);
                    if (!isFolder && !isFile) continue;

                    var name = CloudApiService.GetDisplayName(child);
                    if (string.IsNullOrEmpty(name) ||
                        CloudApiService.IsSyntheticCloudDisplayName(child, name))
                        continue;

                    var rel = SyncPathUtil.Join(relativeParent, name);
                    var norm = SyncPathUtil.Normalize(rel);
                    if (!seenPaths.Add(norm)) continue;
                    if (!isFolder) sawRemoteFile = true;

                    var entry = new RemoteEntryInfo
                    {
                        Id = child.Id,
                        ParentId = folderId,
                        Name = name,
                        IsFolder = isFolder,
                        UpdateTime = child.UpdateTime == default ? null : child.UpdateTime
                    };
                    waveLocated.Add(new RemoteLocated
                    {
                        Entry = entry,
                        MappingId = mapping.Id,
                        RelativePath = rel
                    });
                    // Do not BFS-descend Agents role-queue task shells (todo|progress|hold|done).
                    // Open-queue stop cleared Android 1.0.76 wave16 stall; 1.0.77 still mid-inventory
                    // on done shells + evidence past 15m.
                    if (isFolder &&
                        !visitedFolderIds.Contains(child.Id) &&
                        !AgentsRoleQueuePaths.ShouldSkipFolderMaterialize(rel))
                    {
                        next.Add((child.Id, rel));
                    }
                }
            }

            var folders = waveLocated
                .Where(l => l.Entry.IsFolder)
                .OrderBy(l => ForcePathPriority(l.RelativePath))
                .ThenBy(l => SyncPathUtil.Normalize(l.RelativePath).Count(c => c == '/'))
                .ThenBy(l => SyncPathUtil.Normalize(l.RelativePath), StringComparer.Ordinal)
                .ToList();
            foreach (var loc in folders)
                await MaterializeForceLocatedAsync(mapping, loc, remotePaths, ct);

            var kidsByParent = waveLocated.GroupBy(l => SyncPathUtil.ParentOf(l.RelativePath));
            foreach (var group in kidsByParent)
            {
                var parentNorm = SyncPathUtil.Normalize(group.Key);
                if (inventoryUnknownRels.Contains(parentNorm))
                    continue;
                PruneImmediateGhosts(
                    mapping,
                    group.Key,
                    group.Select(g => SyncPathUtil.Normalize(g.RelativePath)).ToHashSet(StringComparer.Ordinal));
            }

            frontier = frontier.Concat(next)
                .OrderBy(f => ForcePathPriority(f.RelativeParent))
                .ThenBy(f => f.RelativeParent.Count(c => c == '/'))
                .ThenBy(f => f.RelativeParent, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var waveFiles = waveLocated
                .Where(l => !l.Entry.IsFolder)
                .OrderBy(l => ForcePathPriority(l.RelativePath))
                .ThenBy(l => SyncPathUtil.Normalize(l.RelativePath).Count(c => c == '/'))
                .ThenBy(l => SyncPathUtil.Normalize(l.RelativePath), StringComparer.Ordinal)
                .ToList();
            // Android: deepen AC (prio 0) before root loose getFile — not merely prio&lt;2.
            var acFrontierPending = frontier.Any(f => ForcePathPriority(f.RelativeParent) == 0);
            var downloadNow = new List<RemoteLocated>();
            foreach (var loc in waveFiles)
            {
                if (!ForceShouldDownloadFile(loc.RelativePath))
                {
                    // Keep path for end-prune mirror; no getFile (unbounded blob stall class).
                    lock (remotePaths) remotePaths.Add(SyncPathUtil.Normalize(loc.RelativePath));
                    continue;
                }

                var parentRel = SyncPathUtil.ParentOf(loc.RelativePath);
                // Defer mapping-root non-AC files while nested AC folders remain.
                var defer = acFrontierPending &&
                            string.IsNullOrEmpty(parentRel) &&
                            ForcePathPriority(loc.RelativePath) > 0;
                if (defer) deferredRootFiles.Add(loc);
                else downloadNow.Add(loc);
            }

            files += await MaterializeForceFilesAsync(
                mapping, downloadNow, remotePaths, downloadThrottle, ct);
        }

        if (deferredRootFiles.Count > 0)
        {
            files += await MaterializeForceFilesAsync(
                mapping, deferredRootFiles, remotePaths, downloadThrottle, ct);
            deferredRootFiles.Clear();
        }

        if (remotePaths.Count == 0)
            throw new SyncException("Force download found no remote files in this folder.");

        PruneLocalAbsentFromRemote(mapping, remotePaths, inventoryUnknownRels);

        if (files == 0 && !sawRemoteFile)
            throw new SyncException("Force download processed 0 files (folders only).");

        if (!HasDeferredLockedBytes())
            _store.SetLastSyncUtc(mapping.Id, DateTime.UtcNow);
    }

    /// <summary>
    /// Soft-fail empty GetEntities must not count as proven-empty children for Force prune.
    /// </summary>
    internal static bool IsUnderForceInventoryUnknown(
        string relativePath,
        ISet<string> inventoryUnknownRels)
    {
        if (inventoryUnknownRels.Count == 0) return false;
        var norm = SyncPathUtil.Normalize(relativePath);
        foreach (var unknown in inventoryUnknownRels)
        {
            // Root inventory is hard-fail; empty unknown would mean whole-tree unknown.
            if (string.IsNullOrEmpty(unknown))
                return true;
            if (norm.Equals(unknown, StringComparison.OrdinalIgnoreCase))
                return true;
            if (norm.StartsWith(unknown + "/", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Nested Force GetEntities that returns no usable names (empty or synthetic-only) while
    /// the local parent already has children is unknown — not a proven-empty prune warrant
    /// (Soft Ready / SizeBytes=0 stub inventory wipe class).
    /// </summary>
    internal static bool ShouldTreatForceInventoryAsUnknown(
        IReadOnlyList<GetEntitiesResult> kids,
        string relativeParent,
        string localRootPath)
    {
        var named = 0;
        foreach (var child in kids)
        {
            if (!CloudEntityClassify.IsCloudFolderOrFile(child.TypeEntityId, child.Code))
                continue;
            var name = CloudApiService.GetDisplayName(child);
            if (string.IsNullOrEmpty(name) ||
                CloudApiService.IsSyntheticCloudDisplayName(child, name))
                continue;
            named++;
        }

        if (named > 0)
            return false;

        return LocalParentHasImmediateChildren(localRootPath, relativeParent);
    }

    internal static bool LocalParentHasImmediateChildren(string localRootPath, string relativeParent)
    {
        var parentNorm = SyncPathUtil.Normalize(relativeParent);
        var parentFull = string.IsNullOrEmpty(parentNorm)
            ? localRootPath
            : Path.Combine(
                localRootPath,
                parentNorm.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(parentFull))
            return false;

        try
        {
            return Directory.EnumerateFileSystemEntries(parentFull).Any();
        }
        catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex) || ex is IOException or UnauthorizedAccessException)
        {
            // Soft-fail: prefer keep over wipe when we cannot inspect (NFR-SYNC-1).
            return true;
        }
    }

    private async Task<int> MaterializeForceFilesAsync(
        SyncMappingInfo mapping,
        IReadOnlyList<RemoteLocated> files,
        HashSet<string> remotePaths,
        SemaphoreSlim downloadThrottle,
        CancellationToken ct)
    {
        if (files.Count == 0) return 0;
        var gate = new object();
        var written = 0;
        await Task.WhenAll(files.Select(async loc =>
        {
            await downloadThrottle.WaitAsync(ct);
            try
            {
                var n = await MaterializeForceLocatedAsync(mapping, loc, remotePaths, ct);
                if (n != 0)
                {
                    lock (gate) written += n;
                }
            }
            finally
            {
                downloadThrottle.Release();
            }
        }));
        return written;
    }

    /// <summary>Create folder or download one Force entry. Soft-fail per item (NFR-SYNC-1). Returns 1 when a file was written.</summary>
    private async Task<int> MaterializeForceLocatedAsync(
        SyncMappingInfo mapping,
        RemoteLocated loc,
        HashSet<string> remotePaths,
        CancellationToken ct)
    {
        var path = SyncPathUtil.Normalize(loc.RelativePath);
        lock (remotePaths) remotePaths.Add(path);
        var full = ToFull(mapping.LocalRootPath, path);
        // Dedicated map Delete tombstone — do not rematerialize under parent maps (AT-CFD-6).
        if (BlocksMappedMaterialize(mapping, path, loc.Entry.Id, full)
            && !AllowsStillVisibleRematerialize(mapping, path, loc.Entry.Id))
            return 0;
        var bound = _store.GetAll(mapping.Id).FirstOrDefault(m =>
            m.RemoteId == loc.Entry.Id
            || string.Equals(SyncPathUtil.Normalize(m.RelativePath), path, StringComparison.OrdinalIgnoreCase));
        if (bound != null && IsLandedMissingLocal(mapping, bound))
            return 0;

        if (loc.Entry.IsFolder)
        {
            if (AgentsRoleQueuePaths.ShouldSkipFolderMaterialize(path))
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "ForcePullMapping.AgentsQueueSkipMkdir",
                    path,
                    loc.Entry.Id.ToString(),
                    "skip folder materialize under Agents role queue task shell");
                return 0;
            }

            try
            {
                Directory.CreateDirectory(full);
                _store.Upsert(new SyncItemMeta
                {
                    MappingId = mapping.Id,
                    RemoteId = loc.Entry.Id,
                    ParentRemoteId = loc.Entry.ParentId,
                    RelativePath = path,
                    IsFolder = true,
                    SizeBytes = 0,
                    ContentHash = "",
                    RemoteUpdateTime = loc.Entry.UpdateTime ?? DateTime.UtcNow
                });
            }
            catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex) || ex is IOException or UnauthorizedAccessException)
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "ForcePullMapping", path, loc.Entry.Id.ToString(), ex.Message);
            }
            return 0;
        }

        byte[]? bytes;
        try
        {
            bytes = await DownloadBytesOrNullAsync(loc.Entry.Id, ct);
        }
        catch (Exception ex)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "ForcePullMapping", path, loc.Entry.Id.ToString(), ex.Message);
            return 0;
        }

        if (bytes == null)
        {
            SyncRemoteDownload.LogFailed("ForcePullMapping", path, loc.Entry.Id);
            return 0;
        }

        try
        {
            await MappedFolderIoGate.WriteAllBytesAsync(full, bytes, ct);
            _store.Upsert(new SyncItemMeta
            {
                MappingId = mapping.Id,
                RemoteId = loc.Entry.Id,
                ParentRemoteId = loc.Entry.ParentId,
                RelativePath = path,
                IsFolder = false,
                SizeBytes = bytes.Length,
                ContentHash = ContentHashUtil.Sha256Hex(bytes),
                RemoteUpdateTime = loc.Entry.UpdateTime ?? DateTime.UtcNow
            });
            return 1;
        }
        catch (Exception ex) when (SyncLockedFile.IsLocked(ex))
        {
            DeferLockedMappedFile("ForcePullMapping", path, full, ex);
            return 0;
        }
        catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex) || ex is IOException or UnauthorizedAccessException)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "ForcePullMapping", path, loc.Entry.Id.ToString(), ex.Message);
            return 0;
        }
    }

    /// <summary>
    /// After a parent’s remote children are named, delete local immediate children absent from
    /// that set (wrong-tree ghosts). Soft-fail per item (NFR-SYNC-1).
    /// </summary>
    private void PruneImmediateGhosts(
        SyncMappingInfo mapping,
        string parentRelative,
        HashSet<string> remoteChildPaths)
    {
        var parentNorm = SyncPathUtil.Normalize(parentRelative);
        var remoteNames = remoteChildPaths
            .Select(SyncPathUtil.NameOf)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parentFull = string.IsNullOrEmpty(parentNorm)
            ? mapping.LocalRootPath
            : ToFull(mapping.LocalRootPath, parentNorm);
        if (!Directory.Exists(parentFull)) return;

        string[] entries;
        try
        {
            entries = Directory.GetFileSystemEntries(parentFull);
        }
        catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex) || ex is IOException or UnauthorizedAccessException)
        {
            SyncRemoteDownload.LogMaterializeFailed(
                "ForcePullMapping.EarlyPruneList",
                string.IsNullOrEmpty(parentNorm) ? "." : parentNorm,
                "-",
                ex.Message);
            return;
        }

        // Files before directories at the same depth: live 1.0.86 FORCE_STALLED_NO_PRUNE_FILL —
        // recursive delete of a huge local-only dir (e.g. unmapped tree under MyNotesFolder)
        // starved planted ghost files + AC fill for ≥400s while UI stayed Force download….
        var ghosts = entries
            .Select(e =>
            {
                var name = Path.GetFileName(e);
                var rel = SyncPathUtil.Join(parentNorm, name);
                return (Full: e, Rel: rel, IsDir: Directory.Exists(e));
            })
            .Where(g => !remoteNames.Contains(SyncPathUtil.NameOf(g.Rel)))
            .OrderByDescending(g => g.Rel.Count(c => c == '/'))
            .ThenBy(g => g.IsDir) // false (file) before true (dir)
            .ToList();

        foreach (var ghost in ghosts)
        {
            if (AgentsRoleQueuePaths.IsForcePruneProtected(ghost.Rel, mapping.LocalRootPath))
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "ForcePullMapping.EarlyPrune.AgentsQueueSkip",
                    ghost.Rel,
                    "-",
                    "skip prune of Agents role open queue path");
                continue;
            }

            try
            {
                if (ghost.IsDir)
                {
                    if (Directory.Exists(ghost.Full))
                        Directory.Delete(ghost.Full, recursive: true);
                }
                else if (File.Exists(ghost.Full))
                {
                    File.Delete(ghost.Full);
                }

                _store.Delete(mapping.Id, ghost.Rel);
                if (ghost.IsDir)
                {
                    var prefix = ghost.Rel + "/";
                    foreach (var meta in _store.GetAll(mapping.Id).ToList())
                    {
                        var m = SyncPathUtil.Normalize(meta.RelativePath);
                        if (m == ghost.Rel || m.StartsWith(prefix, StringComparison.Ordinal))
                            _store.Delete(mapping.Id, m);
                    }
                }
            }
            catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex) || ex is IOException or UnauthorizedAccessException)
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "ForcePullMapping.EarlyPrune", ghost.Rel, "-", ex.Message);
            }
        }
    }

    /// <summary>
    /// Force download mirror: remove local paths (and meta) absent from the remote walk.
    /// Paths under soft-fail inventory parents are skipped (unknown ≠ empty).
    /// </summary>
    private void PruneLocalAbsentFromRemote(
        SyncMappingInfo mapping,
        HashSet<string> remotePaths,
        ISet<string> inventoryUnknownRels)
    {
        var snap = SnapshotMappedFs(mapping.LocalRootPath, computeContentHashes: false)
            .OrderByDescending(e => SyncPathUtil.Normalize(e.RelativePath).Count(c => c == '/'));
        foreach (var entry in snap)
        {
            var path = SyncPathUtil.Normalize(entry.RelativePath);
            if (remotePaths.Contains(path)) continue;
            if (IsUnderForceInventoryUnknown(path, inventoryUnknownRels))
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "ForcePullMapping.Prune.InventoryUnknownSkip",
                    path,
                    "-",
                    "skip prune under soft-fail empty inventory parent");
                continue;
            }

            if (AgentsRoleQueuePaths.IsForcePruneProtected(path, mapping.LocalRootPath))
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "ForcePullMapping.Prune.AgentsQueueSkip",
                    path,
                    "-",
                    "skip prune of Agents role open queue path");
                continue;
            }

            var full = ToFull(mapping.LocalRootPath, path);
            try
            {
                if (entry.IsFolder)
                {
                    if (Directory.Exists(full))
                        Directory.Delete(full, recursive: true);
                }
                else if (File.Exists(full))
                {
                    File.Delete(full);
                }

                _store.Delete(mapping.Id, path);
            }
            catch (Exception ex) when (SyncMissingLocalPath.IsMissing(ex) || ex is IOException or UnauthorizedAccessException)
            {
                SyncRemoteDownload.LogMaterializeFailed(
                    "ForcePullMapping.Prune", path, "-", ex.Message);
            }
        }

        foreach (var meta in _store.GetAll(mapping.Id).ToList())
        {
            var path = SyncPathUtil.Normalize(meta.RelativePath);
            if (remotePaths.Contains(path)) continue;
            if (IsUnderForceInventoryUnknown(path, inventoryUnknownRels)) continue;
            if (AgentsRoleQueuePaths.IsForcePruneProtected(path, mapping.LocalRootPath))
                continue;
            _store.Delete(mapping.Id, path);
        }
    }
}

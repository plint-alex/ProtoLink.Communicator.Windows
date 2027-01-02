using System.IO;

namespace ProtoLink.Communicator.Windows.Services.Sync;

public sealed partial class SyncEngine
{
    private readonly MappedSyncResumeCursorStore _resumeStore;
    private MappedSyncResumeCursor? _activeCursor;
    private bool _resumeUnfinishedCloudMeta;

    internal string? CurrentMappingId => _activityMapping?.Id;

    /// <summary>SRC1: flush the in-flight mapped-root cursor (shutdown / Cancel / Force).</summary>
    internal void FlushResumeCursor()
    {
        if (_activeCursor == null || _activeCursor.Complete)
        {
            _resumeStore.Flush();
            return;
        }

        PersistActiveCursor();
    }

    private void BeginRootCursor(SyncMappingInfo mapping)
    {
        var existing = _resumeStore.TryGetUnsettled(mapping.Id);
        if (existing != null)
        {
            _activeCursor = existing;
            RepairCursorForMapping(mapping);
            _resumeUnfinishedCloudMeta = existing.Step == MappedSyncPipelineStep.CloudMeta;
            return;
        }

        _resumeUnfinishedCloudMeta = false;
        _activeCursor = new MappedSyncResumeCursor
        {
            MappingId = mapping.Id,
            Step = MappedSyncPipelineStep.LocalStore,
            RelativePath = "",
            Item = "",
            Complete = false
        };
        PersistActiveCursor();
    }

    private bool ResumeSkipsLocalInventory() =>
        _activeCursor is { Complete: false } && _activeCursor.Step > MappedSyncPipelineStep.LocalStore;

    /// <summary>
    /// CloudMeta resume must reach WalkRemote after MSC3 inventory. Leftover ApplyLocal
    /// of a large map (including leftover native) must not stall that walk.
    /// </summary>
    private bool ResumeUnfinishedCloudMeta() => _resumeUnfinishedCloudMeta;

    private bool ResumeSkipsCloudWalk() =>
        _activeCursor is { Complete: false } && _activeCursor.Step > MappedSyncPipelineStep.CloudMeta;

    private bool IsFileBytesUnsettled(string mappingId) =>
        _resumeStore.TryGetUnsettled(mappingId)?.Step == MappedSyncPipelineStep.FileBytes;

    private bool AnyFileBytesUnfinished(IReadOnlyList<SyncMappingInfo>? mappings) =>
        mappings != null && mappings.Any(m => IsFileBytesUnsettled(m.Id));

    /// <summary>
    /// After restart, FileBytes-unfinished roots run before siblings so User_Test_1
    /// cannot walk local / FileBytes while Protolink.ru FileBytes stays unsettled.
    /// </summary>
    private IReadOnlyList<SyncMappingInfo> OrderMappingsUnfinishedFirst(
        IReadOnlyList<SyncMappingInfo> mappings) =>
        mappings
            .OrderBy(mapping =>
            {
                var cursor = _resumeStore.TryGetUnsettled(mapping.Id);
                if (cursor?.Step == MappedSyncPipelineStep.FileBytes)
                    return 0;
                if (cursor != null)
                    return 1;
                return 2;
            })
            .ToList();

    private bool ShouldDeferSiblingWhileFileBytesUnfinished(
        SyncMappingInfo mapping,
        IReadOnlyList<SyncMappingInfo> mappings)
    {
        if (IsFileBytesUnsettled(mapping.Id))
            return false;
        return AnyFileBytesUnfinished(mappings);
    }

    private void PersistActiveCursor()
    {
        if (_activeCursor == null)
            return;
        _resumeStore.Save(_activeCursor);
    }

    private void SetCursorStep(MappedSyncPipelineStep step, string? relativePath = null, string? item = null)
    {
        if (_activeCursor == null)
            return;
        _activeCursor.Step = step;
        if (relativePath != null)
            _activeCursor.RelativePath = SyncPathUtil.Normalize(relativePath);
        if (item != null)
            _activeCursor.Item = SyncPathUtil.Normalize(item);
        PersistActiveCursor();
    }

    private bool ActiveCursorOwns(string mappingId) =>
        _activeCursor != null
        && string.Equals(_activeCursor.MappingId, mappingId, StringComparison.Ordinal);

    /// <summary>
    /// Keep-data 1.2.115 left Protolink.ru settledFolders as User_Test_1 paths,
    /// including the map root. Drop paths that are not on this mapping so resume
    /// cannot skip this root listing or stall CloudMeta on a leftover native folder.
    /// </summary>
    private void RepairCursorForMapping(SyncMappingInfo mapping)
    {
        if (_activeCursor == null)
            return;

        var kept = new List<string>();
        foreach (var folder in _activeCursor.SettledFolders)
        {
            var path = SyncPathUtil.Normalize(folder);
            if (!CursorPathBelongsToMapping(mapping, path))
                continue;
            if (!kept.Contains(path, StringComparer.Ordinal))
                kept.Add(path);
        }

        _activeCursor.SettledFolders = kept;
        var keptItems = new List<string>();
        foreach (var item in _activeCursor.SettledItems)
        {
            var path = SyncPathUtil.Normalize(item);
            if (!CursorPathBelongsToMapping(mapping, path))
                continue;
            if (!keptItems.Contains(path, StringComparer.Ordinal))
                keptItems.Add(path);
        }

        _activeCursor.SettledItems = keptItems;
        if (!CursorPathBelongsToMapping(mapping, _activeCursor.RelativePath))
            _activeCursor.RelativePath = "";
        if (!string.IsNullOrEmpty(_activeCursor.Item)
            && !CursorPathBelongsToMapping(mapping, _activeCursor.Item))
            _activeCursor.Item = "";
        PersistActiveCursor();
    }

    private bool CursorPathBelongsToMapping(SyncMappingInfo mapping, string? relativePath)
    {
        var path = SyncPathUtil.Normalize(relativePath ?? "");
        if (string.IsNullOrEmpty(path))
            return true;
        if (LocalPathExists(mapping, path, isFolder: true)
            || LocalPathExists(mapping, path, isFolder: false))
            return true;
        var prefix = path + "/";
        return _store.GetAll(mapping.Id).Any(row =>
        {
            var rel = SyncPathUtil.Normalize(row.RelativePath);
            return rel == path || rel.StartsWith(prefix, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// Persist CloudMeta relativePath so LastWrite follows the walk.
    /// Settled-folder skip keeps the interrupted resume path so that folder may re-list.
    /// </summary>
    private void PersistCloudMetaWalkCursor(
        string mappingId,
        string relativeParent,
        bool keepInterrupted = false)
    {
        if (!ActiveCursorOwns(mappingId))
            return;
        _activeCursor!.Step = MappedSyncPipelineStep.CloudMeta;
        if (!keepInterrupted)
            _activeCursor.RelativePath = SyncPathUtil.Normalize(relativeParent);
        PersistActiveCursor();
    }

    private void MarkWalkFolderSettled(string mappingId, string relativeParent)
    {
        if (!ActiveCursorOwns(mappingId))
            return;
        var path = SyncPathUtil.Normalize(relativeParent);
        if (!_activeCursor!.SettledFolders.Contains(path, StringComparer.Ordinal))
            _activeCursor.SettledFolders.Add(path);
        PersistActiveCursor();
    }

    private bool ShouldSkipSettledWalkFolder(string mappingId, string relativeParent)
    {
        if (!ActiveCursorOwns(mappingId))
            return false;
        if (_activeCursor is not { Complete: false })
            return false;
        if (_activeCursor.Step < MappedSyncPipelineStep.CloudMeta)
            return false;
        var path = SyncPathUtil.Normalize(relativeParent);
        if (!_activeCursor.SettledFolders.Contains(path, StringComparer.Ordinal))
            return false;
        // Interrupted folder may re-list; settled siblings stay skipped.
        var interrupted = SyncPathUtil.Normalize(_activeCursor.RelativePath);
        return !string.Equals(path, interrupted, StringComparison.Ordinal);
    }

    private void HydrateSettledWalkFolder(
        Guid folderId,
        string mappingId,
        string relativeParent,
        List<RemoteLocated> outList,
        HashSet<Guid> visitedIds,
        HashSet<string> seenPaths,
        List<(Guid Id, string Rel, bool Settled)> children)
    {
        var parent = SyncPathUtil.Normalize(relativeParent);
        foreach (var meta in _store.GetAll(mappingId))
        {
            if (meta.RemoteId == Guid.Empty)
                continue;
            var rel = SyncPathUtil.Normalize(meta.RelativePath);
            if (!string.Equals(SyncPathUtil.ParentOf(rel), parent, StringComparison.Ordinal)
                && !(string.IsNullOrEmpty(parent) && string.IsNullOrEmpty(SyncPathUtil.ParentOf(rel))))
                continue;
            if (!seenPaths.Add(rel))
                continue;
            visitedIds.Add(meta.RemoteId);
            var located = new RemoteLocated
            {
                Entry = new RemoteEntryInfo
                {
                    Id = meta.RemoteId,
                    ParentId = folderId,
                    Name = SyncPathUtil.NameOf(rel),
                    IsFolder = meta.IsFolder,
                    SizeBytes = meta.SizeBytes,
                    UpdateTime = meta.RemoteUpdateTime
                },
                MappingId = mappingId,
                RelativePath = rel
            };
            outList.Add(located);
            if (meta.IsFolder)
            {
                var settled = ActiveCursorOwns(mappingId)
                              && _activeCursor?.SettledFolders.Contains(rel, StringComparer.Ordinal) == true
                              && !string.Equals(
                                  rel,
                                  SyncPathUtil.Normalize(_activeCursor.RelativePath),
                                  StringComparison.Ordinal);
                children.Add((meta.RemoteId, rel, settled));
            }
        }
    }

    private void PersistWalkListing(string mappingId, RemoteLocated located)
    {
        var rel = SyncPathUtil.Normalize(located.RelativePath);
        var existing = _store.GetAll(mappingId)
            .FirstOrDefault(m =>
                SyncPathUtil.Normalize(m.RelativePath) == rel
                || m.RemoteId == located.Entry.Id);
        if (existing != null)
        {
            if (existing.RemoteId == Guid.Empty)
            {
                existing.RemoteId = located.Entry.Id;
                existing.ParentRemoteId = located.Entry.ParentId;
                existing.IsFolder = located.Entry.IsFolder;
                _store.Upsert(existing);
            }

            return;
        }

        if (_store.Tombstones.Contains(mappingId, rel, located.Entry.Id)
            || _store.Tombstones.IsUnderTombstone(mappingId, rel))
            return;

        var mapping = _activityMapping != null
            && string.Equals(_activityMapping.Id, mappingId, StringComparison.OrdinalIgnoreCase)
            ? _activityMapping
            : _reconcileMappings?.FirstOrDefault(m =>
                string.Equals(m.Id, mappingId, StringComparison.OrdinalIgnoreCase));
        var localMissing = true;
        if (mapping != null)
        {
            var full = ToFull(mapping.LocalRootPath, rel);
            localMissing = located.Entry.IsFolder ? !Directory.Exists(full) : !File.Exists(full);
        }

        // Never-landed Cloud-only folders stay unbound here so ApplyRemote Added can mkdir.
        // Binding them as present Synced made NDR1 treat first-materialize as a delete.
        if (located.Entry.IsFolder && localMissing)
            return;

        _store.Upsert(new SyncItemMeta
        {
            MappingId = mappingId,
            RemoteId = located.Entry.Id,
            ParentRemoteId = located.Entry.ParentId,
            RelativePath = rel,
            IsFolder = located.Entry.IsFolder,
            SizeBytes = located.Entry.SizeBytes ?? 0,
            ContentHash = "",
            RemoteUpdateTime = located.Entry.UpdateTime,
            SyncPhase = localMissing
                ? CloudItemSyncStatus.PhaseTransferring
                : CloudItemSyncStatus.PhaseSynced
        });
    }

    private void ReconstructRemoteFromStore(SyncMappingInfo mapping, List<RemoteLocated> outList)
    {
        foreach (var meta in _store.GetAll(mapping.Id))
        {
            if (meta.RemoteId == Guid.Empty)
                continue;
            var rel = SyncPathUtil.Normalize(meta.RelativePath);
            outList.Add(new RemoteLocated
            {
                Entry = new RemoteEntryInfo
                {
                    Id = meta.RemoteId,
                    ParentId = meta.ParentRemoteId,
                    Name = SyncPathUtil.NameOf(rel),
                    IsFolder = meta.IsFolder,
                    SizeBytes = meta.SizeBytes,
                    UpdateTime = meta.RemoteUpdateTime
                },
                MappingId = mapping.Id,
                RelativePath = rel
            });
        }
    }

    private bool ShouldSkipSettledItem(string mappingId, string relativePath)
    {
        if (!ActiveCursorOwns(mappingId))
            return false;
        if (_activeCursor is not { Complete: false })
            return false;
        if (_activeCursor.Step != MappedSyncPipelineStep.FileBytes)
            return false;
        var path = SyncPathUtil.Normalize(relativePath);
        return _activeCursor.SettledItems.Contains(path, StringComparer.Ordinal);
    }

    /// <summary>
    /// Persist FileBytes relativePath so LastWrite follows live folder visits.
    /// Drop a cursor item that is not under that live nest.
    /// </summary>
    private void PersistFileBytesWalkCursor(string mappingId, string? relativePath)
    {
        if (!ActiveCursorOwns(mappingId))
            return;
        var path = SyncPathUtil.Normalize(relativePath ?? "");
        _activeCursor!.Step = MappedSyncPipelineStep.FileBytes;
        _activeCursor.RelativePath = path;
        if (!ItemStaysUnderRelativePath(_activeCursor.Item, path))
            _activeCursor.Item = "";
        PersistActiveCursor();
    }

    private static bool ItemStaysUnderRelativePath(string? item, string relativePath)
    {
        if (string.IsNullOrEmpty(item) || string.IsNullOrEmpty(relativePath))
            return true;
        var current = SyncPathUtil.Normalize(item);
        return current.Equals(relativePath, StringComparison.Ordinal)
               || current.StartsWith(relativePath + "/", StringComparison.Ordinal);
    }

    private void MarkItemEntered(string mappingId, string relativePath)
    {
        if (!ActiveCursorOwns(mappingId))
            return;
        var path = SyncPathUtil.Normalize(relativePath);
        _activeCursor!.Step = MappedSyncPipelineStep.FileBytes;
        _activeCursor.Item = path;
        _activeCursor.RelativePath = SyncPathUtil.ParentOf(path);
        PersistActiveCursor();
    }

    private void MarkItemSettled(string mappingId, string relativePath)
    {
        if (!ActiveCursorOwns(mappingId))
            return;
        var path = SyncPathUtil.Normalize(relativePath);
        if (!_activeCursor!.SettledItems.Contains(path, StringComparer.Ordinal))
            _activeCursor.SettledItems.Add(path);
        PersistActiveCursor();
    }

    private void CompleteRootCursor(string mappingId)
    {
        _resumeStore.Clear(mappingId);
        if (_activeCursor != null && _activeCursor.MappingId == mappingId)
            _activeCursor = null;
    }
}

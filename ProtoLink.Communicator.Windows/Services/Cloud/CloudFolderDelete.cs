using ProtoLink.Communicator.Windows.Core;

namespace ProtoLink.Communicator.Windows.Services;

/// <summary>
/// E10 / BF1-R Cloud folder delete — small trees use <strong>single-root</strong>
/// <c>DeleteEntity</c> (Api cascade). MyNotesFolder-class known subtrees use
/// <see cref="DeleteKnownSubtreeProgressiveAsync"/> so each call stays under interactive
/// HttpClient timeout with Cancel + progress. Local Soft Ready / listing meta / tombstones
/// are purged from known UI/cache ids. Recursive HTTP-list helper remains for offline unit
/// tests only. Mirrors Android <c>CloudFolderDelete</c>.
/// </summary>
public static class CloudFolderDelete
{
    public readonly record struct ChildRef(Guid Id, string? Code, Guid? TypeEntityId = null);

    /// <summary>Quiet chrome after Api + local purge (Win EN; Android/web localize).</summary>
    public const string DeletedStatus = "Deleted";

    /// <summary>
    /// UI treats delete complete when Api succeeded and known local ids are purged.
    /// Soft Ready poll, GetEntities refresh, Sync idle, and mirror IO must not gate Done.
    /// </summary>
    public static bool IsUiComplete(bool apiSucceeded, bool localKnownIdsPurged) =>
        apiSucceeded && localKnownIdsPurged;

    /// <summary>
    /// Work that may run after chrome Done (must not be awaited on the delete UI path).
    /// </summary>
    public static bool IsBackgroundAfterUiComplete(string work) =>
        work is "CancelAndWaitIdle"
            or "DeleteLocalMirror"
            or "LoadCurrent"
            or "RefreshFolderTree"
            or "SoftReady"
            or "HydrateListingValues";

    /// <summary>
    /// Production delete (small trees): one DeleteEntity on <paramref name="rootId"/>; Api cascade
    /// owns the Cloud subtree. Adds <paramref name="rootId"/> to <paramref name="deletedIds"/>.
    /// Fail-closed: if delete throws, caller must not pretend gone / soft-hide locally alone.
    /// Large trees: prefer <see cref="DeleteKnownSubtreeProgressiveAsync"/> (BF1-R).
    /// </summary>
    public static async Task DeleteSingleRootAsync(
        Guid rootId,
        Func<Guid, Task> deleteEntity,
        ICollection<Guid>? deletedIds = null)
    {
        await deleteEntity(rootId).ConfigureAwait(false);
        deletedIds?.Add(rootId);
    }

    /// <summary>
    /// BF1-R MyNotesFolder-scale delete: leaf-first DeleteEntity over <em>known</em> local
    /// subtree (no GetEntities walk). Each call stays under interactive HttpClient timeout;
    /// Api cascade on folders only covers leftover remote-only kids. Progress + Cancel between items.
    /// </summary>
    public static async Task DeleteKnownSubtreeProgressiveAsync(
        Guid rootId,
        Func<Guid, IEnumerable<ChildRef>> knownChildren,
        Func<Guid, CancellationToken, Task> deleteEntity,
        ICollection<Guid>? deletedIds = null,
        Action<int, int>? reportProgress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(knownChildren);
        ArgumentNullException.ThrowIfNull(deleteEntity);

        var order = BuildLeafFirstKnownOrder(rootId, knownChildren);
        var total = order.Count;
        var done = 0;
        reportProgress?.Invoke(done, total);

        foreach (var id in order)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await deleteEntity(id, cancellationToken).ConfigureAwait(false);
            deletedIds?.Add(id);
            done++;
            reportProgress?.Invoke(done, total);
        }
    }

    /// <summary>
    /// Leaf-first order from local known children only (files before nested folders before parent).
    /// </summary>
    public static IReadOnlyList<Guid> BuildLeafFirstKnownOrder(
        Guid rootId,
        Func<Guid, IEnumerable<ChildRef>> knownChildren)
    {
        ArgumentNullException.ThrowIfNull(knownChildren);

        var order = new List<Guid>();
        var visiting = new HashSet<Guid>();

        void Walk(Guid nodeId)
        {
            if (!visiting.Add(nodeId)) return;

            IEnumerable<ChildRef> kids;
            try { kids = knownChildren(nodeId) ?? Array.Empty<ChildRef>(); }
            catch { kids = Array.Empty<ChildRef>(); }

            var files = new List<Guid>();
            var folders = new List<Guid>();
            foreach (var c in kids)
            {
                if (c.Id == Guid.Empty || c.Id == nodeId) continue;
                if (CloudEntityClassify.IsFile(c.TypeEntityId, c.Code))
                    files.Add(c.Id);
                else if (CloudEntityClassify.IsFolder(c.TypeEntityId, c.Code))
                    folders.Add(c.Id);
            }

            foreach (var fileId in files)
            {
                if (visiting.Add(fileId))
                    order.Add(fileId);
            }

            foreach (var folderId in folders)
                Walk(folderId);

            order.Add(nodeId);
        }

        Walk(rootId);
        return order;
    }

    /// <summary>
    /// BFS over <em>local</em> known children (folder-tree cache / sync-meta / listing) —
    /// no HTTP. Collects folder + file ids under <paramref name="rootId"/> into
    /// <paramref name="into"/> (includes root). Used after single-root DeleteEntity to
    /// purge Soft Ready / disk cache / tombstones without re-walking the Api.
    /// </summary>
    public static void CollectKnownSubtreeIds(
        Guid rootId,
        Func<Guid, IEnumerable<ChildRef>> knownChildren,
        ICollection<Guid> into)
    {
        ArgumentNullException.ThrowIfNull(knownChildren);
        ArgumentNullException.ThrowIfNull(into);

        var seen = new HashSet<Guid>();
        var queue = new Queue<Guid>();

        void Remember(Guid id)
        {
            if (!seen.Add(id)) return;
            into.Add(id);
        }

        Remember(rootId);
        queue.Enqueue(rootId);

        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            IEnumerable<ChildRef> kids;
            try { kids = knownChildren(parent) ?? Array.Empty<ChildRef>(); }
            catch { continue; }

            foreach (var c in kids)
            {
                if (c.Id == Guid.Empty || c.Id == parent)
                    continue;
                if (!seen.Add(c.Id))
                    continue;
                into.Add(c.Id);
                if (CloudEntityClassify.IsFolder(c.TypeEntityId, c.Code))
                    queue.Enqueue(c.Id);
            }
        }
    }

    /// <summary>
    /// Offline unit-test helper only — leaf-first recursive DeleteEntity.
    /// <strong>Do not</strong> call from UI delete or Sync ApplyLocal (Api cascade +
    /// <see cref="DeleteSingleRootAsync"/> is the production path; N+1 recurse is too slow).
    /// </summary>
    public static async Task DeleteFolderRecursiveAsync(
        Guid folderId,
        Func<Guid, Task<IReadOnlyList<ChildRef>>> listChildren,
        Func<Guid, Task> deleteEntity,
        ICollection<Guid>? deletedIds = null)
    {
        var children = await listChildren(folderId).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Cloud folder delete listing returned null under {folderId:D}; aborting to avoid promote.");

        foreach (var c in children)
        {
            if (c.Id == folderId)
                continue;

            if (CloudEntityClassify.IsFile(c.TypeEntityId, c.Code))
            {
                await deleteEntity(c.Id).ConfigureAwait(false);
                deletedIds?.Add(c.Id);
            }
            else if (CloudEntityClassify.IsFolder(c.TypeEntityId, c.Code))
            {
                await DeleteFolderRecursiveAsync(c.Id, listChildren, deleteEntity, deletedIds)
                    .ConfigureAwait(false);
            }
        }

        await deleteEntity(folderId).ConfigureAwait(false);
        deletedIds?.Add(folderId);
    }
}

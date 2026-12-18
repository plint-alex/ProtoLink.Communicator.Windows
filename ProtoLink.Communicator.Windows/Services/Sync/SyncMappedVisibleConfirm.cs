using ProtoLink.Communicator.Windows.Services;

namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// Ordinary Sync listing-miss guard: parent GetEntities can omit a still-visible Cloud kid.
/// Default GetEntities by id hides DeleteEntity rows, so a returned id is still Cloud-visible.
/// </summary>
internal static class SyncMappedVisibleConfirm
{
    public static async Task<HashSet<Guid>> LoadVisibleIdsAsync(
        CloudApiService api,
        IEnumerable<Guid> ids,
        CancellationToken ct)
    {
        var visible = new HashSet<Guid>();
        var list = ids.Where(id => id != Guid.Empty).Distinct().ToList();
        for (var i = 0; i < list.Count; i += CloudApiService.GetEntitiesPageSize)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = list.Skip(i).Take(CloudApiService.GetEntitiesPageSize).ToArray();
            if (chunk.Length == 0) continue;
            var rows = await api.GetEntitiesByIdsAsync(chunk, includeValues: false).ConfigureAwait(false);
            foreach (var row in rows)
                visible.Add(row.Id);
        }

        return visible;
    }
}

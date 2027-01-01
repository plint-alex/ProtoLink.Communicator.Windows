using System.Collections.ObjectModel;

namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// FTI1 / AT-FTI1-2: patch a painted Folders tree by id. Unchanged ids keep their
/// existing row instance; only insert / remove / move changed children.
/// </summary>
public static class FolderTreeRowPatch
{
    public static void ReconcileById<T>(
        IList<T> painted,
        IReadOnlyList<Guid> nextIds,
        Func<T, Guid> idOf,
        Func<Guid, T> create)
    {
        ArgumentNullException.ThrowIfNull(painted);
        ArgumentNullException.ThrowIfNull(nextIds);
        ArgumentNullException.ThrowIfNull(idOf);
        ArgumentNullException.ThrowIfNull(create);

        var keep = new HashSet<Guid>(nextIds);
        for (var i = painted.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(idOf(painted[i])))
                painted.RemoveAt(i);
        }

        for (var i = 0; i < nextIds.Count; i++)
        {
            var id = nextIds[i];
            if (i < painted.Count && idOf(painted[i]) == id)
                continue;

            var found = -1;
            for (var j = i + 1; j < painted.Count; j++)
            {
                if (idOf(painted[j]) != id) continue;
                found = j;
                break;
            }

            if (found >= 0)
                Move(painted, found, i);
            else
                painted.Insert(i, create(id));
        }

        while (painted.Count > nextIds.Count)
            painted.RemoveAt(painted.Count - 1);
    }

    private static void Move<T>(IList<T> painted, int from, int to)
    {
        if (from == to) return;
        if (painted is ObservableCollection<T> observed)
        {
            observed.Move(from, to);
            return;
        }

        var item = painted[from];
        painted.RemoveAt(from);
        painted.Insert(to, item);
    }
}

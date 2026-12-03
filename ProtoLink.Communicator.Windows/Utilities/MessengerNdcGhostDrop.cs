namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NDC1 client ghost drop — after successful Prefer Api chats, remove local group Chats rows
/// whose ConversationGroupId is omitted (CACHE1/REHYD1 spirit beyond leave-only).
/// Soft-fail Prefer Api must not call this with an empty authority set invented locally.
/// </summary>
public static class MessengerNdcGhostDrop
{
    /// <summary>
    /// Keep peers unchanged; keep only groups present in <paramref name="apiGroupIds"/>.
    /// Empty <paramref name="apiGroupIds"/> after a successful Prefer Api fetch drops all local groups.
    /// </summary>
    public static IReadOnlyList<T> DropOmittedGroups<T>(
        IEnumerable<T> contacts,
        IEnumerable<Guid> apiGroupIds,
        Func<T, bool> isGroup,
        Func<T, Guid> idOf)
    {
        var keep = apiGroupIds.Where(g => g != Guid.Empty).ToHashSet();
        return contacts.Where(row => !isGroup(row) || keep.Contains(idOf(row))).ToList();
    }

    /// <summary>Group ids present locally but omitted by Prefer Api (for disk message wipe).</summary>
    public static IReadOnlyList<Guid> OmittedGroupIds<T>(
        IEnumerable<T> contacts,
        IEnumerable<Guid> apiGroupIds,
        Func<T, bool> isGroup,
        Func<T, Guid> idOf)
    {
        var keep = apiGroupIds.Where(g => g != Guid.Empty).ToHashSet();
        return contacts
            .Where(isGroup)
            .Select(idOf)
            .Where(id => id != Guid.Empty && !keep.Contains(id))
            .Distinct()
            .ToList();
    }

    public static bool IsSelectedGroupDropped(
        Guid? selectedId,
        bool selectedIsGroup,
        IEnumerable<Guid> apiGroupIds)
    {
        if (!selectedIsGroup || selectedId is not Guid id || id == Guid.Empty)
            return false;
        var keep = apiGroupIds.Where(g => g != Guid.Empty).ToHashSet();
        return !keep.Contains(id);
    }
}

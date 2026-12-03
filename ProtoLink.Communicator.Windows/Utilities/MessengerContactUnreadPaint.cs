using ProtoLink.Communicator.Windows.ViewModels;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Preserve Chats <see cref="Contact.UnreadCount"/> across list rebuilds (UN1 AT-UN-1/2/6).
/// FAIL_CLASS UNREAD_BADGE_PAINT_ZERO: Enrich / bag swap replaced <see cref="Contact"/> rows at 0
/// after <c>RefreshUnreadFromServerAsync</c> had already painted honest counts.
/// </summary>
public static class MessengerContactUnreadPaint
{
    public static Dictionary<(Guid Id, bool IsGroup), int> Snapshot(IEnumerable<Contact> contacts)
    {
        var map = new Dictionary<(Guid, bool), int>();
        if (contacts == null) return map;
        foreach (var c in contacts)
        {
            if (c == null || c.Id == Guid.Empty) continue;
            map[(c.Id, c.IsGroup)] = c.UnreadCount;
        }

        return map;
    }

    public static int Lookup(
        IReadOnlyDictionary<(Guid Id, bool IsGroup), int>? priorUnread,
        Guid id,
        bool isGroup)
    {
        if (priorUnread == null) return 0;
        return priorUnread.TryGetValue((id, isGroup), out var n) && n > 0 ? n : 0;
    }

    public static Contact Create(
        Guid id,
        string name,
        bool isGroup,
        IReadOnlyDictionary<(Guid Id, bool IsGroup), int>? priorUnread = null)
        => new()
        {
            Id = id,
            Name = name ?? string.Empty,
            IsGroup = isGroup,
            UnreadCount = Lookup(priorUnread, id, isGroup)
        };

    public static Contact CloneWithName(Contact existing, string name)
        => new()
        {
            Id = existing.Id,
            Name = name ?? string.Empty,
            IsGroup = existing.IsGroup,
            UnreadCount = existing.UnreadCount
        };
}

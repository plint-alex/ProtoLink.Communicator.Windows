namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NFR-GRAPH-CHATS1 / MGC1: Chats selection is XOR peer|group — never both, never ConversationUserIds&gt;2.
/// </summary>
public static class MessengerConversationScope
{
    public const string KindPeer = "peer";
    public const string KindGroup = "group";

    /// <summary>1 id for self-chat; 2 ids for a pair (order does not matter to the API).</summary>
    public static Guid[] BuildConversationUserIds(Guid myUserId, Guid partnerUserId) =>
        myUserId == partnerUserId
            ? new[] { myUserId }
            : new[] { myUserId, partnerUserId };

    /// <summary>True when exactly one of peer / group is set (CHATS1 XOR).</summary>
    public static bool IsValidXorSelection(Guid? partnerUserId, Guid? conversationGroupId)
    {
        var hasPeer = partnerUserId is Guid p && p != Guid.Empty;
        var hasGroup = conversationGroupId is Guid g && g != Guid.Empty;
        return hasPeer != hasGroup;
    }

    public static bool IsGroupKind(string? kind) =>
        string.Equals(kind, KindGroup, StringComparison.OrdinalIgnoreCase);

    public static bool IsPeerKind(string? kind) =>
        string.Equals(kind, KindPeer, StringComparison.OrdinalIgnoreCase)
        || string.IsNullOrWhiteSpace(kind);

    /// <summary>
    /// Disk/cache namespace token so group ids never share 1:1 partner message files (CHATS1 XOR).
    /// Peer keeps historical <c>messages-{owner}-{partner}</c>; groups use <c>messages-group-…</c>.
    /// </summary>
    public static string MessagesDiskFileName(Guid ownerUserId, bool isGroup, Guid conversationId) =>
        isGroup
            ? $"messages-group-{ownerUserId:N}-{conversationId:N}.json"
            : $"messages-{ownerUserId:N}-{conversationId:N}.json";
}

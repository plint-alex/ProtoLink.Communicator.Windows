using ProtoLink.Communicator.Windows.Models;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NFR-GRAPH-MGC-RR1 unread derivation for group Chats badges: shared MessagesToGroup message,
/// current member, not sender, no reader-scoped <c>status:read</c> for U. Local open watermark
/// may accelerate UI clear but must not become a lasting dual unread ledger.
/// </summary>
public static class MessengerGroupUnread
{
    public static bool TryResolveGroupReceiver(string? receiver, IReadOnlyCollection<Guid> knownGroupIds, out Guid groupId)
    {
        groupId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(receiver) || knownGroupIds.Count == 0)
            return false;
        if (!Guid.TryParse(receiver, out var parsed) || parsed == Guid.Empty)
            return false;
        if (!knownGroupIds.Contains(parsed))
            return false;
        groupId = parsed;
        return true;
    }

    public static bool CountsAsUnreadForReader(
        Guid readerUserId,
        string? sender,
        IEnumerable<EntityValue>? values,
        DateTime messageUtc,
        DateTime openedUtc)
    {
        if (readerUserId == Guid.Empty) return false;
        if (string.IsNullOrWhiteSpace(sender) || !Guid.TryParse(sender, out var senderId))
            return false;
        if (senderId == readerUserId) return false;
        if (MessengerReadReceiptPersist.HasReaderScopedStatusRead(values, readerUserId))
            return false;
        return messageUtc > openedUtc;
    }
}

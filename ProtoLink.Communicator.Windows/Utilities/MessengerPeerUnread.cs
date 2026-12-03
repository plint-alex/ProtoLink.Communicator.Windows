using ProtoLink.Communicator.Windows.Models;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// 1:1 Chats unread derivation for conversation-scoped GetEntities (UN1 AT-UN-1).
/// Prod <c>parentIds:[MESSAGE]</c> alone returns [] / misses live rows — callers must fetch
/// with <c>ConversationUserIds</c> per peer (same FAIL_CLASS as Android 1.1.12 / web AT-UN-7).
/// CONV1 messages often omit <c>sender:</c>/<c>receiver:</c> StringValues — use <c>UserWhoCreatedId</c>.
/// </summary>
public static class MessengerPeerUnread
{
    /// <summary>Per-peer badge page; keep below global 5000 scan.</summary>
    public const int BadgePageTake = 500;

    public static string? ResolveSender(IEnumerable<EntityValue>? values, Guid? userWhoCreatedId)
    {
        if (values != null)
        {
            foreach (var ev in values)
            {
                if (!string.Equals(ev.Type, "StringValue", StringComparison.OrdinalIgnoreCase))
                    continue;
                var s = ev.Value?.ToString()?.Trim();
                if (string.IsNullOrEmpty(s)) continue;
                if (s.StartsWith("sender:", StringComparison.OrdinalIgnoreCase))
                {
                    var id = s.Substring("sender:".Length).Trim();
                    if (id.Length > 0) return id;
                }
            }
        }

        if (userWhoCreatedId is Guid g && g != Guid.Empty)
            return g.ToString("D");
        return null;
    }

    public static string? ResolveReceiver(IEnumerable<EntityValue>? values)
    {
        if (values == null) return null;
        foreach (var ev in values)
        {
            if (!string.Equals(ev.Type, "StringValue", StringComparison.OrdinalIgnoreCase))
                continue;
            var s = ev.Value?.ToString()?.Trim();
            if (string.IsNullOrEmpty(s)) continue;
            if (s.StartsWith("receiver:", StringComparison.OrdinalIgnoreCase))
            {
                var id = s.Substring("receiver:".Length).Trim();
                if (id.Length > 0) return id;
            }
        }

        return null;
    }

    /// <summary>
    /// Inbound from <paramref name="peerUserId"/> to me, no durable <c>status:read</c>, after local open watermark.
    /// When <c>receiver:</c> is absent (CONV1), conversation scope implies the peer thread.
    /// </summary>
    public static bool CountsAsUnread1to1(
        Guid myUserId,
        Guid peerUserId,
        string? sender,
        string? receiver,
        bool hasStatusRead,
        DateTime stampUtc,
        DateTime openedUtc)
    {
        if (myUserId == Guid.Empty || peerUserId == Guid.Empty) return false;
        if (string.IsNullOrWhiteSpace(sender)) return false;
        if (!Guid.TryParse(sender, out var senderId) || senderId == Guid.Empty) return false;
        if (senderId == myUserId) return false;
        if (senderId != peerUserId) return false;
        if (!string.IsNullOrWhiteSpace(receiver)
            && (!Guid.TryParse(receiver, out var receiverId) || receiverId != myUserId))
            return false;
        if (hasStatusRead) return false;
        return stampUtc > openedUtc;
    }

    public static int CountUnreadInPeerConversation(
        IEnumerable<GetEntitiesResult>? messages,
        Guid myUserId,
        Guid peerUserId,
        DateTime openedUtc,
        Func<DateTime, DateTime> normalizeUtc)
    {
        if (messages == null) return 0;
        var n = 0;
        foreach (var msg in messages)
        {
            var sender = ResolveSender(msg.Values, msg.UserWhoCreatedId);
            var receiver = ResolveReceiver(msg.Values);
            var stamp = ResolveStampUtc(msg, normalizeUtc);
            if (CountsAsUnread1to1(
                    myUserId,
                    peerUserId,
                    sender,
                    receiver,
                    MessengerReadReceiptPersist.HasStatusRead(msg.Values),
                    stamp,
                    openedUtc))
            {
                n++;
            }
        }

        return n;
    }

    /// <summary>
    /// Prefer entity CreationTime; fall back to DateTimeValue in the message bag (CONV1).
    /// </summary>
    public static DateTime ResolveStampUtc(
        GetEntitiesResult msg,
        Func<DateTime, DateTime> normalizeUtc)
    {
        var created = normalizeUtc(msg.CreationTime);
        if (created != default) return created;
        if (msg.Values == null) return default;
        foreach (var ev in msg.Values)
        {
            if (!string.Equals(ev.Type, "DateTimeValue", StringComparison.OrdinalIgnoreCase))
                continue;
            if (ev.Value is DateTime dt) return normalizeUtc(dt);
            var s = ev.Value?.ToString();
            if (string.IsNullOrWhiteSpace(s)) continue;
            if (DateTime.TryParse(
                    s,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind,
                    out var parsed))
                return normalizeUtc(parsed);
        }

        return default;
    }
}

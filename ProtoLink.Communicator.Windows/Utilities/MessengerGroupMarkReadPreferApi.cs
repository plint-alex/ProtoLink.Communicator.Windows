namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NFR-API-MGC-RR1 Prefer Api Soft receipts paths — clients call these; never invent ParentIds
/// or pairwise 1:1 receipt fan-out for group mark-read. Also Prefer unread GET for Chats badges.
/// </summary>
public static class MessengerGroupMarkReadPreferApi
{
    public const string BatchReadPathFormat = "api/Messenger/groups/{0}/messages/read";
    public const string SingleReadPathFormat = "api/Messenger/messages/{0}/read";
    public const string UnreadPathFormat = "api/Messenger/groups/{0}/unread";

    public static string BuildBatchReadPath(Guid conversationGroupId)
        => string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            BatchReadPathFormat,
            conversationGroupId.ToString("D"));

    public static string BuildSingleReadPath(Guid messageId)
        => string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            SingleReadPathFormat,
            messageId.ToString("D"));

    public static string BuildUnreadPath(Guid conversationGroupId)
        => string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            UnreadPathFormat,
            conversationGroupId.ToString("D"));

    /// <summary>Parse Prefer Api unread JSON body (<c>unreadCount</c>); unknown shape → 0.</summary>
    public static int ParseUnreadCount(System.Text.Json.JsonElement root)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return 0;
        if (!root.TryGetProperty("unreadCount", out var n)
            && !root.TryGetProperty("UnreadCount", out n))
            return 0;
        if (n.ValueKind == System.Text.Json.JsonValueKind.Number && n.TryGetInt32(out var i))
            return i < 0 ? 0 : i;
        if (n.ValueKind == System.Text.Json.JsonValueKind.String
            && int.TryParse(n.GetString(), out var parsed))
            return parsed < 0 ? 0 : parsed;
        return 0;
    }

    public static object BuildBatchBody(IEnumerable<Guid> messageIds)
        => new
        {
            messageIds = messageIds
                .Where(id => id != Guid.Empty)
                .Distinct()
                .Select(id => id.ToString("D"))
                .ToArray()
        };

    public static object BuildSingleBody(Guid conversationGroupId)
        => new { conversationGroupId = conversationGroupId.ToString("D") };
}

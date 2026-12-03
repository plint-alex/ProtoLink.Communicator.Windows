using System.Text.Json;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Prefer Api <c>GET /api/Messenger/chats</c> row DTO (NFR-GRAPH-CHATS1 PeerRows ∪ GroupRows).
/// </summary>
public static class MessengerChatsUnion
{
    public const string ChatsPath = "api/Messenger/chats";

    public sealed record ChatRow(string Kind, Guid? PartnerUserId, Guid? ConversationGroupId, string Title);

    public static IReadOnlyList<ChatRow> ParseRows(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return Array.Empty<ChatRow>();

        var rows = new List<ChatRow>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            var kind = ReadString(el, "kind") ?? ReadString(el, "Kind") ?? string.Empty;
            var title = ReadString(el, "title") ?? ReadString(el, "Title") ?? string.Empty;
            var partner = ReadGuid(el, "partnerUserId") ?? ReadGuid(el, "PartnerUserId");
            var group = ReadGuid(el, "conversationGroupId") ?? ReadGuid(el, "ConversationGroupId");

            if (MessengerConversationScope.IsGroupKind(kind))
            {
                if (group is not Guid g || g == Guid.Empty) continue;
                if (!MessengerConversationScope.IsValidXorSelection(null, g)) continue;
                rows.Add(new ChatRow(MessengerConversationScope.KindGroup, null, g, title));
                continue;
            }

            if (MessengerConversationScope.IsPeerKind(kind))
            {
                if (partner is not Guid p || p == Guid.Empty) continue;
                if (!MessengerConversationScope.IsValidXorSelection(p, null)) continue;
                rows.Add(new ChatRow(MessengerConversationScope.KindPeer, p, null, title));
            }
        }

        return rows;
    }

    /// <summary>Group rows only — peers stay on UserContacts bag path for prefer-online reconcile.</summary>
    public static IReadOnlyList<ChatRow> GroupRowsOnly(IEnumerable<ChatRow> rows) =>
        rows.Where(r => MessengerConversationScope.IsGroupKind(r.Kind)).ToList();

    private static string? ReadString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;

    private static Guid? ReadGuid(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var p)) return null;
        if (p.ValueKind == JsonValueKind.String
            && Guid.TryParse(p.GetString(), out var fromStr)
            && fromStr != Guid.Empty)
            return fromStr;
        if (p.ValueKind == JsonValueKind.Null || p.ValueKind == JsonValueKind.Undefined)
            return null;
        if (p.TryGetGuid(out var g) && g != Guid.Empty)
            return g;
        return null;
    }
}

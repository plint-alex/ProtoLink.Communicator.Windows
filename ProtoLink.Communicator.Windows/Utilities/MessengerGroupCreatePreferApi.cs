using System.Text.Json;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NDC1 Prefer Api CreateGroup — clients POST here only; never invent ParentIds / SoftHide recreate.
/// Api MinMembers=3 including caller → UI must pick ≥2 other contacts + non-empty title.
/// </summary>
public static class MessengerGroupCreatePreferApi
{
    public const string CreatePath = "api/Messenger/groups";
    public const int MinOtherMembers = 2;

    public sealed record CreateResult(Guid GroupId, string Title, bool Reused);

    public static bool CanSubmit(IEnumerable<Guid> otherMemberIds, string? title)
    {
        var others = DistinctValidIds(otherMemberIds);
        return others.Count >= MinOtherMembers && !string.IsNullOrWhiteSpace(title);
    }

    /// <summary>Caller-included membership list for Prefer Api body (order-insensitive on server).</summary>
    public static IReadOnlyList<Guid> MemberUserIdsForRequest(
        Guid selfUserId,
        IEnumerable<Guid> otherMemberIds)
    {
        if (selfUserId == Guid.Empty)
            throw new ArgumentException("selfUserId required", nameof(selfUserId));
        var others = DistinctValidIds(otherMemberIds)
            .Where(id => id != selfUserId)
            .ToList();
        if (others.Count < MinOtherMembers)
            throw new ArgumentException(
                $"CreateGroup needs ≥{MinOtherMembers} other contacts",
                nameof(otherMemberIds));
        return new[] { selfUserId }.Concat(others).Distinct().ToList();
    }

    public static CreateResult? ParseCreateResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        var obj = doc.RootElement;
        var groupId = ReadGuid(obj, "groupId")
            ?? ReadGuid(obj, "GroupId")
            ?? ReadGuid(obj, "conversationGroupId")
            ?? ReadGuid(obj, "ConversationGroupId");
        if (groupId is not Guid g || g == Guid.Empty)
            return null;
        var title = ReadString(obj, "title") ?? ReadString(obj, "Title") ?? string.Empty;
        var reused = ReadBool(obj, "reused") || ReadBool(obj, "Reused");
        return new CreateResult(g, title, reused);
    }

    private static List<Guid> DistinctValidIds(IEnumerable<Guid> ids) =>
        ids.Where(id => id != Guid.Empty).Distinct().ToList();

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
        if (p.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        if (p.TryGetGuid(out var g) && g != Guid.Empty)
            return g;
        return null;
    }

    private static bool ReadBool(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var p)) return false;
        return p.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(p.GetString(), out var b) && b,
            _ => false
        };
    }
}

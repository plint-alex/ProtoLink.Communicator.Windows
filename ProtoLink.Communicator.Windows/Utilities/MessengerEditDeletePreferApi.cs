using System.Text.Json;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NFR-API-MSG-MED1 / M15 — Prefer Api edit + soft-delete only.
/// SoftHide / raw UpdateEntity / invent ParentIds / Cloud revoke are rejected as lasting paths.
/// </summary>
public static class MessengerEditDeletePreferApi
{
    public const string EditPathFormat = "api/Messenger/messages/{0}";
    public const string DeletePathFormat = "api/Messenger/messages/{0}/delete";
    public const string EditedPrefix = "edited:";
    public const string StatusDeleted = "status:deleted";

    public static string BuildEditPath(Guid messageId)
    {
        if (messageId == Guid.Empty)
            throw new ArgumentException("messageId required", nameof(messageId));
        return string.Format(EditPathFormat, messageId.ToString("D"));
    }

    public static string BuildDeletePath(Guid messageId)
    {
        if (messageId == Guid.Empty)
            throw new ArgumentException("messageId required", nameof(messageId));
        return string.Format(DeletePathFormat, messageId.ToString("D"));
    }

    public static object BuildEditBody(string? bodyText) => new { bodyText = bodyText ?? string.Empty };

    /// <summary>Lasting edit/delete must call Prefer Api; SoftHide-as-delete is forbidden.</summary>
    public static bool IsSoftHideDeleteAllowed() => false;

    /// <summary>Lasting edit/delete must not use raw client UpdateEntity.</summary>
    public static bool IsRawUpdateEntityEditDeleteAllowed() => false;

    /// <summary>Clients must not invent ParentIds as lasting edit/delete.</summary>
    public static bool IsClientParentIdsEditDeleteAllowed() => false;

    /// <summary>
    /// FE menu gate: sender when <paramref name="isFromMe"/> (sender: / UserWhoCreatedId)
    /// and message is lasting, not deleted, not a date chip.
    /// </summary>
    public static bool CanSenderMutate(
        bool isFromMe,
        bool isDateSeparator,
        bool isDeleted,
        Guid entityId) =>
        isFromMe
        && !isDateSeparator
        && !isDeleted
        && entityId != Guid.Empty;

    /// <summary>
    /// AT-MED-10: text-only cannot save whitespace-only; attachment caption may be empty.
    /// </summary>
    public static bool CanSaveEditedBody(string? bodyText, int attachmentCount)
    {
        if (attachmentCount > 0) return true;
        return !string.IsNullOrWhiteSpace(bodyText);
    }

    public static bool IsStatusDeleted(string? value) =>
        string.Equals(value, StatusDeleted, StringComparison.OrdinalIgnoreCase);

    public static bool TryParseEditedAt(string? value, out DateTimeOffset editedAt)
    {
        editedAt = default;
        if (string.IsNullOrEmpty(value) || !value.StartsWith(EditedPrefix, StringComparison.Ordinal))
            return false;
        var raw = value.AsSpan(EditedPrefix.Length);
        return DateTimeOffset.TryParse(
            raw,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind,
            out editedAt);
    }

    public static (Guid MessageId, DateTimeOffset? EditedAt)? ParseEditResponse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!TryReadGuid(root, "messageId", "MessageId", out var messageId) || messageId == Guid.Empty)
                return null;
            DateTimeOffset? editedAt = null;
            if (TryReadString(root, "editedAt", "EditedAt", out var editedRaw)
                && DateTimeOffset.TryParse(
                    editedRaw,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind,
                    out var parsed))
                editedAt = parsed;
            return (messageId, editedAt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static (Guid MessageId, bool Deleted)? ParseDeleteResponse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!TryReadGuid(root, "messageId", "MessageId", out var messageId) || messageId == Guid.Empty)
                return null;
            var deleted = true;
            if (root.TryGetProperty("deleted", out var d) || root.TryGetProperty("Deleted", out d))
            {
                deleted = d.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => true
                };
            }

            return (messageId, deleted);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryReadGuid(JsonElement root, string camel, string pascal, out Guid id)
    {
        id = Guid.Empty;
        if (!TryReadString(root, camel, pascal, out var raw)) return false;
        return Guid.TryParse(raw, out id);
    }

    private static bool TryReadString(JsonElement root, string camel, string pascal, out string value)
    {
        value = "";
        if (root.TryGetProperty(camel, out var el) || root.TryGetProperty(pascal, out el))
        {
            value = el.GetString() ?? "";
            return !string.IsNullOrWhiteSpace(value);
        }

        return false;
    }
}

using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Safe durable mark-read: rewrite the full current value set + <c>status:read</c> via UpdateEntity.
/// Never call AddValue(status:read) alone — Api AddValuesInOneVersionAsync stores only supplied values.
/// </summary>
public static class MessengerReadReceiptPersist
{
    public const string StatusRead = "status:read";
    public const string UpdateEntityPath = "api/Entities/UpdateEntity";

    /// <summary>
    /// Reader tip open must durable-mark via UpdateEntity; SignalR <c>message_read</c> alone is not durable.
    /// </summary>
    public const bool ReaderOpenMustPersistDurable = true;

    /// <summary>
    /// Incoming (not mine) server message ids eligible for reader-open Persist.
    /// </summary>
    public static bool IsIncomingEligibleForReaderPersist(bool isDateSeparator, bool isFromMe, Guid entityId)
        => !isDateSeparator && !isFromMe && entityId != Guid.Empty;

    public static bool HasStatusRead(IEnumerable<EntityValue>? values)
    {
        if (values == null) return false;
        foreach (var ev in values)
        {
            if (!string.Equals(ev.Type, "StringValue", StringComparison.OrdinalIgnoreCase))
                continue;
            var s = ev.Value?.ToString();
            if (s != null && s.Equals(StatusRead, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// NFR-GRAPH-MGC-RR1: group Soft receipts are reader-scoped — <c>status:read</c> with the
    /// reader User id as a value parent. Bare unscoped <c>status:read</c> does not clear group unread.
    /// </summary>
    public static bool HasReaderScopedStatusRead(IEnumerable<EntityValue>? values, Guid readerUserId)
    {
        if (values == null || readerUserId == Guid.Empty) return false;
        foreach (var ev in values)
        {
            if (!string.Equals(ev.Type, "StringValue", StringComparison.OrdinalIgnoreCase))
                continue;
            var s = ev.Value?.ToString();
            if (s == null || !s.Equals(StatusRead, StringComparison.OrdinalIgnoreCase))
                continue;
            if (ev.Parents != null && ev.Parents.Any(p => p == readerUserId))
                return true;
        }
        return false;
    }

    /// <summary>
    /// MRA1: named readers = distinct user Parents on reader-scoped <c>status:read</c> values.
    /// Excludes Message/Sent/Received/Contacts system parents and Empty.
    /// </summary>
    public static IReadOnlyList<Guid> ListReaderUserIds(IEnumerable<EntityValue>? values)
    {
        if (values == null) return Array.Empty<Guid>();
        var set = new HashSet<Guid>();
        foreach (var ev in values)
        {
            if (!string.Equals(ev.Type, "StringValue", StringComparison.OrdinalIgnoreCase))
                continue;
            var s = ev.Value?.ToString();
            if (s == null || !s.Equals(StatusRead, StringComparison.OrdinalIgnoreCase))
                continue;
            if (ev.Parents == null) continue;
            foreach (var p in ev.Parents)
            {
                if (p == Guid.Empty) continue;
                if (p == SystemEntities.Message || p == SystemEntities.Sent
                    || p == SystemEntities.Received || p == SystemEntities.Contacts)
                    continue;
                set.Add(p);
            }
        }

        if (set.Count == 0) return Array.Empty<Guid>();
        return set.OrderBy(x => x).ToArray();
    }

    /// <summary>
    /// Build the complete <see cref="AddValueContract"/> list for UpdateEntity, preserving prior rows
    /// and ensuring exactly one <c>status:read</c> string value.
    /// </summary>
    public static List<AddValueContract> BuildFullRewriteValues(
        IEnumerable<EntityValue> currentValues,
        Guid? statusReadParentId = null)
    {
        ArgumentNullException.ThrowIfNull(currentValues);

        var parentForStatus = statusReadParentId ?? SystemEntities.Message;
        var result = new List<AddValueContract>();
        var hasStatusRead = false;

        foreach (var ev in currentValues)
        {
            var parents = ev.Parents?.ToArray() ?? Array.Empty<Guid>();
            if (string.Equals(ev.Type, "StringValue", StringComparison.OrdinalIgnoreCase))
            {
                var s = ev.Value?.ToString() ?? string.Empty;
                if (s.Equals(StatusRead, StringComparison.OrdinalIgnoreCase))
                {
                    if (hasStatusRead) continue;
                    hasStatusRead = true;
                }

                result.Add(new AddValueContract
                {
                    Type = TypeOfValue.String,
                    Value = s,
                    ParentIds = parents
                });
            }
            else if (string.Equals(ev.Type, "DateTimeValue", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new AddValueContract
                {
                    Type = TypeOfValue.DateTime,
                    Value = ev.Value,
                    ParentIds = parents
                });
            }
            else if (string.Equals(ev.Type, "IntValue", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new AddValueContract
                {
                    Type = TypeOfValue.Int,
                    Value = ev.Value,
                    ParentIds = parents
                });
            }
            else if (string.Equals(ev.Type, "DoubleValue", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new AddValueContract
                {
                    Type = TypeOfValue.Double,
                    Value = ev.Value,
                    ParentIds = parents
                });
            }
            else if (string.Equals(ev.Type, "FileValue", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new AddValueContract
                {
                    Type = TypeOfValue.File,
                    Value = ev.Value,
                    ParentIds = parents
                });
            }
        }

        if (!hasStatusRead)
        {
            result.Add(new AddValueContract
            {
                Type = TypeOfValue.String,
                Value = StatusRead,
                ParentIds = new[] { parentForStatus }
            });
        }

        return result;
    }
}

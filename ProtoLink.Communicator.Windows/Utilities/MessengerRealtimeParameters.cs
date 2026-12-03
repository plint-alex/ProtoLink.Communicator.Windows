using System.Text.Json;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// SignalR <c>ReceiveCommand</c> parameters may arrive as a nested object or a JSON string.
/// Always return an owned <see cref="JsonElement"/> — the hub releases the invocation buffer
/// after the client handler returns, and MainWindow hops to the Dispatcher before toast/gate reads
/// <c>senderId</c> (AT-UN-4 TOAST_SHOW_NO_MARKER when <c>fromOther</c> falsely stays false).
/// </summary>
public static class MessengerRealtimeParameters
{
    public static JsonElement? Unwrap(JsonElement? parameters)
    {
        if (parameters is not { } el) return null;
        if (el.ValueKind == JsonValueKind.Object || el.ValueKind == JsonValueKind.Array)
            return el.Clone();
        if (el.ValueKind != JsonValueKind.String) return el.Clone();
        var raw = el.GetString();
        if (string.IsNullOrWhiteSpace(raw)) return el.Clone();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.Clone();
        }
        catch
        {
            return el.Clone();
        }
    }
}

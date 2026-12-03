using System.Text.Json;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerRealtimeParametersTests
{
    [Fact]
    public void Unwrap_Object_ClonesSenderIdForToastGate()
    {
        var doc = JsonDocument.Parse(
            """{"senderId":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","messageText":"hi"}""");
        var unwrapped = MessengerRealtimeParameters.Unwrap(doc.RootElement);
        Assert.NotNull(unwrapped);
        Assert.Equal(JsonValueKind.Object, unwrapped!.Value.ValueKind);
        Assert.True(unwrapped.Value.TryGetProperty("senderId", out var s));
        Assert.Equal("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", s.GetString());
        // Source document can be disposed; owned clone must still round-trip (AT-UN-4).
        doc.Dispose();
        Assert.True(unwrapped.Value.TryGetProperty("messageText", out var t));
        Assert.Equal("hi", t.GetString());
    }

    [Fact]
    public void Unwrap_StringyJson_ParsesOwnedObject()
    {
        using var doc = JsonDocument.Parse(
            "\"{\\\"senderId\\\":\\\"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb\\\",\\\"messageText\\\":\\\"x\\\"}\"");
        var unwrapped = MessengerRealtimeParameters.Unwrap(doc.RootElement);
        Assert.NotNull(unwrapped);
        Assert.Equal(JsonValueKind.Object, unwrapped!.Value.ValueKind);
        Assert.True(unwrapped.Value.TryGetProperty("senderId", out var s));
        Assert.Equal("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", s.GetString());
    }

    [Fact]
    public void Unwrap_Null_ReturnsNull()
    {
        Assert.Null(MessengerRealtimeParameters.Unwrap(null));
    }
}

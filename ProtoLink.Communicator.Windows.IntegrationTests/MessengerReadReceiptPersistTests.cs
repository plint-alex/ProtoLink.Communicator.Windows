using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerReadReceiptPersistTests
{
    private static readonly Guid Sender = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Receiver = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void BuildFullRewriteValues_KeepsBodySenderReceiver_AndAddsStatusRead()
    {
        var current = new[]
        {
            Ev("StringValue", "hi", SystemEntities.Message),
            Ev("StringValue", $"sender:{Sender:D}", SystemEntities.Sent),
            Ev("StringValue", $"receiver:{Receiver:D}", SystemEntities.Received),
            Ev("DateTimeValue", "2026-11-28T11:00:00.000Z", SystemEntities.Message)
        };

        var built = MessengerReadReceiptPersist.BuildFullRewriteValues(current);

        Assert.Contains(built, v => v.Type == TypeOfValue.String && Equals(v.Value, "hi"));
        Assert.Contains(built, v => v.Type == TypeOfValue.String && Equals(v.Value, $"sender:{Sender:D}"));
        Assert.Contains(built, v => v.Type == TypeOfValue.String && Equals(v.Value, $"receiver:{Receiver:D}"));
        Assert.Contains(built, v => v.Type == TypeOfValue.DateTime);
        Assert.Contains(built, v =>
            v.Type == TypeOfValue.String
            && Equals(v.Value, MessengerReadReceiptPersist.StatusRead)
            && v.ParentIds.SequenceEqual(new[] { SystemEntities.Message }));
        Assert.DoesNotContain("api/Entities/AddValue", MessengerReadReceiptPersist.UpdateEntityPath);
        Assert.Equal("api/Entities/UpdateEntity", MessengerReadReceiptPersist.UpdateEntityPath);
    }

    [Fact]
    public void BuildFullRewriteValues_DoesNotDuplicateStatusRead()
    {
        var current = new[]
        {
            Ev("StringValue", "hi", SystemEntities.Message),
            Ev("StringValue", MessengerReadReceiptPersist.StatusRead, SystemEntities.Message)
        };

        var built = MessengerReadReceiptPersist.BuildFullRewriteValues(current);
        Assert.Equal(1, built.Count(v =>
            v.Type == TypeOfValue.String
            && string.Equals(v.Value?.ToString(), MessengerReadReceiptPersist.StatusRead, StringComparison.OrdinalIgnoreCase)));
        Assert.True(MessengerReadReceiptPersist.HasStatusRead(current));
    }

    [Fact]
    public void HasStatusRead_FalseWhenMissing()
    {
        var current = new[] { Ev("StringValue", "hi", SystemEntities.Message) };
        Assert.False(MessengerReadReceiptPersist.HasStatusRead(current));
    }

    [Fact]
    public void ReaderOpen_MustPersistDurable_AndSelectsIncomingOnly()
    {
        Assert.True(MessengerReadReceiptPersist.ReaderOpenMustPersistDurable);
        Assert.Equal("api/Entities/UpdateEntity", MessengerReadReceiptPersist.UpdateEntityPath);

        var incoming = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        Assert.True(MessengerReadReceiptPersist.IsIncomingEligibleForReaderPersist(
            isDateSeparator: false, isFromMe: false, entityId: incoming));
        Assert.False(MessengerReadReceiptPersist.IsIncomingEligibleForReaderPersist(
            isDateSeparator: false, isFromMe: true, entityId: incoming));
        Assert.False(MessengerReadReceiptPersist.IsIncomingEligibleForReaderPersist(
            isDateSeparator: true, isFromMe: false, entityId: incoming));
        Assert.False(MessengerReadReceiptPersist.IsIncomingEligibleForReaderPersist(
            isDateSeparator: false, isFromMe: false, entityId: Guid.Empty));
    }

    private static EntityValue Ev(string type, object value, Guid parent) => new()
    {
        Type = type,
        Value = value,
        Parents = new[] { parent }
    };
}

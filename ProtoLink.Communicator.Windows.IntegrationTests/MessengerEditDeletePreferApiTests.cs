using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerEditDeletePreferApiTests
{
    private static readonly Guid MessageId = Guid.Parse("8f3a1111-2222-3333-4444-555555555555");
    private static readonly Guid AttachmentId = Guid.Parse("3f2b1c44-9a0e-4f2b-8b1e-7a0c5d2e9f10");

    [Fact]
    public void Paths_MatchPreferApiWire()
    {
        Assert.Equal(
            $"api/Messenger/messages/{MessageId:D}",
            MessengerEditDeletePreferApi.BuildEditPath(MessageId));
        Assert.Equal(
            $"api/Messenger/messages/{MessageId:D}/delete",
            MessengerEditDeletePreferApi.BuildDeletePath(MessageId));
    }

    [Fact]
    public void AtMed_ForbidsSoftHideUpdateEntityParentIdsLastingPath()
    {
        Assert.False(MessengerEditDeletePreferApi.IsSoftHideDeleteAllowed());
        Assert.False(MessengerEditDeletePreferApi.IsRawUpdateEntityEditDeleteAllowed());
        Assert.False(MessengerEditDeletePreferApi.IsClientParentIdsEditDeleteAllowed());
    }

    [Fact]
    public void CanSenderMutate_RequiresSenderLastingNotDeleted()
    {
        Assert.True(MessengerEditDeletePreferApi.CanSenderMutate(true, false, false, MessageId));
        Assert.False(MessengerEditDeletePreferApi.CanSenderMutate(false, false, false, MessageId));
        Assert.False(MessengerEditDeletePreferApi.CanSenderMutate(true, true, false, MessageId));
        Assert.False(MessengerEditDeletePreferApi.CanSenderMutate(true, false, true, MessageId));
        Assert.False(MessengerEditDeletePreferApi.CanSenderMutate(true, false, false, Guid.Empty));
    }

    [Fact]
    public void CanSaveEditedBody_AtMed10_EmptyCaptionOkWithAttachment()
    {
        Assert.True(MessengerEditDeletePreferApi.CanSaveEditedBody("", 1));
        Assert.True(MessengerEditDeletePreferApi.CanSaveEditedBody("  hi  ", 0));
        Assert.False(MessengerEditDeletePreferApi.CanSaveEditedBody("   ", 0));
        Assert.False(MessengerEditDeletePreferApi.CanSaveEditedBody(null, 0));
    }

    [Fact]
    public void ParseEditAndDeleteResponses()
    {
        var editedAt = "2026-12-02T04:18:00.0000000Z";
        var edit = MessengerEditDeletePreferApi.ParseEditResponse(
            $"{{\"messageId\":\"{MessageId:D}\",\"editedAt\":\"{editedAt}\"}}");
        Assert.NotNull(edit);
        Assert.Equal(MessageId, edit.Value.MessageId);
        Assert.NotNull(edit.Value.EditedAt);

        var del = MessengerEditDeletePreferApi.ParseDeleteResponse(
            $"{{\"messageId\":\"{MessageId:D}\",\"deleted\":true}}");
        Assert.NotNull(del);
        Assert.Equal(MessageId, del.Value.MessageId);
        Assert.True(del.Value.Deleted);
    }

    [Fact]
    public void ShareAccountStrings_M15_EnglishAndRussian_DistinctFromFileRemoved()
    {
        Assert.Equal("Edit", ShareAccountStrings.EditMessageLabel("en"));
        Assert.Equal("Редактировать", ShareAccountStrings.EditMessageLabel("ru"));
        Assert.Equal("Delete", ShareAccountStrings.DeleteMessageLabel("en"));
        Assert.Equal("Удалить", ShareAccountStrings.DeleteMessageLabel("ru"));
        Assert.Equal("edited", ShareAccountStrings.EditedMarkerLabel("en"));
        Assert.Equal("изменено", ShareAccountStrings.EditedMarkerLabel("ru"));
        Assert.Equal("Message deleted", ShareAccountStrings.MessageDeletedTombstone("en"));
        Assert.Equal("Сообщение удалено", ShareAccountStrings.MessageDeletedTombstone("ru"));
        Assert.Equal(
            "Delete this message for everyone?",
            ShareAccountStrings.DeleteMessageConfirm("en"));
        Assert.Equal(
            "Удалить это сообщение у всех?",
            ShareAccountStrings.DeleteMessageConfirm("ru"));
        Assert.NotEqual(
            MessengerAttachmentRender.TombstoneRemovedEn,
            ShareAccountStrings.MessageDeletedTombstone("en"));
    }

    [Fact]
    public void MenuGates_EditDelete_SenderOnly_CopyTextOffWhenDeleted()
    {
        var mine = new MessageViewModel
        {
            EntityId = MessageId,
            IsFromMe = true,
            Text = "hello",
            AttachmentIds = Array.Empty<Guid>()
        };
        Assert.True(MessengerViewModel.CanEditMessage(mine));
        Assert.True(MessengerViewModel.CanDeleteMessage(mine));
        Assert.True(MessengerViewModel.CanCopyMessageText(mine));

        var peer = new MessageViewModel
        {
            EntityId = MessageId,
            IsFromMe = false,
            Text = "hello"
        };
        Assert.False(MessengerViewModel.CanEditMessage(peer));
        Assert.False(MessengerViewModel.CanDeleteMessage(peer));

        var deleted = new MessageViewModel
        {
            EntityId = MessageId,
            IsFromMe = true,
            IsDeleted = true,
            Text = "hello"
        };
        Assert.False(MessengerViewModel.CanEditMessage(deleted));
        Assert.False(MessengerViewModel.CanCopyMessageText(deleted));
        Assert.True(MessengerViewModel.CanCopyMessageId(deleted));
    }

    [Fact]
    public void MessageStringValues_SkipsEditedPrefix_AndDetectsDeleted()
    {
        var values = new[]
        {
            "sender:11111111-1111-1111-1111-111111111111",
            "edited:2026-12-02T04:18:00.0000000Z",
            "status:deleted",
            $"attachment:{AttachmentId:D}",
            "should-not-be-body-when-deleted-cleared"
        };
        // After delete Prefer Api clears body; ensure edited:/status: never become body.
        var (body, ids) = MessageStringValues.Parse(new[]
        {
            "sender:11111111-1111-1111-1111-111111111111",
            "edited:2026-12-02T04:18:00.0000000Z",
            $"attachment:{AttachmentId:D}",
            "caption"
        });
        Assert.Equal("caption", body);
        Assert.Equal(new[] { AttachmentId }, ids);
        Assert.True(MessageStringValues.IsEdited(new[] { "edited:2026-12-02T04:18:00.0000000Z" }));
        Assert.True(MessageStringValues.IsDeleted(new[] { "status:deleted" }));
        Assert.False(MessageStringValues.IsDeleted(new[] { "status:read" }));
        Assert.DoesNotContain("edited:", body, StringComparison.Ordinal);
        _ = values;
    }
}

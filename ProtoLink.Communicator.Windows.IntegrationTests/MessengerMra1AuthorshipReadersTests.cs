using System.Reflection;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// MRA1 — group sender chrome + on-demand readers; MS2 Who-read extends to peer when readers exist.
/// </summary>
[Trait("Category", "Offline")]
public class MessengerMra1AuthorshipReadersTests
{
    private static readonly Guid ReaderA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid ReaderB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid GroupId = Guid.Parse("5a5ed163-f419-4277-b885-b953493a78e7");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var view = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
            if (File.Exists(view))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate Communicator.Windows repo root from " + AppContext.BaseDirectory);
    }

    [Fact]
    public void ListReaderUserIds_CollectsUserParents_SkipsSystemAndBare()
    {
        var values = new[]
        {
            Ev("StringValue", "hi", SystemEntities.Message),
            Ev("StringValue", MessengerReadReceiptPersist.StatusRead, SystemEntities.Message),
            Ev("StringValue", MessengerReadReceiptPersist.StatusRead, ReaderA),
            Ev("StringValue", MessengerReadReceiptPersist.StatusRead, ReaderB),
            Ev("StringValue", MessengerReadReceiptPersist.StatusRead, SystemEntities.Sent)
        };

        var ids = MessengerReadReceiptPersist.ListReaderUserIds(values);
        Assert.Equal(new[] { ReaderA, ReaderB }.OrderBy(x => x), ids);
        Assert.DoesNotContain(SystemEntities.Message, ids);
        Assert.DoesNotContain(SystemEntities.Sent, ids);
        Assert.True(MessengerReadReceiptPersist.HasReaderScopedStatusRead(values, ReaderA));
    }

    [Fact]
    public void ShowSenderName_OnlyPeerGroupMessages()
    {
        var peerGroup = new MessageViewModel
        {
            IsFromMe = false,
            ConversationGroupId = GroupId,
            SenderName = "tina"
        };
        Assert.True(peerGroup.ShowSenderName);

        var mineGroup = new MessageViewModel
        {
            IsFromMe = true,
            ConversationGroupId = GroupId,
            SenderName = "alex"
        };
        Assert.False(mineGroup.ShowSenderName);

        var peerOneToOne = new MessageViewModel
        {
            IsFromMe = false,
            ConversationGroupId = Guid.Empty,
            PartnerUserId = ReaderA,
            SenderName = "tina"
        };
        Assert.False(peerOneToOne.ShowSenderName);
    }

    [Fact]
    public void CanShowMessageReaders_MineGroup_OrPeerWithReaders()
    {
        var mine = new MessageViewModel
        {
            EntityId = Guid.Parse("cc89df67-7e0b-4c06-8c7c-673dc9c2943c"),
            IsFromMe = true,
            ConversationGroupId = GroupId
        };
        Assert.True(MessengerViewModel.CanShowMessageReaders(mine));

        Assert.False(MessengerViewModel.CanShowMessageReaders(new MessageViewModel
        {
            EntityId = mine.EntityId,
            IsFromMe = false,
            ConversationGroupId = GroupId
        }));

        Assert.True(MessengerViewModel.CanShowMessageReaders(new MessageViewModel
        {
            EntityId = mine.EntityId,
            IsFromMe = false,
            ConversationGroupId = GroupId,
            ReaderUserIds = new[] { ReaderA }
        }));

        Assert.False(MessengerViewModel.CanShowMessageReaders(new MessageViewModel
        {
            EntityId = mine.EntityId,
            IsFromMe = true,
            ConversationGroupId = Guid.Empty
        }));
    }

    [Fact]
    public void FormatReadersDetailBody_EmptyUsesLabel()
    {
        Assert.Equal("No one has read yet",
            MessengerViewModel.FormatReadersDetailBody(Array.Empty<string>(), "No one has read yet"));
        Assert.Equal(
            "tina" + Environment.NewLine + "alex",
            MessengerViewModel.FormatReadersDetailBody(new[] { "tina", "alex" }, "No one has read yet"));
    }

    [Fact]
    public void MessengerView_BindsSenderName_WhoRead_AndTicks()
    {
        var path = Path.Combine(RepoRoot(), "ProtoLink.Communicator.Windows", "Views", "MessengerView.xaml");
        var text = File.ReadAllText(path);

        Assert.Contains("Binding SenderName", text, StringComparison.Ordinal);
        Assert.Contains("ShowSenderName", text, StringComparison.Ordinal);
        Assert.Contains("ShowMessageReadersCommand", text, StringComparison.Ordinal);
        Assert.Contains("WhoReadLabel", text, StringComparison.Ordinal);
        Assert.Contains("TicksText", text, StringComparison.Ordinal);
        Assert.Contains("ShowTicks", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MessageViewModel_KeepsTickAndReaderChrome()
    {
        var type = typeof(MessageViewModel);
        Assert.NotNull(type.GetProperty("ShowTicks", BindingFlags.Instance | BindingFlags.Public));
        Assert.NotNull(type.GetProperty("TicksText", BindingFlags.Instance | BindingFlags.Public));
        Assert.NotNull(type.GetProperty("ShowSenderName", BindingFlags.Instance | BindingFlags.Public));
        Assert.NotNull(type.GetProperty("ReaderUserIds", BindingFlags.Instance | BindingFlags.Public));
    }

    private static EntityValue Ev(string type, object value, Guid parent) => new()
    {
        Type = type,
        Value = value,
        Parents = new[] { parent }
    };
}

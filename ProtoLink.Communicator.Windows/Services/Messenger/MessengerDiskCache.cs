using System.IO;
using System.Text.Json;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.Services.Messenger;

/// <summary>
/// LocalAppData last-good Messenger contacts + open-chat pages for sick-connection paint.
/// Writes ASAP on successful Api fetch; never blocks UI (best-effort IO).
/// </summary>
public sealed class MessengerDiskCache
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _root;
    private readonly object _io = new();

    public MessengerDiskCache()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProtoLinkCommunicator",
            "messenger-cache"))
    {
    }

    /// <summary>Test seam: store under a specific directory.</summary>
    public MessengerDiskCache(string rootDir)
    {
        _root = rootDir;
        Directory.CreateDirectory(_root);
    }

    public IReadOnlyList<CachedContact> TryLoadContacts(Guid ownerUserId)
    {
        lock (_io)
        {
            try
            {
                var dto = ReadContactsFile(ownerUserId);
                if (dto?.Contacts == null)
                    return Array.Empty<CachedContact>();
                return dto.Contacts
                    .Where(c => c.Id != Guid.Empty)
                    .Select(c => new CachedContact(
                        c.Id,
                        string.IsNullOrWhiteSpace(c.Name) ? c.Id.ToString("D") : c.Name,
                        c.IsGroup || MessengerConversationScope.IsGroupKind(c.Kind)))
                    .ToList();
            }
            catch
            {
                return Array.Empty<CachedContact>();
            }
        }
    }

    /// <summary>Last-good UserContacts bag id for StartupFast prefer-online cold start.</summary>
    public Guid? TryLoadUserContactsBagId(Guid ownerUserId)
    {
        lock (_io)
        {
            try
            {
                var dto = ReadContactsFile(ownerUserId);
                if (dto == null || dto.OwnerUserId != ownerUserId)
                    return null;
                return dto.UserContactsBagId != Guid.Empty ? dto.UserContactsBagId : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public void SaveContactsAsap(
        Guid ownerUserId,
        IEnumerable<CachedContact> contacts,
        Guid? userContactsBagId = null)
    {
        if (!PreferOnlineUiCache.ShouldWriteCacheAsap(onlineFetchSucceeded: true)) return;
        lock (_io)
        {
            try
            {
                Directory.CreateDirectory(_root);
                var priorBag = Guid.Empty;
                try
                {
                    var prior = ReadContactsFile(ownerUserId);
                    if (prior?.UserContactsBagId != null && prior.UserContactsBagId != Guid.Empty)
                        priorBag = prior.UserContactsBagId;
                }
                catch
                {
                    // ignore
                }

                var bagId = userContactsBagId is { } id && id != Guid.Empty ? id : priorBag;
                var dto = new ContactsFile
                {
                    OwnerUserId = ownerUserId,
                    SavedUtc = DateTime.UtcNow,
                    UserContactsBagId = bagId,
                    Contacts = contacts
                        .Where(c => c.Id != Guid.Empty)
                        .Select(c => new ContactDto
                        {
                            Id = c.Id,
                            Name = c.Name ?? "",
                            IsGroup = c.IsGroup,
                            Kind = c.IsGroup
                                ? MessengerConversationScope.KindGroup
                                : MessengerConversationScope.KindPeer
                        })
                        .ToList()
                };
                File.WriteAllText(ContactsPath(ownerUserId), JsonSerializer.Serialize(dto, JsonOptions));
            }
            catch
            {
                // Best-effort; UI must not fail.
            }
        }
    }

    public IReadOnlyList<CachedMessage> TryLoadMessages(
        Guid ownerUserId,
        Guid conversationId,
        bool isGroup = false)
    {
        lock (_io)
        {
            try
            {
                var path = MessagesPath(ownerUserId, conversationId, isGroup);
                if (!File.Exists(path)) return Array.Empty<CachedMessage>();
                var dto = JsonSerializer.Deserialize<MessagesFile>(File.ReadAllText(path), JsonOptions);
                if (dto?.Messages == null || dto.OwnerUserId != ownerUserId)
                    return Array.Empty<CachedMessage>();
                if (isGroup)
                {
                    if (dto.ConversationGroupId != conversationId
                        || dto.Kind == MessengerConversationScope.KindPeer)
                        return Array.Empty<CachedMessage>();
                }
                else if (dto.PartnerUserId != conversationId
                         || dto.Kind == MessengerConversationScope.KindGroup)
                {
                    return Array.Empty<CachedMessage>();
                }

                return dto.Messages
                    .Where(m => m.EntityId != Guid.Empty || m.IsDateSeparator)
                    .Select(m => new CachedMessage(
                        m.EntityId,
                        m.Text ?? "",
                        m.SenderName ?? "",
                        m.TimestampUtc.Kind == DateTimeKind.Utc
                            ? m.TimestampUtc
                            : m.TimestampUtc.ToUniversalTime(),
                        m.IsFromMe,
                        m.IsDateSeparator,
                        m.TimeLabel ?? "",
                        m.DayLabel ?? "",
                        m.AttachmentIds ?? Array.Empty<Guid>(),
                        m.IsDeleted,
                        m.IsEdited))
                    .ToList();
            }
            catch
            {
                return Array.Empty<CachedMessage>();
            }
        }
    }

    public void SaveMessagesAsap(
        Guid ownerUserId,
        Guid conversationId,
        IEnumerable<CachedMessage> messages,
        bool isGroup = false)
    {
        if (!PreferOnlineUiCache.ShouldWriteCacheAsap(onlineFetchSucceeded: true)) return;
        lock (_io)
        {
            try
            {
                Directory.CreateDirectory(_root);
                var dto = new MessagesFile
                {
                    OwnerUserId = ownerUserId,
                    PartnerUserId = isGroup ? Guid.Empty : conversationId,
                    ConversationGroupId = isGroup ? conversationId : Guid.Empty,
                    Kind = isGroup
                        ? MessengerConversationScope.KindGroup
                        : MessengerConversationScope.KindPeer,
                    SavedUtc = DateTime.UtcNow,
                    Messages = messages.Select(m => new MessageDto
                    {
                        EntityId = m.EntityId,
                        Text = m.Text,
                        SenderName = m.SenderName,
                        TimestampUtc = m.TimestampUtc.Kind == DateTimeKind.Utc
                            ? m.TimestampUtc
                            : m.TimestampUtc.ToUniversalTime(),
                        IsFromMe = m.IsFromMe,
                        IsDateSeparator = m.IsDateSeparator,
                        TimeLabel = m.TimeLabel,
                        DayLabel = m.DayLabel,
                        AttachmentIds = m.AttachmentIds.ToArray(),
                        IsDeleted = m.IsDeleted,
                        IsEdited = m.IsEdited
                    }).ToList()
                };
                File.WriteAllText(
                    MessagesPath(ownerUserId, conversationId, isGroup),
                    JsonSerializer.Serialize(dto, JsonOptions));
            }
            catch
            {
                // Best-effort.
            }
        }
    }

    /// <summary>NDC1 1:1 hide-for-me — durable partner omit keyed by owner.</summary>
    public IReadOnlySet<Guid> TryLoadHiddenPeerIds(Guid ownerUserId)
    {
        if (ownerUserId == Guid.Empty) return new HashSet<Guid>();
        lock (_io)
        {
            try
            {
                var path = HiddenPeersPath(ownerUserId);
                if (!File.Exists(path)) return new HashSet<Guid>();
                var dto = JsonSerializer.Deserialize<HiddenPeersFile>(File.ReadAllText(path), JsonOptions);
                if (dto == null || dto.OwnerUserId != ownerUserId)
                    return new HashSet<Guid>();
                return dto.PartnerUserIds?
                    .Where(id => id != Guid.Empty)
                    .ToHashSet()
                    ?? new HashSet<Guid>();
            }
            catch
            {
                return new HashSet<Guid>();
            }
        }
    }

    public void SaveHiddenPeerIdsAsap(Guid ownerUserId, IEnumerable<Guid> partnerUserIds)
    {
        if (ownerUserId == Guid.Empty) return;
        lock (_io)
        {
            try
            {
                Directory.CreateDirectory(_root);
                var dto = new HiddenPeersFile
                {
                    OwnerUserId = ownerUserId,
                    SavedUtc = DateTime.UtcNow,
                    PartnerUserIds = partnerUserIds.Where(id => id != Guid.Empty).Distinct().ToList()
                };
                File.WriteAllText(HiddenPeersPath(ownerUserId), JsonSerializer.Serialize(dto, JsonOptions));
            }
            catch
            {
                // Best-effort.
            }
        }
    }

    /// <summary>CACHE1/NDC1 — wipe local group message page after Prefer Api omit or leave.</summary>
    public void DeleteGroupMessagesAsap(Guid ownerUserId, Guid conversationGroupId)
    {
        if (ownerUserId == Guid.Empty || conversationGroupId == Guid.Empty) return;
        lock (_io)
        {
            try
            {
                var path = MessagesPath(ownerUserId, conversationGroupId, isGroup: true);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best-effort.
            }
        }
    }

    private ContactsFile? ReadContactsFile(Guid ownerUserId)
    {
        var path = ContactsPath(ownerUserId);
        if (!File.Exists(path)) return null;
        var dto = JsonSerializer.Deserialize<ContactsFile>(File.ReadAllText(path), JsonOptions);
        if (dto == null || dto.OwnerUserId != ownerUserId)
            return null;
        return dto;
    }

    private string ContactsPath(Guid ownerUserId) =>
        Path.Combine(_root, $"contacts-{ownerUserId:N}.json");

    private string HiddenPeersPath(Guid ownerUserId) =>
        Path.Combine(_root, $"hidden-peers-{ownerUserId:N}.json");

    private string MessagesPath(Guid ownerUserId, Guid conversationId, bool isGroup) =>
        Path.Combine(
            _root,
            MessengerConversationScope.MessagesDiskFileName(ownerUserId, isGroup, conversationId));

    public readonly record struct CachedContact(Guid Id, string Name, bool IsGroup = false);

    public readonly record struct CachedMessage(
        Guid EntityId,
        string Text,
        string SenderName,
        DateTime TimestampUtc,
        bool IsFromMe,
        bool IsDateSeparator,
        string TimeLabel,
        string DayLabel,
        IReadOnlyList<Guid> AttachmentIds,
        bool IsDeleted = false,
        bool IsEdited = false);

    private sealed class HiddenPeersFile
    {
        public Guid OwnerUserId { get; set; }
        public DateTime SavedUtc { get; set; }
        public List<Guid>? PartnerUserIds { get; set; }
    }

    private sealed class ContactsFile
    {
        public Guid OwnerUserId { get; set; }
        public DateTime SavedUtc { get; set; }
        public Guid UserContactsBagId { get; set; }
        public List<ContactDto>? Contacts { get; set; }
    }

    private sealed class ContactDto
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public bool IsGroup { get; set; }
        public string? Kind { get; set; }
    }

    private sealed class MessagesFile
    {
        public Guid OwnerUserId { get; set; }
        public Guid PartnerUserId { get; set; }
        public Guid ConversationGroupId { get; set; }
        public string? Kind { get; set; }
        public DateTime SavedUtc { get; set; }
        public List<MessageDto>? Messages { get; set; }
    }

    private sealed class MessageDto
    {
        public Guid EntityId { get; set; }
        public string Text { get; set; } = "";
        public string SenderName { get; set; } = "";
        public DateTime TimestampUtc { get; set; }
        public bool IsFromMe { get; set; }
        public bool IsDateSeparator { get; set; }
        public string TimeLabel { get; set; } = "";
        public string DayLabel { get; set; } = "";
        public Guid[]? AttachmentIds { get; set; }
        public bool IsDeleted { get; set; }
        public bool IsEdited { get; set; }
    }
}

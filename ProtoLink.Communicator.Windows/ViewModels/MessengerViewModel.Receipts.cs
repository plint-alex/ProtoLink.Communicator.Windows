using System.Net.Http.Json;
using System.Text.Json;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class MessengerViewModel
{
    private readonly MessengerReadStore _readStore = new();
    private readonly HashSet<Guid> _readReceiptNotified = new();
    private int _totalUnread;
    private System.Threading.Timer? _backgroundUnreadTimer;
    private int _backgroundUnreadBusy;
    private Dictionary<Guid, int> _backgroundUnreadBaseline = new();

    public int TotalUnread
    {
        get => _totalUnread;
        private set
        {
            if (_totalUnread == value) return;
            _totalUnread = value;
            OnPropertyChanged();
            UnreadChanged?.Invoke(value);
        }
    }

    /// <summary>Raised when total unread count changes (taskbar badge).</summary>
    public event Action<int>? UnreadChanged;

    /// <summary>True when the main window is active/foreground (set by MainWindow).</summary>
    public bool IsAppForeground
    {
        get => _isAppForeground;
        set
        {
            _isAppForeground = value;
            var live = IsAppForegroundProbe?.Invoke() ?? value;
            SyncBackgroundUnreadWatch(!live);
        }
    }

    private bool _isAppForeground = true;

    /// <summary>
    /// Live probe for AT-UN-4 — Prefer over sticky <see cref="IsAppForeground"/> so
    /// external <c>ShowWindow(SW_MINIMIZE)</c> still suppresses toast only when truly foreground.
    /// </summary>
    public Func<bool>? IsAppForegroundProbe { get; set; }

    private bool ResolveIsAppForeground()
        => IsAppForegroundProbe?.Invoke() ?? _isAppForeground;

    /// <summary>
    /// AT-UN-4 fallback when SignalR misses while iconic: System.Threading.Timer (not DispatcherTimer)
    /// polls Prefer unread and toasts on delta while backgrounded.
    /// </summary>
    public void SyncBackgroundUnreadWatch(bool watch)
    {
        if (!watch)
        {
            var t = Interlocked.Exchange(ref _backgroundUnreadTimer, null);
            t?.Dispose();
            _backgroundUnreadBaseline = new Dictionary<Guid, int>();
            return;
        }

        if (_backgroundUnreadTimer != null) return;
        _backgroundUnreadBaseline = Contacts.ToDictionary(c => c.Id, c => c.UnreadCount);
        _backgroundUnreadTimer = new System.Threading.Timer(
            _ => QueueBackgroundUnreadPoll(),
            null,
            TimeSpan.FromSeconds(3),
            TimeSpan.FromSeconds(5));
    }

    private void QueueBackgroundUnreadPoll()
    {
        if (Interlocked.CompareExchange(ref _backgroundUnreadBusy, 1, 0) != 0) return;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            Interlocked.Exchange(ref _backgroundUnreadBusy, 0);
            return;
        }

        _ = dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (ResolveIsAppForeground()) return;
                var before = Contacts.ToDictionary(c => c.Id, c => c.UnreadCount);
                await RefreshUnreadFromServerAsync();
                if (ResolveIsAppForeground()) return;

                foreach (var c in Contacts.ToList())
                {
                    before.TryGetValue(c.Id, out var prev);
                    _backgroundUnreadBaseline.TryGetValue(c.Id, out var baseline);
                    var prior = Math.Max(prev, baseline);
                    if (c.UnreadCount <= prior) continue;
                    _backgroundUnreadBaseline[c.Id] = c.UnreadCount;
                    MessengerToastNotifier.Show(
                        c.Id,
                        c.IsGroup,
                        string.IsNullOrWhiteSpace(c.Name)
                            ? (c.IsGroup ? "Group chat" : "New message")
                            : c.Name,
                        "New message");
                }
            }
            catch
            {
                /* soft — poll must never fault the process */
            }
            finally
            {
                Interlocked.Exchange(ref _backgroundUnreadBusy, 0);
            }
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <param name="foregroundSnapshot">
    /// Win32 foreground captured on the SignalR receive thread (before Dispatcher hop).
    /// Prefer over a late probe after restore — AT-UN-4 TOAST_SHOW_NO_MARKER.
    /// </param>
    public async Task HandleRealtimeCommandAsync(
        string? commandType,
        JsonElement? parameters,
        bool? foregroundSnapshot = null)
    {
        if (string.Equals(commandType, "message_read", StringComparison.OrdinalIgnoreCase))
        {
            await HandleMessageReadAsync(parameters);
            return;
        }

        if (string.Equals(commandType, "message_sent", StringComparison.OrdinalIgnoreCase))
        {
            await HandleIncomingMessageSentAsync(parameters, foregroundSnapshot);
            return;
        }

        // M15 Prefer Api realtime — peer-visible edit/delete without full contacts refresh.
        if (string.Equals(commandType, "message_edited", StringComparison.OrdinalIgnoreCase)
            || string.Equals(commandType, "message_deleted", StringComparison.OrdinalIgnoreCase))
        {
            await RefreshMessagesFromRealtimeAsync();
            return;
        }

        await RefreshFromRealtimeAsync();
    }

    /// <summary>UN1 toast tap / deep-link — open peer or group chat (CHATS1 XOR).</summary>
    public void TryOpenConversation(Guid conversationId, bool isGroup)
    {
        if (conversationId == Guid.Empty) return;
        var match = Contacts.FirstOrDefault(c => c.Id == conversationId && c.IsGroup == isGroup)
                    ?? Contacts.FirstOrDefault(c => c.Id == conversationId);
        if (match != null)
        {
            SelectedContact = match;
            return;
        }

        var provisional = new Contact
        {
            Id = conversationId,
            Name = conversationId.ToString("D"),
            IsGroup = isGroup
        };
        Contacts.Add(provisional);
        SelectedContact = provisional;
    }

    private async Task HandleIncomingMessageSentAsync(JsonElement? parameters, bool? foregroundSnapshot)
    {
        Guid? senderId = null;
        Guid? conversationGroupId = null;
        string? preview = null;
        var p = MessengerRealtimeParameters.Unwrap(parameters);
        if (p is { ValueKind: JsonValueKind.Object } obj)
        {
            if (obj.TryGetProperty("senderId", out var s) || obj.TryGetProperty("SenderId", out s))
            {
                var raw = s.ValueKind == JsonValueKind.String ? s.GetString() : s.ToString();
                if (Guid.TryParse(raw, out var g)) senderId = g;
            }
            if (obj.TryGetProperty("conversationGroupId", out var cg)
                || obj.TryGetProperty("ConversationGroupId", out cg))
            {
                var raw = cg.ValueKind == JsonValueKind.String ? cg.GetString() : cg.ToString();
                if (Guid.TryParse(raw, out var g) && g != Guid.Empty)
                    conversationGroupId = g;
            }
            if (obj.TryGetProperty("messageText", out var t) || obj.TryGetProperty("MessageText", out t))
                preview = t.ValueKind == JsonValueKind.String ? t.GetString() : t.ToString();
        }

        var myId = _authService.CurrentToken?.UserId;
        var fromOther = senderId.HasValue && myId.HasValue && senderId.Value != myId.Value;
        // CHATS1 XOR: group open keyed by ConversationGroupId; 1:1 by partner/sender id.
        var chatOpen = SelectedContact != null && (
            (conversationGroupId.HasValue
                && SelectedContact.IsGroup
                && SelectedContact.Id == conversationGroupId.Value)
            || (!conversationGroupId.HasValue
                && !SelectedContact.IsGroup
                && senderId.HasValue
                && SelectedContact.Id == senderId.Value));
        // Prefer SignalR-thread snapshot — late Dispatcher after restore would suppress toast.
        var foreground = foregroundSnapshot ?? ResolveIsAppForeground();
        var willShow = MessengerUnreadNotifyGate.ShouldShowOsNotification(fromOther, chatOpen, foreground);
        MessengerRealtimeInbound.WriteMessageSentMarker(
            senderId, conversationGroupId, fromOther, chatOpen, foreground, willShow);
        if (willShow)
        {
            var toastConversationId = conversationGroupId ?? senderId ?? Guid.Empty;
            var isGroup = conversationGroupId.HasValue;
            var title = ResolveToastTitle(toastConversationId, isGroup, senderId);
            MessengerToastNotifier.Show(toastConversationId, isGroup, title, preview);
        }

        // Backgrounded + wide auto-select: do not LoadMessages→MarkOpenChatRead (AT-UN-4).
        if (MessengerRealtimeInbound.ShouldLoadOpenChat(foreground))
        {
            if (SelectedContact != null)
                await LoadMessagesAsync();
            else
                await RefreshUnreadFromServerAsync();
        }

        if (MessengerRealtimeInbound.ShouldRefreshUnread(fromOther, chatOpen, foreground))
            await RefreshUnreadFromServerAsync();
    }

    private string ResolveToastTitle(Guid conversationId, bool isGroup, Guid? senderId)
    {
        if (conversationId != Guid.Empty)
        {
            var known = Contacts.FirstOrDefault(c => c.Id == conversationId && c.IsGroup == isGroup)
                        ?? Contacts.FirstOrDefault(c => c.Id == conversationId);
            if (known != null && !string.IsNullOrWhiteSpace(known.Name))
                return known.Name;
        }

        if (!isGroup && senderId is Guid sid && sid != Guid.Empty)
        {
            var peer = Contacts.FirstOrDefault(c => !c.IsGroup && c.Id == sid);
            if (peer != null && !string.IsNullOrWhiteSpace(peer.Name))
                return peer.Name;
        }

        return isGroup ? "Group chat" : "New message";
    }

    private async Task HandleMessageReadAsync(JsonElement? parameters)
    {
        var unwrapped = MessengerRealtimeParameters.Unwrap(parameters);
        if (_authService.CurrentToken == null || unwrapped is not { ValueKind: JsonValueKind.Object } p)
            return;

        // Group Soft receipts: Prefer Api auto-emits message_read with conversationGroupId —
        // refresh badges; do not invent pairwise Persist fan-out for groups.
        if ((p.TryGetProperty("conversationGroupId", out var cg)
             || p.TryGetProperty("ConversationGroupId", out cg))
            && Guid.TryParse(cg.ValueKind == JsonValueKind.String ? cg.GetString() : cg.ToString(), out var groupId)
            && groupId != Guid.Empty)
        {
            await RefreshUnreadFromServerAsync();
            return;
        }

        var ids = new List<Guid>();
        if (p.TryGetProperty("messageIds", out var arr) || p.TryGetProperty("MessageIds", out arr))
        {
            if (arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    var s = el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
                    if (Guid.TryParse(s, out var id)) ids.Add(id);
                }
            }
        }
        if (ids.Count == 0) return;

        foreach (var id in ids)
            await PersistStatusReadAsync(id);

        foreach (var list in _cachedMessages.Values)
        {
            foreach (var m in list)
            {
                if (m.IsFromMe && ids.Contains(m.EntityId))
                    m.DeliveryStatus = MessageDeliveryStatus.Read;
            }
        }
        foreach (var m in Messages)
        {
            if (m.IsFromMe && ids.Contains(m.EntityId))
                m.DeliveryStatus = MessageDeliveryStatus.Read;
        }
    }

    private async Task PersistStatusReadAsync(Guid messageId)
    {
        try
        {
            // Full rewrite via UpdateEntity — AddValue(status:read) alone wipes body/sender/receiver
            // (Api AddValuesInOneVersionAsync stores only supplied values for the new version).
            var getResp = await _httpClient.PostAsJsonAsync("api/Entities/GetEntities", new GetEntitiesContract
            {
                Ids = new[] { messageId },
                IncludeValues = true,
                Take = 1
            });
            if (!getResp.IsSuccessStatusCode) return;
            var rows = await getResp.Content.ReadFromJsonAsync<List<GetEntitiesResult>>();
            var entity = rows?.FirstOrDefault(r => r.Id == messageId) ?? rows?.FirstOrDefault();
            if (entity?.Values == null || entity.Values.Count == 0) return;
            if (MessengerReadReceiptPersist.HasStatusRead(entity.Values)) return;

            var values = MessengerReadReceiptPersist.BuildFullRewriteValues(entity.Values);
            await _httpClient.PostAsJsonAsync(MessengerReadReceiptPersist.UpdateEntityPath, new UpdateEntityContract
            {
                Id = messageId,
                Code = string.IsNullOrWhiteSpace(entity.Code) ? "Message" : entity.Code!,
                MainParentId = entity.MainParentId,
                Values = values
            });
        }
        catch { /* non-fatal */ }
    }

    private async Task MarkOpenChatReadAsync(
        Guid conversationId,
        IReadOnlyList<MessageViewModel> messages,
        bool isGroup = false)
    {
        _readStore.MarkOpened(conversationId, DateTime.UtcNow);
        UpdateContactUnread(conversationId, 0);
        RecalcTotalUnread();
        MessengerToastNotifier.Cancel(conversationId);

        var incomingIds = messages
            .Where(m => MessengerReadReceiptPersist.IsIncomingEligibleForReaderPersist(
                m.IsDateSeparator, m.IsFromMe, m.EntityId))
            .Select(m => m.EntityId)
            .Where(id => _readReceiptNotified.Add(id))
            .ToList();

        // Groups: Prefer Api Soft receipts (NFR-API-MGC-RR1). Prefer Api auto-emits message_read.
        if (isGroup)
        {
            if (incomingIds.Count == 0) return;
            await PreferApiMarkGroupReadAsync(conversationId, incomingIds);
            return;
        }

        if (incomingIds.Count == 0) return;

        // Durable mark on the reader tip — do not wait for sender HandleMessageRead Persist.
        foreach (var id in incomingIds)
            await PersistStatusReadAsync(id);

        var payload = new
        {
            messageIds = incomingIds.Select(id => id.ToString()).ToArray(),
            peerId = _authService.CurrentToken?.UserId.ToString()
        };
        await NotifyRealtimeAsync("message_read", conversationId.ToString(), payload);
    }

    private async Task PreferApiMarkGroupReadAsync(Guid conversationGroupId, IReadOnlyList<Guid> messageIds)
    {
        try
        {
            var path = MessengerGroupMarkReadPreferApi.BuildBatchReadPath(conversationGroupId);
            var body = MessengerGroupMarkReadPreferApi.BuildBatchBody(messageIds);
            await _httpClient.PostAsJsonAsync(path, body);
        }
        catch
        {
            /* Network/soft-fail — local watermark already cleared UI; never invent ParentIds */
        }
    }

    public async Task RefreshUnreadFromServerAsync()
    {
        if (_authService.CurrentToken == null) return;
        var myUserId = _authService.CurrentToken.UserId;
        var contacts = Contacts.ToList();
        if (contacts.Count == 0) return;

        // Prod GetEntities parentIds:[MESSAGE] alone → []/miss (AT-UN-1/2).
        // 1:1: per-peer ConversationUserIds; groups: Prefer Api GET …/unread.
        try
        {
            var jobs = contacts.Select(async contact =>
            {
                var n = 0;
                try
                {
                    if (contact.IsGroup)
                    {
                        var path = MessengerGroupMarkReadPreferApi.BuildUnreadPath(contact.Id);
                        var resp = await _httpClient.GetAsync(path);
                        if (resp.IsSuccessStatusCode)
                        {
                            await using var stream = await resp.Content.ReadAsStreamAsync();
                            using var doc = await JsonDocument.ParseAsync(stream);
                            n = MessengerGroupMarkReadPreferApi.ParseUnreadCount(doc.RootElement);
                        }
                    }
                    else
                    {
                        var response = await _httpClient.PostAsJsonAsync(
                            "api/Entities/GetEntities",
                            new GetEntitiesContract
                            {
                                ParentIds = new[] { SystemEntities.Message },
                                IncludeValues = true,
                                Skip = 0,
                                Take = MessengerPeerUnread.BadgePageTake,
                                ConversationUserIds = BuildConversationUserIds(myUserId, contact.Id)
                            });
                        if (response.IsSuccessStatusCode)
                        {
                            var rows = await response.Content
                                .ReadFromJsonAsync<List<GetEntitiesResult>>();
                            n = MessengerPeerUnread.CountUnreadInPeerConversation(
                                rows,
                                myUserId,
                                contact.Id,
                                _readStore.GetOpenedUtc(contact.Id),
                                NormalizeUtc);
                        }
                    }
                }
                catch
                {
                    n = 0;
                }

                return (contact.Id, n);
            });

            var results = await Task.WhenAll(jobs);
            foreach (var (id, n) in results)
                UpdateContactUnread(id, n);
            RecalcTotalUnread();
        }
        catch { /* ignore */ }
    }

    private void UpdateContactUnread(Guid contactId, int count)
    {
        var c = Contacts.FirstOrDefault(x => x.Id == contactId);
        if (c != null) c.UnreadCount = count;
    }

    private void RecalcTotalUnread()
    {
        // AT-UN-6: taskbar overlay = sum of Chats row unread (1:1 and groups).
        TotalUnread = Contacts.Sum(c => c.UnreadCount);
    }
}

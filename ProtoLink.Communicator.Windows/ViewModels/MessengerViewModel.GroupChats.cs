using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class MessengerViewModel
{
    /// <summary>
    /// Prefer Api Chats-union groups into the same Contacts list (CHATS1). Peers stay on UserContacts bag.
    /// NDC1: after successful Prefer Api chats, drop local groups omitted by Api (ghost seed).
    /// </summary>
    private async Task MergeGroupChatsFromApiAsync(int generation, CancellationToken cancellationToken)
    {
        try
        {
            var response = await MessengerChatLoad.AwaitWithinBudgetAsync(
                _httpClient.GetAsync(MessengerChatsUnion.ChatsPath, cancellationToken),
                cancellationToken).ConfigureAwait(true);
            if (generation != _contactsLoadGeneration) return;
            if (!response.IsSuccessStatusCode) return;

            var json = await MessengerChatLoad.AwaitWithinBudgetAsync(
                response.Content.ReadAsStringAsync(cancellationToken),
                cancellationToken).ConfigureAwait(true);
            if (generation != _contactsLoadGeneration) return;

            var groups = MessengerChatsUnion.GroupRowsOnly(MessengerChatsUnion.ParseRows(json));
            var apiGroupIds = groups
                .Where(r => r.ConversationGroupId is Guid)
                .Select(r => r.ConversationGroupId!.Value)
                .ToList();

            var ownerId = _authService.CurrentToken?.UserId ?? Guid.Empty;
            var snapshot = Contacts.ToList();
            var omitted = MessengerNdcGhostDrop.OmittedGroupIds(
                snapshot,
                apiGroupIds,
                c => c.IsGroup,
                c => c.Id);
            if (ownerId != Guid.Empty)
            {
                foreach (var ghostId in omitted)
                    _diskCache.DeleteGroupMessagesAsap(ownerId, ghostId);
            }

            var kept = MessengerNdcGhostDrop.DropOmittedGroups(
                snapshot,
                apiGroupIds,
                c => c.IsGroup,
                c => c.Id);

            Contacts.Clear();
            foreach (var row in kept)
                Contacts.Add(row);

            foreach (var row in groups)
            {
                var groupId = row.ConversationGroupId!.Value;
                var existing = Contacts.FirstOrDefault(c => c.IsGroup && c.Id == groupId);
                var title = string.IsNullOrWhiteSpace(row.Title) ? groupId.ToString("D") : row.Title;
                if (existing != null)
                {
                    if (!string.Equals(existing.Name, title, StringComparison.Ordinal))
                    {
                        var idx = Contacts.IndexOf(existing);
                        if (idx >= 0)
                            Contacts[idx] = MessengerContactUnreadPaint.CloneWithName(existing, title);
                    }
                    continue;
                }

                Contacts.Add(MessengerContactUnreadPaint.Create(groupId, title, isGroup: true));
            }

            if (MessengerNdcGhostDrop.IsSelectedGroupDropped(
                    SelectedContact?.Id,
                    SelectedContact?.IsGroup == true,
                    apiGroupIds))
            {
                SelectedContact = null;
                Messages.Clear();
                IsChatLoading = false;
            }

            OnPropertyChanged(nameof(ShowContactsEmpty));
        }
        catch (Exception ex) when (ApiExceptionHelper.IsExpectedConnectivityFailure(ex)
                                   || MessengerChatLoad.ShouldClearLoadingOnFault(ex))
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static GetEntitiesContract BuildConversationHistoryContract(
        Guid myUserId,
        Contact chat,
        int skip,
        int take)
    {
        var contract = new GetEntitiesContract
        {
            ParentIds = new[] { SystemEntities.Message },
            IncludeValues = true,
            Skip = skip,
            Take = take
        };
        if (chat.IsGroup)
            contract.ConversationGroupId = chat.Id;
        else
            contract.ConversationUserIds = BuildConversationUserIds(myUserId, chat.Id);
        return contract;
    }

    private async Task<List<MessageViewModel>> MapConversationMessagesAsync(
        IReadOnlyList<GetEntitiesResult> rows,
        Guid myUserId,
        string myStr,
        Contact chat,
        CancellationToken cancellationToken)
    {
        var myLogin = await GetUserLoginAsync(myUserId, cancellationToken).ConfigureAwait(true);
        string? peerLogin = null;
        if (!chat.IsGroup)
            peerLogin = await GetUserLoginAsync(chat.Id, cancellationToken).ConfigureAwait(true);

        var senderCache = new Dictionary<Guid, string> { [myUserId] = myLogin };
        var list = new List<MessageViewModel>();
        foreach (var msg in rows)
        {
            if (msg.Values == null) continue;
            string? sender = null;
            foreach (var val in msg.Values)
            {
                if (val is EntityValue ev && ev.Type == "StringValue")
                {
                    var s = ev.Value?.ToString();
                    if (s != null && s.StartsWith("sender:", StringComparison.OrdinalIgnoreCase))
                        sender = s.Substring(7);
                }
            }

            // NFR-API-MSG-MED1 FE gate: sender: OR UserWhoCreatedId.
            var isFromMe = string.Equals(sender, myStr, StringComparison.OrdinalIgnoreCase)
                           || (msg.UserWhoCreatedId is Guid created && created == myUserId);
            string displayName;
            if (isFromMe)
            {
                displayName = myLogin;
            }
            else if (!chat.IsGroup)
            {
                displayName = peerLogin ?? chat.Name;
            }
            else if (Guid.TryParse(sender, out var senderId) && senderId != Guid.Empty)
            {
                if (!senderCache.TryGetValue(senderId, out displayName!))
                {
                    displayName = await GetUserLoginAsync(senderId, cancellationToken).ConfigureAwait(true);
                    senderCache[senderId] = displayName;
                }
            }
            else
            {
                displayName = sender ?? "?";
            }

            var vm = ParseMessage(msg, isFromMe, displayName);
            if (vm == null) continue;
            if (chat.IsGroup)
                vm.ConversationGroupId = chat.Id;
            else
                vm.PartnerUserId = chat.Id;
            list.Add(vm);
        }

        return list;
    }
}

using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Windows.Input;
using ProtoLink.Communicator.Windows.Dialogs;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class MessengerViewModel
{
    private void InitNdcCommands()
    {
        CreateGroupCommand = new RelayCommand(_ => ShowCreateGroupDialog());
        LeaveGroupCommand = new RelayCommand(
            p => _ = LeaveMessengerGroupAsync(ResolveContactForCopy(p)),
            p => ResolveContactForCopy(p)?.IsGroup == true);
        HidePeerChatCommand = new RelayCommand(
            p => HidePeerChat(ResolveContactForCopy(p)),
            p =>
            {
                var c = ResolveContactForCopy(p);
                if (c == null || c.IsGroup) return false;
                return MessengerPeerHideForMe.CanHidePeer(
                    isGroup: false,
                    selfUserId: _authService.CurrentToken?.UserId,
                    partnerUserId: c.Id);
            });
    }

    public ICommand CreateGroupCommand { get; private set; } = null!;
    public ICommand LeaveGroupCommand { get; private set; } = null!;
    public ICommand HidePeerChatCommand { get; private set; } = null!;

    /// <summary>NDC1 create group — Prefer Api CreateGroup only (≥2 other contacts + title).</summary>
    private void ShowCreateGroupDialog()
    {
        var me = _authService.CurrentToken?.UserId;
        if (me is not Guid self || self == Guid.Empty) return;
        var peers = Contacts.Where(c => !c.IsGroup && c.Id != self).ToList();
        if (!MessengerCreateGroupDialog.TryPick(peers, out var others, out var title))
            return;
        _ = CreateMessengerGroupAsync(others, title!);
    }

    private async Task CreateMessengerGroupAsync(IReadOnlyList<Guid> otherMemberIds, string title)
    {
        var me = _authService.CurrentToken?.UserId;
        if (me is not Guid self || self == Guid.Empty) return;
        if (!MessengerGroupCreatePreferApi.CanSubmit(otherMemberIds, title))
        {
            StatusText = "Pick ≥2 contacts and a title to create a group";
            return;
        }

        IReadOnlyList<Guid> members;
        try
        {
            members = MessengerGroupCreatePreferApi.MemberUserIdsForRequest(self, otherMemberIds);
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            return;
        }

        try
        {
            var body = new
            {
                title = title.Trim(),
                memberUserIds = members
            };
            var response = await _httpClient.PostAsJsonAsync(
                MessengerGroupCreatePreferApi.CreatePath,
                body).ConfigureAwait(true);
            var raw = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
            if (!response.IsSuccessStatusCode)
            {
                var detail = raw.Length > 400 ? raw[..400] : raw;
                StatusText = $"Create group failed: HTTP {(int)response.StatusCode} {detail}".Trim();
                return;
            }

            var parsed = MessengerGroupCreatePreferApi.ParseCreateResponse(raw);
            if (parsed == null || parsed.GroupId == Guid.Empty)
            {
                StatusText = "Create group failed: missing groupId";
                return;
            }

            var display = string.IsNullOrWhiteSpace(parsed.Title) ? title.Trim() : parsed.Title;
            var existing = Contacts.FirstOrDefault(c => c.IsGroup && c.Id == parsed.GroupId);
            if (existing != null)
            {
                var idx = Contacts.IndexOf(existing);
                if (idx >= 0 && !string.Equals(existing.Name, display, StringComparison.Ordinal))
                {
                    Contacts[idx] = new Contact
                    {
                        Id = parsed.GroupId,
                        Name = display,
                        IsGroup = true,
                        UnreadCount = existing.UnreadCount
                    };
                }
            }
            else
            {
                Contacts.Add(new Contact
                {
                    Id = parsed.GroupId,
                    Name = display,
                    IsGroup = true
                });
            }

            StatusText = parsed.Reused ? "Opened existing group" : "Group created";
            PersistContactsDiskAsap(self);
            var open = Contacts.FirstOrDefault(c => c.IsGroup && c.Id == parsed.GroupId);
            if (open != null)
                SelectedContact = open;
            OnPropertyChanged(nameof(ShowContactsEmpty));
        }
        catch (Exception ex) when (ApiExceptionHelper.IsExpectedConnectivityFailure(ex))
        {
            StatusText = "Create group failed: offline";
        }
        catch (Exception ex)
        {
            StatusText = "Create group failed: " + ex.Message;
        }
    }

    /// <summary>NDC1 / LEAVE1 Prefer Api self-leave. Never SoftHide / DeleteEntity / invent ParentIds.</summary>
    private async Task LeaveMessengerGroupAsync(Contact? contact)
    {
        if (contact == null || !contact.IsGroup) return;
        var me = _authService.CurrentToken?.UserId;
        if (me is not Guid self || self == Guid.Empty) return;
        var groupId = contact.Id;
        if (groupId == Guid.Empty) return;

        var confirm = System.Windows.MessageBox.Show(
            "Leave this group via Prefer Api? You will drop the Chats row; remainers keep the thread.",
            "Leave group",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        // AT-NDC-5: Prefer Api leave only — SoftHide/DeleteEntity leave forbidden.
        if (MessengerGroupLeavePreferApi.IsSoftHideLeaveAllowed()
            || MessengerGroupLeavePreferApi.IsDeleteEntityLeaveAllowed()
            || MessengerGroupLeavePreferApi.IsClientParentIdsLeaveAllowed())
        {
            StatusText = "Leave group blocked: SoftHide/DeleteEntity leave forbidden";
            return;
        }

        var path = MessengerGroupLeavePreferApi.BuildLeavePath(groupId);
        try
        {
            using var content = new StringContent("{}", Encoding.UTF8, "application/json");
            var response = await _httpClient.PostAsync(path, content).ConfigureAwait(true);
            if (!response.IsSuccessStatusCode)
            {
                var detail = (await response.Content.ReadAsStringAsync().ConfigureAwait(true));
                if (detail.Length > 400) detail = detail[..400];
                StatusText = $"Leave group failed: HTTP {(int)response.StatusCode} {detail} (Prefer Api {path})".Trim();
                return;
            }

            if (!MessengerGroupLeavePreferApi.ShouldDropChatsRowAfterLeaveHttp(true))
                return;

            _diskCache.DeleteGroupMessagesAsap(self, groupId);
            var clearSelected = SelectedContact?.IsGroup == true && SelectedContact.Id == groupId;
            for (var i = Contacts.Count - 1; i >= 0; i--)
            {
                if (Contacts[i].IsGroup && Contacts[i].Id == groupId)
                    Contacts.RemoveAt(i);
            }

            if (clearSelected)
            {
                SelectedContact = null;
                Messages.Clear();
                IsChatLoading = false;
            }

            StatusText = "Left group";
            PersistContactsDiskAsap(self);
            OnPropertyChanged(nameof(ShowContactsEmpty));
        }
        catch (Exception ex) when (ApiExceptionHelper.IsExpectedConnectivityFailure(ex))
        {
            StatusText = "Leave group failed: offline";
        }
        catch (Exception ex)
        {
            StatusText = "Leave group failed: " + ex.Message;
        }
    }

    /// <summary>NDC1 1:1 hide-for-me — local omit only; no message DeleteEntity / Cloud revoke.</summary>
    private void HidePeerChat(Contact? contact)
    {
        if (contact == null || contact.IsGroup) return;
        var me = _authService.CurrentToken?.UserId;
        if (me is not Guid self || self == Guid.Empty) return;
        if (!MessengerPeerHideForMe.CanHidePeer(false, self, contact.Id))
            return;

        var nextHidden = MessengerPeerHideForMe.WithHiddenPartner(
            _diskCache.TryLoadHiddenPeerIds(self),
            contact.Id);
        _diskCache.SaveHiddenPeerIdsAsap(self, nextHidden);

        var clearSelected = SelectedContact?.IsGroup != true && SelectedContact?.Id == contact.Id;
        for (var i = Contacts.Count - 1; i >= 0; i--)
        {
            if (!Contacts[i].IsGroup && Contacts[i].Id == contact.Id)
                Contacts.RemoveAt(i);
        }

        if (clearSelected)
        {
            SelectedContact = null;
            Messages.Clear();
            IsChatLoading = false;
        }

        StatusText = "Chat hidden";
        // Intentional peer omit — allow disk shrink (peer-count guard would otherwise keep the row).
        PersistContactsDiskAsap(self, allowIntentionalPeerShrink: true);
        OnPropertyChanged(nameof(ShowContactsEmpty));
    }

    private void ApplyHiddenPeerOmit(Guid ownerUserId)
    {
        if (ownerUserId == Guid.Empty || Contacts.Count == 0) return;
        var hidden = _diskCache.TryLoadHiddenPeerIds(ownerUserId);
        if (hidden.Count == 0) return;
        var next = MessengerPeerHideForMe.OmitHiddenPeers(
            Contacts.ToList(),
            hidden,
            c => c.IsGroup,
            c => c.Id);
        if (next.Count == Contacts.Count) return;
        Contacts.Clear();
        foreach (var row in next)
            Contacts.Add(row);
        if (SelectedContact != null
            && !SelectedContact.IsGroup
            && hidden.Contains(SelectedContact.Id))
        {
            SelectedContact = null;
            Messages.Clear();
            IsChatLoading = false;
        }
        OnPropertyChanged(nameof(ShowContactsEmpty));
    }
}

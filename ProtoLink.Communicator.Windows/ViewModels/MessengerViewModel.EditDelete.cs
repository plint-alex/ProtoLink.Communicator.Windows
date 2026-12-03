using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Input;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class MessengerViewModel
{
    private MessageViewModel? _editingMessage;

    /// <summary>Parameter: lasting <see cref="MessageViewModel"/> from bubble ContextMenu (M15 Edit).</summary>
    public ICommand EditMessageCommand { get; private set; } = null!;

    /// <summary>Parameter: lasting <see cref="MessageViewModel"/> from bubble ContextMenu (M15 Delete).</summary>
    public ICommand DeleteMessageCommand { get; private set; } = null!;

    public ICommand CancelEditMessageCommand { get; private set; } = null!;

    public bool IsEditingMessage => _editingMessage != null;

    public string EditingBannerText =>
        IsEditingMessage
            ? (ShareAccountStrings.IsRussian(_uiLanguage) ? "Редактирование сообщения" : "Editing message")
            : string.Empty;

    public string CancelEditLabel =>
        ShareAccountStrings.IsRussian(_uiLanguage) ? "Отмена" : "Cancel";

    public string ComposerSendLabel =>
        IsEditingMessage
            ? (ShareAccountStrings.IsRussian(_uiLanguage) ? "Сохранить" : "Save")
            : "Send";

    private void InitEditDeleteCommands()
    {
        EditMessageCommand = new RelayCommand(
            p => BeginEditMessage(p as MessageViewModel),
            p => CanEditMessage(p as MessageViewModel));
        DeleteMessageCommand = new RelayCommand(
            async p => await DeleteMessageAsync(p as MessageViewModel),
            p => CanDeleteMessage(p as MessageViewModel));
        CancelEditMessageCommand = new RelayCommand(
            _ => CancelEditMessage(),
            _ => IsEditingMessage);
    }

    public static bool CanEditMessage(MessageViewModel? message) =>
        message != null
        && MessengerEditDeletePreferApi.CanSenderMutate(
            message.IsFromMe,
            message.IsDateSeparator,
            message.IsDeleted,
            message.EntityId);

    public static bool CanDeleteMessage(MessageViewModel? message) => CanEditMessage(message);

    private void BeginEditMessage(MessageViewModel? message)
    {
        if (!CanEditMessage(message)) return;
        _editingMessage = message;
        MessageText = message!.Text ?? string.Empty;
        NotifyEditModeChanged();
    }

    private void CancelEditMessage()
    {
        if (_editingMessage == null) return;
        _editingMessage = null;
        MessageText = string.Empty;
        NotifyEditModeChanged();
    }

    private void NotifyEditModeChanged()
    {
        OnPropertyChanged(nameof(IsEditingMessage));
        OnPropertyChanged(nameof(EditingBannerText));
        OnPropertyChanged(nameof(ComposerSendLabel));
        CommandManager.InvalidateRequerySuggested();
    }

    private bool CanSendOrSaveNow()
    {
        if (_editingMessage != null)
        {
            return MessengerEditDeletePreferApi.CanSaveEditedBody(
                MessageText,
                _editingMessage.AttachmentIds.Count);
        }

        return SelectedContact != null
               && (!string.IsNullOrWhiteSpace(MessageText) || PendingAttachments.Count > 0);
    }

    private async Task SendOrSaveAsync()
    {
        if (_editingMessage != null)
        {
            await SaveEditedMessageAsync().ConfigureAwait(true);
            return;
        }

        await SendMessageAsync().ConfigureAwait(true);
    }

    private async Task SaveEditedMessageAsync()
    {
        var target = _editingMessage;
        if (target == null || !CanEditMessage(target)) return;

        if (MessengerEditDeletePreferApi.IsSoftHideDeleteAllowed()
            || MessengerEditDeletePreferApi.IsRawUpdateEntityEditDeleteAllowed()
            || MessengerEditDeletePreferApi.IsClientParentIdsEditDeleteAllowed())
        {
            StatusText = "Edit blocked: SoftHide/UpdateEntity lasting path forbidden";
            return;
        }

        if (!MessengerEditDeletePreferApi.CanSaveEditedBody(MessageText, target.AttachmentIds.Count))
        {
            StatusText = ShareAccountStrings.IsRussian(_uiLanguage)
                ? "Текст не может быть пустым"
                : "Message text cannot be empty";
            return;
        }

        var path = MessengerEditDeletePreferApi.BuildEditPath(target.EntityId);
        var bodyJson = JsonSerializer.Serialize(MessengerEditDeletePreferApi.BuildEditBody(MessageText));
        try
        {
            using var content = new StringContent(bodyJson, Encoding.UTF8, "application/json");
            var response = await _httpClient.PutAsync(path, content).ConfigureAwait(true);
            var raw = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
            if (!response.IsSuccessStatusCode)
            {
                if (raw.Length > 400) raw = raw[..400];
                StatusText = $"Edit failed: HTTP {(int)response.StatusCode} {raw}".Trim();
                return;
            }

            var parsed = MessengerEditDeletePreferApi.ParseEditResponse(raw);
            target.Text = MessageText?.TrimEnd() ?? string.Empty;
            target.IsEdited = true;
            target.IsDeleted = false;
            OnPropertyChanged(nameof(Messages));
            _editingMessage = null;
            MessageText = string.Empty;
            NotifyEditModeChanged();
            if (SelectedContact != null && _authService.CurrentToken != null)
            {
                PersistMessagesDiskAsap(
                    _authService.CurrentToken.UserId,
                    SelectedContact.Id,
                    _cachedMessages.GetValueOrDefault(SelectedContact.Id) ?? Messages.ToList(),
                    SelectedContact.IsGroup);
            }

            if (parsed == null)
                StatusText = null;
        }
        catch (Exception ex)
        {
            StatusText = "Edit failed: " + ex.Message;
        }
    }

    private async Task DeleteMessageAsync(MessageViewModel? message)
    {
        if (!CanDeleteMessage(message)) return;
        var target = message!;

        if (MessengerEditDeletePreferApi.IsSoftHideDeleteAllowed()
            || MessengerEditDeletePreferApi.IsRawUpdateEntityEditDeleteAllowed()
            || MessengerEditDeletePreferApi.IsClientParentIdsEditDeleteAllowed())
        {
            StatusText = "Delete blocked: SoftHide/UpdateEntity lasting path forbidden";
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            ShareAccountStrings.DeleteMessageConfirm(_uiLanguage),
            ShareAccountStrings.DeleteMessageLabel(_uiLanguage),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        var path = MessengerEditDeletePreferApi.BuildDeletePath(target.EntityId);
        try
        {
            using var content = new StringContent("{}", Encoding.UTF8, "application/json");
            var response = await _httpClient.PostAsync(path, content).ConfigureAwait(true);
            var raw = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
            if (!response.IsSuccessStatusCode)
            {
                if (raw.Length > 400) raw = raw[..400];
                StatusText = $"Delete failed: HTTP {(int)response.StatusCode} {raw}".Trim();
                return;
            }

            _ = MessengerEditDeletePreferApi.ParseDeleteResponse(raw);
            ApplyLocalDeletedTombstone(target);
            if (_editingMessage?.EntityId == target.EntityId)
                CancelEditMessage();

            if (SelectedContact != null && _authService.CurrentToken != null)
            {
                PersistMessagesDiskAsap(
                    _authService.CurrentToken.UserId,
                    SelectedContact.Id,
                    _cachedMessages.GetValueOrDefault(SelectedContact.Id) ?? Messages.ToList(),
                    SelectedContact.IsGroup);
            }
        }
        catch (Exception ex)
        {
            StatusText = "Delete failed: " + ex.Message;
        }
    }

    private void ApplyLocalDeletedTombstone(MessageViewModel target)
    {
        target.IsDeleted = true;
        target.IsEdited = false;
        target.Text = string.Empty;
        target.DeletedTombstoneText = ShareAccountStrings.MessageDeletedTombstone(_uiLanguage);
        target.Attachments.Clear();
        target.AttachmentsBound = false;
    }
}

using System.Text;
using System.Windows.Input;
using ProtoLink.Communicator.Windows.Navigation;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class MessengerViewModel
{
    /// <summary>Parameter: lasting mine group <see cref="MessageViewModel"/> — MRA1 who-read.</summary>
    public ICommand ShowMessageReadersCommand { get; private set; } = null!;

    public string WhoReadLabel => ShareAccountStrings.WhoReadLabel(_uiLanguage);

    private void InitReadersCommands()
    {
        ShowMessageReadersCommand = new RelayCommand(
            async p => await ShowMessageReadersAsync(p as MessageViewModel),
            p => CanShowMessageReaders(p as MessageViewModel));
    }

    /// <summary>
    /// MRA1/MS2: on-demand readers for lasting group messages — always for mine;
    /// peer when Prefer Api already has named reader Parents (cheap path).
    /// </summary>
    public static bool CanShowMessageReaders(MessageViewModel? message) =>
        message is { IsDateSeparator: false, IsDeleted: false }
        && message.ConversationGroupId != Guid.Empty
        && message.EntityId != Guid.Empty
        && (message.IsFromMe || message.ReaderUserIds.Count > 0);

    /// <summary>Format readers body for dialog / tests (empty → emptyLabel).</summary>
    public static string FormatReadersDetailBody(IReadOnlyList<string> names, string emptyLabel)
    {
        if (names == null || names.Count == 0)
            return emptyLabel;
        var sb = new StringBuilder();
        foreach (var n in names)
        {
            if (string.IsNullOrWhiteSpace(n)) continue;
            if (sb.Length > 0) sb.AppendLine();
            sb.Append(n.Trim());
        }
        return sb.Length == 0 ? emptyLabel : sb.ToString();
    }

    private async Task ShowMessageReadersAsync(MessageViewModel? message)
    {
        if (!CanShowMessageReaders(message)) return;

        var names = new List<string>();
        foreach (var readerId in message!.ReaderUserIds)
        {
            if (readerId == Guid.Empty) continue;
            var login = await GetUserLoginAsync(readerId).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(login))
                names.Add(login);
        }

        var body = FormatReadersDetailBody(names, ShareAccountStrings.NoOneHasReadYet(_uiLanguage));
        var title = ShareAccountStrings.WhoReadTitle(_uiLanguage);
        System.Windows.MessageBox.Show(
            body,
            title,
            System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Information);
    }
}

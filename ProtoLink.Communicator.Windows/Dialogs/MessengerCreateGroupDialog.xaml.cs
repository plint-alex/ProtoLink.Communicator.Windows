using System.Windows;
using System.Windows.Controls;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;

namespace ProtoLink.Communicator.Windows.Dialogs;

public partial class MessengerCreateGroupDialog : Window
{
    public MessengerCreateGroupDialog(IReadOnlyList<Contact> peers)
    {
        InitializeComponent();
        PeersList.ItemsSource = peers;
    }

    public IReadOnlyList<Guid> SelectedOtherIds { get; private set; } = Array.Empty<Guid>();
    public string GroupTitle { get; private set; } = string.Empty;

    public static bool TryPick(
        IReadOnlyList<Contact> peers,
        out IReadOnlyList<Guid> otherIds,
        out string? title)
    {
        var dlg = new MessengerCreateGroupDialog(peers)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        if (dlg.ShowDialog() == true)
        {
            otherIds = dlg.SelectedOtherIds;
            title = dlg.GroupTitle;
            return true;
        }

        otherIds = Array.Empty<Guid>();
        title = null;
        return false;
    }

    private void OnSelectionChanged(object sender, TextChangedEventArgs e) => UpdateCanCreate();

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCanCreate();

    private void UpdateCanCreate()
    {
        var selected = PeersList.SelectedItems
            .OfType<Contact>()
            .Select(c => c.Id)
            .ToList();
        CreateButton.IsEnabled = MessengerGroupCreatePreferApi.CanSubmit(selected, TitleBox.Text);
    }

    private void OnCreateClick(object sender, RoutedEventArgs e)
    {
        SelectedOtherIds = PeersList.SelectedItems
            .OfType<Contact>()
            .Select(c => c.Id)
            .ToList();
        GroupTitle = TitleBox.Text?.Trim() ?? string.Empty;
        if (!MessengerGroupCreatePreferApi.CanSubmit(SelectedOtherIds, GroupTitle))
            return;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

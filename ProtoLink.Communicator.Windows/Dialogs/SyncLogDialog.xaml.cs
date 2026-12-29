using System.Linq;
using System.Windows;
using ProtoLink.Communicator.Windows.Services.Sync;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.Dialogs;

/// <summary>LFB1 AT-LFB1-8: modeless Sync log popup so Cloud nav stays usable.</summary>
public partial class SyncLogDialog : Window
{
    private MappedSyncLog? _log;

    public SyncLogDialog()
    {
        InitializeComponent();
        Closed += (_, _) => Detach();
    }

    public static void Show(MappedSyncLog log)
    {
        if (CommunicatorCleanExit.ShouldSuppressErrorUi)
            return;

        void ShowCore()
        {
            if (CommunicatorCleanExit.ShouldSuppressErrorUi)
                return;
            var existing = System.Windows.Application.Current?.Windows.OfType<SyncLogDialog>()
                .FirstOrDefault(w => w.IsVisible);
            if (existing != null)
            {
                existing.Attach(log);
                existing.Activate();
                return;
            }

            var dlg = new SyncLogDialog();
            dlg.Attach(log);
            var main = System.Windows.Application.Current?.MainWindow;
            if (main is { IsLoaded: true } && main.IsVisible)
                dlg.Owner = main;
            dlg.Show();
            dlg.Activate();
        }

        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp == null)
            return;
        if (disp.CheckAccess())
            ShowCore();
        else
            disp.BeginInvoke(ShowCore);
    }

    private void Attach(MappedSyncLog log)
    {
        Detach();
        _log = log;
        _log.Changed += OnLogChanged;
        RefreshText();
    }

    private void Detach()
    {
        if (_log == null)
            return;
        _log.Changed -= OnLogChanged;
        _log = null;
    }

    private void OnLogChanged()
    {
        var disp = Dispatcher;
        if (disp.CheckAccess())
            RefreshText();
        else
            disp.BeginInvoke(RefreshText);
    }

    private void RefreshText()
    {
        LogTextBox.Text = _log?.SnapshotText() ?? "No Sync log yet.";
        LogTextBox.CaretIndex = LogTextBox.Text.Length;
        LogTextBox.ScrollToEnd();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(LogTextBox.Text);
        }
        catch
        {
            /* clipboard can be locked by another process */
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}

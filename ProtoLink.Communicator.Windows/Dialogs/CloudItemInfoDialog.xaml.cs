using System.Windows;
using System.Windows.Controls;
using FontFamily = System.Windows.Media.FontFamily;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.Dialogs;

/// <summary>QDN1 — CIP2 facts-only Info popup (Close dismiss only).</summary>
public partial class CloudItemInfoDialog : Window
{
    public CloudItemInfoDialog()
    {
        InitializeComponent();
    }

    public static void Show(CloudItemInfoFacts.Snapshot snapshot, Window? owner = null)
    {
        var dlg = new CloudItemInfoDialog
        {
            Owner = owner ?? System.Windows.Application.Current?.MainWindow,
            Title = string.IsNullOrWhiteSpace(snapshot.Title) ? "Info" : snapshot.Title
        };
        dlg.TitleText.Text = string.IsNullOrWhiteSpace(snapshot.Title) ? "Info" : snapshot.Title;
        foreach (var (label, value) in CloudItemInfoFacts.Rows(snapshot))
        {
            dlg.FactsPanel.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 2),
                Foreground = System.Windows.SystemColors.GrayTextBrush
            });
            dlg.FactsPanel.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
                FontFamily = label == "Id" ? new FontFamily("Consolas") : dlg.FontFamily
            });
        }

        if (dlg.FactsPanel.Children.Count == 0)
        {
            dlg.FactsPanel.Children.Add(new TextBlock
            {
                Text = "No details available.",
                FontSize = 13,
                Foreground = System.Windows.SystemColors.GrayTextBrush
            });
        }

        dlg.ShowDialog();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        DialogResultGuard.TrySet(this, true);
        Close();
    }
}

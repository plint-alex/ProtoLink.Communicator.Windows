using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using WinForms = System.Windows.Forms;

namespace LocalFolderTreeSpike;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        Roots = new ObservableCollection<FolderNode>();
        Title = $"Local Folder Tree Spike (LTA1) — PID {Environment.ProcessId}";
        AutomationProperties.SetName(this, "Local Folder Tree Spike");
    }

    public ObservableCollection<FolderNode> Roots { get; }

    private void AddFolderButton_OnClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.FolderBrowserDialog
        {
            Description = "Pick a local folder root",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };

        if (dialog.ShowDialog() != WinForms.DialogResult.OK)
        {
            return;
        }

        var path = dialog.SelectedPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        if (Roots.Any(root => string.Equals(root.FullPath, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var displayName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(displayName))
        {
            displayName = path;
        }

        var root = new FolderNode(path, displayName);
        root.PrepareAsRoot();
        Roots.Add(root);
    }
}

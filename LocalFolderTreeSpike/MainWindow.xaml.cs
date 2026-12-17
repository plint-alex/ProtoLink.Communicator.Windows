using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace LocalFolderTreeSpike;

public partial class MainWindow : Window
{
    private const int RefreshSeconds = 15;

    private readonly LocalSpikeStateStore _store;
    private readonly SerialUpdateGuard _updateGuard = new();
    private readonly DispatcherTimer _refreshTimer;
    private LocalSpikeStateDocument _state;
    private string? _selectedFolderPath;

    public MainWindow()
        : this(new LocalSpikeStateStore())
    {
    }

    internal MainWindow(LocalSpikeStateStore store)
    {
        _store = store;
        InitializeComponent();
        DataContext = this;
        Roots = new ObservableCollection<FolderNode>();
        ChildrenRows = new ObservableCollection<ChildRow>();

        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "dev";
        Title = $"Local Folder Tree Spike (LSS1) {version} — PID {Environment.ProcessId}";
        AutomationProperties.SetName(this, "Local Folder Tree Spike");

        _state = _store.LoadOrEmpty();
        PaintRootsFromState();
        StatusText.Text = $"State: {_store.StateFilePath}";

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(RefreshSeconds)
        };
        _refreshTimer.Tick += (_, _) => _ = RunUpdateAsync(triggeredBy: "timer");
        Loaded += async (_, _) =>
        {
            if (_state.RootPaths.Count > 0)
            {
                await RunUpdateAsync(triggeredBy: "start");
            }

            _refreshTimer.Start();
        };
        Closed += (_, _) => _refreshTimer.Stop();
    }

    public ObservableCollection<FolderNode> Roots { get; }

    public ObservableCollection<ChildRow> ChildrenRows { get; }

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

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return;
        }

        if (_state.RootPaths.Any(root => string.Equals(root, fullPath, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _state.RootPaths.Add(fullPath);
        _store.Save(_state);
        PaintRootsFromState();
        _ = RunUpdateAsync(triggeredBy: "add");
    }

    private void RefreshNowButton_OnClick(object sender, RoutedEventArgs e) =>
        _ = RunUpdateAsync(triggeredBy: "manual");

    private void FolderTree_OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        _selectedFolderPath = e.NewValue is FolderNode node ? node.FullPath : null;
        PaintChildrenPanel();
    }

    private async Task RunUpdateAsync(string triggeredBy)
    {
        if (!_updateGuard.TryBegin())
        {
            StatusText.Text = $"Skipped overlapping update ({triggeredBy}). Guard busy.";
            return;
        }

        StatusText.Text = $"Updating… ({triggeredBy})";
        var rootsSnapshot = _state.RootPaths.ToArray();
        var previous = _state;

        try
        {
            var next = await Task.Run(() => LocalSpikeScanner.Scan(rootsSnapshot, previous)).ConfigureAwait(true);
            _state = next;
            _store.Save(_state);
            PaintRootsFromState();
            PaintChildrenPanel();
            StatusText.Text = $"Updated {_state.Items.Count} items · {_store.StateFilePath}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Update failed: {ex.Message}";
        }
        finally
        {
            _updateGuard.End();
        }
    }

    private void PaintRootsFromState()
    {
        var expanded = CollectExpandedPaths(Roots);
        Roots.Clear();

        foreach (var rootPath in _state.RootPaths)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
            {
                continue;
            }

            var displayName = Path.GetFileName(rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(displayName))
            {
                displayName = rootPath;
            }

            var root = new FolderNode(rootPath, displayName);
            root.PrepareAsRoot();
            Roots.Add(root);
        }

        RestoreExpanded(Roots, expanded);
    }

    private void PaintChildrenPanel()
    {
        ChildrenRows.Clear();
        if (string.IsNullOrWhiteSpace(_selectedFolderPath))
        {
            return;
        }

        foreach (var row in ChildrenProjector.ProjectDirectChildren(_state, _selectedFolderPath))
        {
            ChildrenRows.Add(row);
        }
    }

    private static HashSet<string> CollectExpandedPaths(IEnumerable<FolderNode> nodes)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
        {
            CollectExpandedPathsRecursive(node, set);
        }

        return set;
    }

    private static void CollectExpandedPathsRecursive(FolderNode node, HashSet<string> set)
    {
        if (node.IsExpanded)
        {
            set.Add(node.FullPath);
        }

        foreach (var child in node.Children)
        {
            CollectExpandedPathsRecursive(child, set);
        }
    }

    private static void RestoreExpanded(IEnumerable<FolderNode> nodes, HashSet<string> expanded)
    {
        foreach (var node in nodes)
        {
            if (expanded.Contains(node.FullPath))
            {
                node.IsExpanded = true;
                RestoreExpanded(node.Children, expanded);
            }
        }
    }
}

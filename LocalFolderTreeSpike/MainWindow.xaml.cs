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
    private readonly LocalFirstUpdatePipeline _pipeline = new();
    private readonly DispatcherTimer _refreshTimer;
    private LocalSpikeStateDocument _state;
    private string? _selectedFolderPath;
    private bool _suppressSelectionCapture;
    private LookMode _lookMode = LookMode.Combined;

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
        Title = $"Local Folder Tree Spike (LCO1) {version} — PID {Environment.ProcessId}";
        AutomationProperties.SetName(this, "Local Folder Tree Spike");

        // Local-first: paint saved metadata from SQLite before any cloud fetch (LFS1 held).
        var loaded = _store.LoadOrEmpty();
        _state = _pipeline.PaintLocalFirst(loaded);
        PaintRootsFromState();
        PaintChildrenPanel();
        UpdateLookChrome();
        StatusText.Text = $"Local-first paint · phase={_state.LastPaintPhase} · {_store.DatabaseFilePath}";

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

    internal LookMode ActiveLookMode => _lookMode;

    private void LookTab_OnChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.RadioButton { IsChecked: true } radio)
        {
            return;
        }

        var next = radio.Name switch
        {
            nameof(LocalLookTab) => LookMode.Local,
            nameof(CloudLookTab) => LookMode.Cloud,
            _ => LookMode.Combined
        };

        if (next == _lookMode)
        {
            return;
        }

        _lookMode = next;
        // SRP1 soft: keep expand + selection when path still exists under the new look.
        PaintRootsFromState();
        PaintChildrenPanel();
        UpdateLookChrome();
        StatusText.Text = $"Look={_lookMode} · phase={_state.LastPaintPhase} · {_store.DatabaseFilePath}";
    }

    private void UpdateLookChrome()
    {
        ChildrenPanelTitle.Text = $"Children ({_lookMode} look)";
    }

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
        // New root: Incomplete until scan+cloud (never invent Mapped green).
        if (!_state.Items.ContainsKey(fullPath))
        {
            _state.Items[fullPath] = new LocalItemRecord
            {
                FullPath = fullPath,
                Name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                IsDirectory = true,
                ChildrenMetaKnown = false,
                CloudMetaKnown = false,
                Chrome = SpikeChromeKind.Incomplete,
                StateUpdatedAt = DateTimeOffset.UtcNow
            };
        }

        SpikeStatusChrome.ApplyAll(_state);
        _store.Save(_state);
        PaintRootsFromState();
        _ = RunUpdateAsync(triggeredBy: "add");
    }

    private void RefreshNowButton_OnClick(object sender, RoutedEventArgs e) =>
        _ = RunUpdateAsync(triggeredBy: "manual");

    private void FolderTree_OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // Roots.Clear() during refresh fires null selection — do not wipe preserved path.
        if (_suppressSelectionCapture)
        {
            return;
        }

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
            var next = await Task.Run(() =>
            {
                var scanned = _pipeline.RunLocalScan(rootsSnapshot, previous);
                foreach (var root in scanned.RootPaths.ToArray())
                {
                    // Soft Ready disposable fixture: match local + intentional Update/Add/Remove marks.
                    var fixture = BuildSoftReadyFixture(scanned, root);
                    scanned = _pipeline.RunCloudReconcile(scanned, root, fixture);
                }

                return scanned;
            }).ConfigureAwait(true);

            _state = next;
            _store.Save(_state);
            PaintRootsFromState();
            PaintChildrenPanel();
            var plans = _state.Items.Values.Count(i => i.BytePlan != BytePlanKind.None);
            StatusText.Text =
                $"Updated {_state.Items.Count} items · look={_lookMode} · phase={_state.LastPaintPhase} · bytePlans={plans} · {_store.DatabaseFilePath}";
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

    /// <summary>
    /// Soft Ready fixture: mostly matching cloud meta, plus one Update / Remove / Add when possible
    /// so byte-plan markers are visible without SyncEngine.
    /// </summary>
    internal static IReadOnlyList<CloudFileSnapshot> BuildSoftReadyFixture(
        LocalSpikeStateDocument local,
        string rootPath)
    {
        var files = local.Items.Values
            .Where(i => !i.IsDirectory)
            .Select(i =>
            {
                var rootFull = Path.GetFullPath(rootPath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var full = Path.GetFullPath(i.FullPath);
                if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return full[(rootFull.Length + 1)..];
            })
            .Where(r => r is not null)
            .Cast<string>()
            .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string? omit = files.Count >= 2 ? files[^1] : null;
        (string RelativePath, long SizeBytes, string ContentHash)? ov = null;
        if (files.Count >= 1)
        {
            var first = files[0];
            ov = (first, 999_999, "lfs1-intentional-update-hash");
        }

        var extra = new List<CloudFileSnapshot>
        {
            new()
            {
                RelativePath = "_lfs1_cloud_only.txt",
                SizeBytes = 4,
                ContentHash = "lfs1-cloud-only"
            }
        };

        return CloudBytePlanReconciler.BuildMatchingFixture(
            local,
            rootPath,
            extraCloudOnly: extra,
            omitLocalRelativePaths: omit is null ? null : new[] { omit },
            overrideHashes: ov is null
                ? null
                : new[] { ov.Value });
    }

    private void PaintRootsFromState()
    {
        var expanded = CollectExpandedPaths(Roots);
        var selectedPath = _selectedFolderPath;
        TreeSelectionPreserve.EnsureAncestorsExpanded(expanded, selectedPath, _state.RootPaths);

        _suppressSelectionCapture = true;
        try
        {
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

                var chrome = ResolveTreeChrome(rootPath);
                var root = new FolderNode(rootPath, displayName, chrome);
                root.SetChromeLookup(LookupDisplayChrome);
                root.PrepareAsRoot();
                Roots.Add(root);
            }

            RestoreExpanded(Roots, expanded);
            ApplyChromeToTree(Roots);
            TreeSelectionPreserve.RestoreSelection(Roots, selectedPath);
            _selectedFolderPath = selectedPath;
        }
        finally
        {
            _suppressSelectionCapture = false;
        }
    }

    private SpikeChromeKind ResolveTreeChrome(string path)
    {
        if (!_state.Items.TryGetValue(path, out var record))
        {
            return SpikeChromeKind.Incomplete;
        }

        return LookFilter.DisplayChrome(record, _lookMode);
    }

    private SpikeChromeKind LookupDisplayChrome(string path)
    {
        if (_state.Items.TryGetValue(path, out var record))
        {
            return LookFilter.DisplayChrome(record, _lookMode);
        }

        var fromDb = _store.QueryChrome(path);
        if (fromDb is null)
        {
            return SpikeChromeKind.Incomplete;
        }

        // DB chrome alone is sync chrome — only invent it on Combined.
        return LookFilter.ShowsSyncStatusChrome(_lookMode) ? fromDb.Value : SpikeChromeKind.Incomplete;
    }

    private void ApplyChromeToTree(IEnumerable<FolderNode> nodes)
    {
        foreach (var node in nodes)
        {
            node.SetChromeLookup(LookupDisplayChrome);
            node.SetChrome(LookupDisplayChrome(node.FullPath));

            if (node.Children.Count > 0 && node.Children[0].DisplayName != "…")
            {
                ApplyChromeToTree(node.Children);
            }
        }
    }

    private void PaintChildrenPanel()
    {
        ChildrenRows.Clear();
        if (string.IsNullOrWhiteSpace(_selectedFolderPath))
        {
            return;
        }

        // LDB1: children panel queries SQLite by parent relative path (indexed).
        var fromDb = _store.QueryDirectChildren(_selectedFolderPath);
        foreach (var row in ChildrenProjector.ProjectRecords(fromDb, _lookMode))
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

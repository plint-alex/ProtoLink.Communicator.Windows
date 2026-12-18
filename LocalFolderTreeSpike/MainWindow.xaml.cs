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
        Title = $"Local Folder Tree Spike (THA1) {version} — PID {Environment.ProcessId}";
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
            var softFails = new List<string>();
            var cloudKinds = new List<string>();
            var next = await Task.Run(async () =>
            {
                var scanned = _pipeline.RunLocalScan(rootsSnapshot, previous, softFailures: softFails);
                var session = CommunicatorCloudSession.TryLoad();
                foreach (var root in scanned.RootPaths.ToArray())
                {
                    CloudSyncMapping? mapping = null;
                    var prefix = "";
                    var mapped = session is not null
                                 && CloudMappingResolver.TryResolve(session.Mappings, root, out mapping, out prefix);
                    var kind = CloudInventorySelector.Choose(session is not null, mapped);
                    IReadOnlyList<CloudFileSnapshot> cloudFiles;
                    if (kind == CloudInventoryKind.Live && session is not null && mapping is not null)
                    {
                        using var live = new LiveCloudInventoryClient(session);
                        cloudFiles = await live.ListFilesAsync(mapping.CloudFolderId, prefix).ConfigureAwait(false);
                        foreach (var fail in live.SoftFailures)
                        {
                            softFails.Add(fail);
                        }

                        cloudKinds.Add($"{Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}=live:{cloudFiles.Count}");
                    }
                    else
                    {
                        // Soft Ready disposable fixture: match local + intentional Update/Add/Remove marks,
                        // then LBS1 apply those plans as local byte ops (same serial update).
                        cloudFiles = BuildSoftReadyFixture(scanned, root);
                        cloudKinds.Add($"{Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}=fixture");
                    }

                    scanned = _pipeline.RunCloudReconcile(scanned, root, cloudFiles);
                    if (CloudInventorySelector.ShouldApplyBytePlans(kind))
                    {
                        scanned = _pipeline.RunBytePlanApply(scanned, root, cloudFiles, softFailures: softFails);
                    }
                }

                return scanned;
            }).ConfigureAwait(true);

            _state = next;
            _store.Save(_state);
            PaintRootsFromState();
            PaintChildrenPanel();
            var plans = _state.Items.Values.Count(i => i.BytePlan != BytePlanKind.None);
            var softNote = softFails.Count == 0 ? "" : $" · softFails={softFails.Count}";
            var cloudNote = cloudKinds.Count == 0 ? "" : " · cloud " + string.Join(",", cloudKinds);
            StatusText.Text =
                $"Updated {_state.Items.Count} items · look={_lookMode} · phase={_state.LastPaintPhase} · bytePlans={plans}{cloudNote}{softNote} · {_store.DatabaseFilePath}";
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
    /// so BytePlan marks appear; payloads enable LBS1 Apply without SyncEngine.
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

        // LBS1: Soft Ready debt is one-shot / idempotent so Apply does not eat user files every 15s.
        // Remove only targets an explicit demo leaf; Update only when bytes still differ; Add only when missing.
        const string removeDemoRel = "_lbs1_remove_me.txt";
        string? omit = files.FirstOrDefault(f =>
            string.Equals(f, removeDemoRel, StringComparison.OrdinalIgnoreCase));

        (string RelativePath, long SizeBytes, string ContentHash, byte[]? Payload)? ov = null;
        var firstLocal = files
            .FirstOrDefault(f =>
                !string.Equals(f, "_lfs1_cloud_only.txt", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(f, removeDemoRel, StringComparison.OrdinalIgnoreCase));
        if (firstLocal is not null)
        {
            var payload = SoftReadyPayload.IntentionalUpdate;
            var targetHash = SoftReadyPayload.Hash(payload);
            var fullFirst = Path.GetFullPath(Path.Combine(
                Path.GetFullPath(rootPath),
                firstLocal.Replace('/', Path.DirectorySeparatorChar)));
            var currentHash = local.Items.TryGetValue(fullFirst, out var row)
                ? row.ContentHash
                : null;
            if (!string.Equals(currentHash, targetHash, StringComparison.OrdinalIgnoreCase))
            {
                ov = (firstLocal, payload.LongLength, targetHash, payload);
            }
        }

        var extra = new List<CloudFileSnapshot>();
        var cloudOnlyFull = Path.GetFullPath(Path.Combine(
            Path.GetFullPath(rootPath),
            "_lfs1_cloud_only.txt"));
        if (!File.Exists(cloudOnlyFull)
            && !local.Items.ContainsKey(cloudOnlyFull))
        {
            extra.Add(SoftReadyPayload.File("_lfs1_cloud_only.txt", SoftReadyPayload.CloudOnly));
        }

        return CloudBytePlanReconciler.BuildMatchingFixture(
            local,
            rootPath,
            extraCloudOnly: extra.Count == 0 ? null : extra,
            omitLocalRelativePaths: omit is null ? null : new[] { omit },
            overrideFiles: ov is null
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

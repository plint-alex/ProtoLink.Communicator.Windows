using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;
using ProtoLink.Communicator.Windows.Dialogs;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Notes;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class NotesViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly INoteRemoteIdResolver? _remoteIdResolver;
    private readonly ISyncMappingStore? _syncStore;
    private readonly NotesFileService _fileService;
    private readonly NotesFileSystemService _fsService;
    private readonly EditableMarkdownRenderer _renderer;
    private readonly NotesPageTitleRenameService _titleRename;
    private string? _rootPath;
    private TreeItemViewModel? _treeRoot;
    private TreeItemViewModel? _siblingTreeRoot;
    private bool _showSiblingFiles;
    private string? _currentPagePath;
    private string _currentHtml = string.Empty;
    private string _htmlSyncedToDisk = string.Empty;
    private string _statusText = "Ready";
    private CancellationTokenSource? _saveCts;
    private bool _pendingDebouncedSave;

    public NotesViewModel(
        ISettingsService settingsService,
        INoteRemoteIdResolver? remoteIdResolver = null,
        ISyncMappingStore? syncStore = null,
        CloudApiService? shareApi = null,
        Func<Guid?>? shareCurrentUserId = null,
        Func<bool>? shareIsOnline = null,
        Action<string>? onSendShareLinkInMessenger = null)
    {
        _settingsService = settingsService;
        _remoteIdResolver = remoteIdResolver;
        _syncStore = syncStore;
        _fileService = new NotesFileService();
        _fsService = new NotesFileSystemService();
        _renderer = new EditableMarkdownRenderer();
        _titleRename = new NotesPageTitleRenameService(_fileService, _fsService);
        ApplyRootFromSettings(reloadTree: false);
        NewFolderCommand = new RelayCommand(
            _ => RaiseRequestNewFolder(),
            _ => !NeedsNotesRoot && TreeRoots.Count > 0);
        CreateFirstNoteCommand = new RelayCommand(_ => RaiseRequestNewFolder(), _ => IsNotesEmpty);
        ChooseNotesRootCommand = new RelayCommand(_ => RequestChooseNotesRoot?.Invoke());
        AddNotesRootCommand = new RelayCommand(_ => RequestChooseNotesRoot?.Invoke());
        RemoveNotesRootCommand = new RelayCommand(
            _ => RemoveNotesRootPath(SelectedNotesRoot?.Path ?? _rootPath),
            _ => SelectedNotesRoot != null || !string.IsNullOrWhiteSpace(_rootPath));
        AddNotesRootToCloudCommand = new RelayCommand(
            _ =>
            {
                var path = SelectedNotesRoot?.Path ?? _rootPath;
                if (!string.IsNullOrWhiteSpace(path))
                    RequestAddNotesRootToCloud?.Invoke(path);
            },
            _ => CanMapFocusedNotesRoot);
        MapSelectedNotesRootCommand = new RelayCommand(
            _ =>
            {
                var path = SelectedNotesRoot?.Path ?? _rootPath;
                if (!string.IsNullOrWhiteSpace(path))
                    RequestAddNotesRootToCloud?.Invoke(path);
            },
            _ => CanMapFocusedNotesRoot);
        RefreshCommand = new RelayCommand(_ => RefreshTree());
        OpenSiblingFileCommand = new RelayCommand(
            p => OpenSiblingPath(p as string),
            p => p is string path && File.Exists(path));
        InitNavigationCommands();
        InitShare(shareApi, shareCurrentUserId, shareIsOnline, onSendShareLinkInMessenger);
        RefreshTree();
        RefreshMapToCloudNudge();
        TryRestoreLastOpenPage();
    }

    public string? RootPath { get => _rootPath; private set { _rootPath = value; OnPropertyChanged(); } }

    /// <summary>E11: ordered Notes roots metadata (Map cue / Remove target).</summary>
    public ObservableCollection<NotesRootItemViewModel> NotesRoots { get; } = new();

    /// <summary>E11a: stacked folder trees for every on-disk Notes root (order matches <see cref="NotesRoots"/>).</summary>
    public ObservableCollection<TreeItemViewModel> TreeRoots { get; } = new();

    private NotesRootItemViewModel? _selectedNotesRoot;
    public NotesRootItemViewModel? SelectedNotesRoot
    {
        get => _selectedNotesRoot;
        set
        {
            if (ReferenceEquals(_selectedNotesRoot, value)) return;
            if (value != null && !string.IsNullOrWhiteSpace(value.Path)
                && !NotesRootSettings.PathsEqual(value.Path, _rootPath))
            {
                SelectNotesRootPath(value.Path);
                return;
            }

            _selectedNotesRoot = value;
            OnPropertyChanged();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool HasConfiguredNotesRoots => NotesRoots.Count > 0;

    /// <summary>Focused root tree (last-open / Remove target). Prefer <see cref="TreeRoots"/> for UI.</summary>
    public TreeItemViewModel? TreeRoot
    {
        get => _treeRoot;
        private set
        {
            _treeRoot = value;
            OnPropertyChanged();
            NotifyNotesListStateChanged();
        }
    }

    /// <summary>No Notes roots configured — must not look like “no notes yet”.</summary>
    public bool NeedsNotesRoot => NotesRoots.Count == 0;

    /// <summary>Focused root path missing on disk (other roots may still exist).</summary>
    public bool SelectedNotesRootMissing =>
        !NeedsNotesRoot
        && (string.IsNullOrWhiteSpace(_rootPath) || !Directory.Exists(_rootPath));

    /// <summary>Setup CTA: no roots, or every configured root missing on disk.</summary>
    public bool ShowNotesRootSetup =>
        !EmbeddedInQuickStore && (NeedsNotesRoot || (!NeedsNotesRoot && TreeRoots.Count == 0));

    /// <summary>Configured roots exist on disk but none have child note folders yet.</summary>
    public bool IsNotesEmpty =>
        !NeedsNotesRoot
        && TreeRoots.Count > 0
        && TreeRoots.All(t => t.Children.Count == 0);

    /// <summary>Show stacked Notes trees (not setup / empty states). Hidden when embedded in Quick store.</summary>
    public bool ShowNotesTree =>
        !EmbeddedInQuickStore && !NeedsNotesRoot && TreeRoots.Count > 0 && !IsNotesEmpty;

    private bool _embeddedInQuickStore;

    /// <summary>QS1: Notes editor lives inside Quick store — hide dual root tree / Map nudge chrome.</summary>
    public bool EmbeddedInQuickStore
    {
        get => _embeddedInQuickStore;
        set
        {
            if (_embeddedInQuickStore == value) return;
            _embeddedInQuickStore = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowNotesTree));
            OnPropertyChanged(nameof(ShowNotesRootSetup));
            OnPropertyChanged(nameof(ShowMapToCloudNudge));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>E11a: focused root not covered by any Cloud mapping (Map chrome / context — not a left-pane banner).</summary>
    public bool ShowMapToCloudNudge { get; private set; }

    public bool CanMapFocusedNotesRoot =>
        ShowMapToCloudNudge || (SelectedNotesRoot?.ShowNotInCloudCue ?? false);

    public string MapToCloudNudgeText =>
        MapLocalFolderStrings.NotesNudgeText(_settingsService.LoadSettings().UiLanguage);

    public string? CurrentPagePath
    {
        get => _currentPagePath;
        set
        {
            _currentPagePath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CurrentPageTitle));
            OnPropertyChanged(nameof(HasOpenPage));
            OnPropertyChanged(nameof(HeaderTitle));
            if (string.IsNullOrEmpty(value))
            {
                CurrentRemoteId = null;
                // Clear Folder-files panel immediately; do not enumerate FS on the UI thread here
                // (#notes-responsiveness — callers RefreshSiblingFiles after chrome paint).
                SiblingTreeRoot = null;
            }
        }
    }

    /// <summary>Local FS children under the open note folder (E5); null when empty / no page.</summary>
    public TreeItemViewModel? SiblingTreeRoot
    {
        get => _siblingTreeRoot;
        private set
        {
            _siblingTreeRoot = value;
            OnPropertyChanged();
            SyncSiblingFilesCollection();
            _showSiblingFiles = value != null && value.Children.Count > 0;
            // Always raise so NotesView re-applies row Height/Visibility after navigate/refresh.
            OnPropertyChanged(nameof(ShowSiblingFiles));
        }
    }

    /// <summary>Flat ItemsSource for Folder files TreeView (avoids fragile SiblingTreeRoot.Children path).</summary>
    public ObservableCollection<TreeItemViewModel> SiblingFiles { get; } = new();

    public bool ShowSiblingFiles => _showSiblingFiles;
    public string CurrentPageTitle =>
        string.IsNullOrEmpty(_currentPagePath) ? "Select a note" : Path.GetFileName(_currentPagePath);
    public bool HasOpenPage => !string.IsNullOrEmpty(_currentPagePath);
    public string? UiLanguage => _settingsService.LoadSettings().UiLanguage;
    public string StatusText
    {
        get => _statusText;
        set
        {
            // NER1: never keep quiet Notes-ready chrome in the status bar.
            _statusText = NotesQuietReadyStatus.IsQuiet(value) ? "" : (value ?? "");
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowStatusChrome));
        }
    }

    /// <summary>NER1: hide Notes status bar when idle/Ready (Notes always local-ready offline).</summary>
    public bool ShowStatusChrome => !NotesQuietReadyStatus.IsQuiet(_statusText);
    public ICommand NewFolderCommand { get; }
    public ICommand CreateFirstNoteCommand { get; }
    public ICommand ChooseNotesRootCommand { get; }
    public ICommand AddNotesRootCommand { get; }
    public ICommand RemoveNotesRootCommand { get; }
    public ICommand AddNotesRootToCloudCommand { get; }
    public ICommand MapSelectedNotesRootCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand OpenSiblingFileCommand { get; }
    public event Action? TreeRefreshed;
    public event Action? RequestNewFolder;
    public event Action? RequestChooseNotesRoot;
    public event Action<string>? RequestAddNotesRootToCloud;
    public event Action<string>? ContentSaved;
    public event Action? InternalNoteWriteStarting;
    public event Action? InternalNoteWriteCompleted;
    public event Action<string>? NotesPagePathChanged;
    public event Action? NotesRootPathChanged;

    public bool IsDirty => !string.Equals(_currentHtml, _htmlSyncedToDisk, StringComparison.Ordinal);
    public bool HasPendingDebouncedSave => _pendingDebouncedSave;
    public bool HasUnsavedWork => IsDirty || HasPendingDebouncedSave;
    /// <summary>Last HTML body known to match disk (for skip-reload when unchanged).</summary>
    public string HtmlSyncedToDisk => _htmlSyncedToDisk;

    public string GetWatchedIndexPath(string folderPath) => _fsService.GetWriteIndexFilePath(folderPath);

    public async Task<string> ReadDiskInnerHtmlAsync(string folderPath)
    {
        if (!_fsService.HasIndexFile(folderPath))
            return "<p><br></p>";
        var indexPath = _fsService.GetIndexFilePath(folderPath);
        return await _fileService.OpenFileAsync(indexPath);
    }

    private static void PostUi(Action action)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null)
        {
            action();
            return;
        }

        if (d.CheckAccess())
            action();
        else
            d.BeginInvoke(action);
    }
    public void CancelPendingSave()
    {
        _saveCts?.Cancel();
        _saveCts = null;
        _pendingDebouncedSave = false;
    }

    /// <summary>
    /// NBS1: write dirty/pending HTML for the open page, then clear debounce.
    /// Pass <paramref name="editorHtml"/> when the live WebView buffer is available;
    /// otherwise the in-memory buffer is used. Same-page flush does not remount the editor.
    /// </summary>
    public async Task FlushUnsavedWorkAsync(string? editorHtml = null)
    {
        var folderPath = CurrentPagePath;
        if (string.IsNullOrEmpty(folderPath))
        {
            CancelPendingSave();
            return;
        }

        var html = NotesBlurLeaveSave.NormalizeHtmlForFlush(editorHtml ?? _currentHtml);
        if (editorHtml != null)
            _currentHtml = html;

        if (!NotesBlurLeaveSave.MustFlushBeforeCancel(HasUnsavedWork))
        {
            CancelPendingSave();
            return;
        }

        // Cancel debounce first so a racing idle save cannot overwrite the flush target.
        CancelPendingSave();
        await SavePageContentAsync(folderPath, html);
    }

    public async Task RestoreDeletedPageFromUnsavedAsync()
    {
        if (string.IsNullOrEmpty(CurrentPagePath))
            return;
        var folderPath = CurrentPagePath;
        var html = _currentHtml;
        Directory.CreateDirectory(folderPath);
        var indexPath = _fsService.GetWriteIndexFilePath(folderPath);
        await _fileService.SaveFileAsync(indexPath, html);
        _htmlSyncedToDisk = html;
        CancelPendingSave();
        RefreshTree();
        StatusText = "Restored page from unsaved content";
    }

    public void CreateFolder(string parentPath, string folderName)
    {
        _fsService.CreateFolder(parentPath, folderName);
        var newPath = Path.Combine(parentPath, folderName);
        var indexPath = Path.Combine(newPath, "index.html");
        File.WriteAllText(indexPath, $"<h1>{System.Net.WebUtility.HtmlEncode(folderName)}</h1>\n\n<p><br></p>", Encoding.UTF8);
        CurrentPagePath = newPath;
        PersistLastOpenPage(newPath);
        RefreshTree();
        NotesPagePathChanged?.Invoke(newPath);
    }

    public void ReloadFromSettings()
    {
        ApplyRootFromSettings(reloadTree: true);
        NotesRootPathChanged?.Invoke();
    }

    /// <summary>Recompute E6 Notes→Cloud nudge after mappings change (or Notes root change). QS1: always off when embedded.</summary>
    public void RefreshMapToCloudNudge()
    {
        RefreshNotesRootsCloudCues();

        var show = false;
        if (!EmbeddedInQuickStore)
        {
            var covered = false;
            if (!NeedsNotesRoot && !SelectedNotesRootMissing && _syncStore != null)
            {
                var paths = _syncStore.Load().Select(m => m.LocalPath);
                covered = LocalPathCoverage.IsCoveredByAnyMappingRoot(_rootPath, paths);
            }

            show = !NeedsNotesRoot && !SelectedNotesRootMissing && !covered;
        }

        if (ShowMapToCloudNudge == show)
        {
            OnPropertyChanged(nameof(MapToCloudNudgeText));
            CommandManager.InvalidateRequerySuggested();
            return;
        }

        ShowMapToCloudNudge = show;
        OnPropertyChanged(nameof(ShowMapToCloudNudge));
        OnPropertyChanged(nameof(MapToCloudNudgeText));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Persist Notes root from the Notes setup CTA. E11: adds the folder (or selects if already listed).
    /// Does not delete disk; Settings Browse uses the same Add path.
    /// </summary>
    public void SetNotesRootPath(string path) => AddNotesRootPath(path);

    /// <summary>E11: add an existing folder to the Notes roots list and select it.</summary>
    public void AddNotesRootPath(string path)
    {
        if (!NotesRootSettings.TryNormalize(path, out var full))
            return;

        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        var existed = roots.Any(r => string.Equals(r, full, StringComparison.OrdinalIgnoreCase));
        if (!existed)
            roots.Add(full);

        NotesRootSettings.Write(settings, roots, full);
        _settingsService.SaveSettings(settings);
        ReloadFromSettings();
        StatusText = !Directory.Exists(full)
            ? "Notes folder not found. Choose another path."
            : existed
                ? $"Notes folder: {full}"
                : $"Added Notes folder: {full}";
    }

    /// <summary>
    /// E11a: focus a configured root (Remove/Map target + last-selected) without unloading the open page.
    /// Stacked trees stay visible for every root.
    /// </summary>
    public void SelectNotesRootPath(string path) => FocusNotesRootPath(path, persist: true);

    /// <summary>Focus a Notes root for chrome actions; optionally persist last-selected.</summary>
    public void FocusNotesRootPath(string path, bool persist)
    {
        if (!NotesRootSettings.TryNormalize(path, out var full))
            return;

        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        if (!roots.Any(r => string.Equals(r, full, StringComparison.OrdinalIgnoreCase)))
            return;

        if (NotesRootSettings.PathsEqual(full, _rootPath))
        {
            RefreshNotesRootsCollection(roots, full);
            return;
        }

        if (persist)
        {
            NotesRootSettings.Write(settings, roots, full);
            _settingsService.SaveSettings(settings);
        }

        _rootPath = full;
        OnPropertyChanged(nameof(RootPath));
        RefreshNotesRootsCollection(roots, full);
        SyncTreeRootFromStack();
        NotifyNotesListStateChanged();
        NotesRootPathChanged?.Invoke();
        StatusText = Directory.Exists(full)
            ? $"Notes folder: {full}"
            : "Notes folder not found. Choose another path.";
    }

    /// <summary>Remember last-open page + containing root (E11a restart restore).</summary>
    public void PersistLastOpenPage(string? pagePath)
    {
        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        string? selected = _rootPath;
        if (NotesRootSettings.TryNormalize(pagePath, out var page))
        {
            var containing = NotesStackedRoots.FindContainingRoot(roots, page);
            if (containing != null)
                selected = containing;
            settings.LastOpenNotesPagePath = page;
        }
        else
        {
            settings.LastOpenNotesPagePath = null;
        }

        NotesRootSettings.Write(settings, roots, selected);
        _settingsService.SaveSettings(settings);
        if (selected != null && !NotesRootSettings.PathsEqual(selected, _rootPath))
            FocusNotesRootPath(selected, persist: false);
    }

    /// <summary>
    /// E11: remove from Notes roots list only — never deletes disk files/folders.
    /// </summary>
    public void RemoveNotesRootPath(string? path)
    {
        if (!NotesRootSettings.TryNormalize(path, out var full))
            return;

        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        var idx = roots.FindIndex(r => string.Equals(r, full, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        var next = NotesRootSettings.PreferNeighborAfterRemove(roots, idx);
        roots.RemoveAt(idx);
        var openUnderRemoved = NotesStackedRoots.IsUnderOrEqual(full, CurrentPagePath ?? string.Empty);
        if (NotesRootSettings.PathsEqual(settings.LastOpenNotesPagePath, full)
            || NotesStackedRoots.IsUnderOrEqual(full, settings.LastOpenNotesPagePath ?? string.Empty))
            settings.LastOpenNotesPagePath = null;
        NotesRootSettings.Write(settings, roots, next);
        _settingsService.SaveSettings(settings);

        if (openUnderRemoved || NotesRootSettings.PathsEqual(full, _rootPath) || roots.Count == 0)
        {
            CurrentPagePath = null;
            _currentHtml = string.Empty;
            _htmlSyncedToDisk = string.Empty;
            CancelPendingSave();
        }

        ReloadFromSettings();
        StatusText = roots.Count == 0
            ? "Notes folder removed from list (files on disk kept)."
            : $"Removed from Notes list (files kept): {full}";
    }

    private void ApplyRootFromSettings(bool reloadTree)
    {
        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        var selected = NotesRootSettings.ResolveSelected(settings, roots);
        // Persist migrated shape when legacy-only settings are loaded with a root.
        if (roots.Count > 0
            && (settings.NotesRootPaths == null || settings.NotesRootPaths.Count == 0
                || !string.Equals(settings.NotesRootPath, selected, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(settings.LastSelectedNotesRootPath, selected, StringComparison.OrdinalIgnoreCase)))
        {
            NotesRootSettings.Write(settings, roots, selected);
            _settingsService.SaveSettings(settings);
        }

        _rootPath = selected;
        OnPropertyChanged(nameof(RootPath));
        RefreshNotesRootsCollection(roots, selected);
        NotifyNotesListStateChanged();
        if (reloadTree)
            RefreshTree();
        else
            RefreshMapToCloudNudge();
    }

    private void TryRestoreLastOpenPage()
    {
        var settings = _settingsService.LoadSettings();
        var roots = NotesRootSettings.ResolveRoots(settings);
        var page = NotesStackedRoots.ResolveLastOpenPage(roots, settings.LastOpenNotesPagePath);
        if (page == null) return;
        CurrentPagePath = page;
        var containing = NotesStackedRoots.FindContainingRoot(roots, page);
        if (containing != null)
            FocusNotesRootPath(containing, persist: false);
    }

    private void SyncTreeRootFromStack()
    {
        TreeItemViewModel? focused = null;
        foreach (var t in TreeRoots)
        {
            if (NotesRootSettings.PathsEqual(t.Item.FullPath, _rootPath))
            {
                focused = t;
                break;
            }
        }

        TreeRoot = focused ?? TreeRoots.FirstOrDefault();
    }

    /// <summary>Root path that contains <paramref name="path"/> among configured Notes roots.</summary>
    public string? FindContainingNotesRoot(string? path) =>
        NotesStackedRoots.FindContainingRoot(NotesRoots.Select(r => r.Path), path);

    public bool IsNotesRootPath(string? path)
    {
        if (!NotesRootSettings.TryNormalize(path, out var full)) return false;
        return NotesRoots.Any(r => NotesRootSettings.PathsEqual(r.Path, full));
    }

    private void RefreshNotesRootsCollection(IReadOnlyList<string> roots, string? selected)
    {
        NotesRoots.Clear();
        IEnumerable<string?> mappingPaths = _syncStore != null
            ? _syncStore.Load().Select(m => (string?)m.LocalPath)
            : Enumerable.Empty<string?>();
        var lang = _settingsService.LoadSettings().UiLanguage;
        var notInCloud = ShareSheetStrings.NotInCloudYet(lang);

        NotesRootItemViewModel? selectedItem = null;
        foreach (var root in roots)
        {
            var name = Path.GetFileName(root);
            if (string.IsNullOrEmpty(name)) name = root;
            var covered = LocalPathCoverage.IsCoveredByAnyMappingRoot(root, mappingPaths);
            var item = new NotesRootItemViewModel(root, name)
            {
                IsSelected = NotesRootSettings.PathsEqual(root, selected),
                ShowNotInCloudCue = !covered,
                ToolTip = covered ? root : $"{notInCloud} — {root}"
            };
            NotesRoots.Add(item);
            if (item.IsSelected)
                selectedItem = item;
        }

        _selectedNotesRoot = selectedItem;
        OnPropertyChanged(nameof(SelectedNotesRoot));
        OnPropertyChanged(nameof(HasConfiguredNotesRoots));
    }

    private void RefreshNotesRootsCloudCues()
    {
        if (NotesRoots.Count == 0) return;
        IEnumerable<string?> mappingPaths = _syncStore != null
            ? _syncStore.Load().Select(m => (string?)m.LocalPath)
            : Enumerable.Empty<string?>();
        var lang = _settingsService.LoadSettings().UiLanguage;
        var notInCloud = ShareSheetStrings.NotInCloudYet(lang);
        foreach (var item in NotesRoots)
        {
            var covered = LocalPathCoverage.IsCoveredByAnyMappingRoot(item.Path, mappingPaths);
            item.ShowNotInCloudCue = !covered;
            item.ToolTip = covered ? item.Path : $"{notInCloud} — {item.Path}";
        }

        CommandManager.InvalidateRequerySuggested();
    }

    private void NotifyNotesListStateChanged()
    {
        OnPropertyChanged(nameof(NeedsNotesRoot));
        OnPropertyChanged(nameof(SelectedNotesRootMissing));
        OnPropertyChanged(nameof(ShowNotesRootSetup));
        OnPropertyChanged(nameof(IsNotesEmpty));
        OnPropertyChanged(nameof(ShowNotesTree));
        OnPropertyChanged(nameof(HasConfiguredNotesRoots));
        RefreshMapToCloudNudge();
        CommandManager.InvalidateRequerySuggested();
    }

    private string? _lastTreeFingerprint;

    public void RefreshTree()
    {
        var rootPaths = NotesRoots.Select(r => r.Path).ToList();
        if (rootPaths.Count == 0)
        {
            _lastTreeFingerprint = null;
            ApplyStackedTrees(Array.Empty<TreeItemViewModel>(), string.Empty);
            return;
        }

        // No WPF dispatcher (unit tests / headless): build on the caller thread.
        if (System.Windows.Application.Current?.Dispatcher == null)
        {
            ApplyBuiltStackedTrees(rootPaths);
            return;
        }

        _ = Task.Run(() => ApplyBuiltStackedTrees(rootPaths));
    }

    /// <summary>Re-enumerate Folder files under the open note (E5/E5a files-only). Soft-empty on errors.</summary>
    public void RefreshSiblingFiles()
    {
        if (string.IsNullOrEmpty(_currentPagePath))
        {
            SiblingTreeRoot = null;
            return;
        }

        try
        {
            var built = NotesSiblingFiles.BuildTree(_currentPagePath);
            SiblingTreeRoot = built != null ? new TreeItemViewModel(built) : null;
        }
        catch
        {
            SiblingTreeRoot = null;
            StatusText = "Could not list folder files.";
        }
    }

    private void SyncSiblingFilesCollection()
    {
        SiblingFiles.Clear();
        if (_siblingTreeRoot == null) return;
        foreach (var child in _siblingTreeRoot.Children)
            SiblingFiles.Add(child);
    }

    public void OpenSiblingPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            StatusText = "File not found";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            StatusText = "Opened";
        }
        catch (Exception ex)
        {
            StatusText = "Could not open file.";
            ErrorDetailDialog.Show("Open file", ex);
        }
    }

    private void ApplyBuiltStackedTrees(IReadOnlyList<string> rootPaths)
    {
        try
        {
            var builtRoots = new List<TreeItemViewModel>();
            var fingerprintParts = new List<string>();
            foreach (var path in rootPaths)
            {
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                    continue;
                var built = _fsService.BuildTree(path);
                if (built == null) continue;
                fingerprintParts.Add(ComputeTreeFingerprint(built));
                builtRoots.Add(new TreeItemViewModel(built));
            }

            var fingerprint = string.Join("\n---\n", fingerprintParts);
            PostUi(() =>
            {
                if (fingerprint != _lastTreeFingerprint || TreeRoots.Count != builtRoots.Count)
                {
                    _lastTreeFingerprint = fingerprint;
                    ApplyStackedTrees(builtRoots, fingerprint);
                }
                else
                {
                    // Always re-list Folder files — tree fingerprint ignore must not skip E5 panel.
                    RefreshSiblingFiles();
                }
            });
        }
        catch (Exception ex)
        {
            PostUi(() =>
            {
                _lastTreeFingerprint = null;
                ApplyStackedTrees(Array.Empty<TreeItemViewModel>(), string.Empty);
                StatusText = "Error loading notes tree.";
                ErrorDetailDialog.Show("Notes tree", ex);
            });
        }
    }

    private void ApplyStackedTrees(IReadOnlyList<TreeItemViewModel> builtRoots, string fingerprint)
    {
        _lastTreeFingerprint = fingerprint;
        TreeRoots.Clear();
        foreach (var root in builtRoots)
            TreeRoots.Add(root);
        SyncTreeRootFromStack();
        CommandManager.InvalidateRequerySuggested();
        TreeRefreshed?.Invoke();
        RefreshSiblingFiles();
    }

    private static string ComputeTreeFingerprint(FileSystemItem? root)
    {
        if (root == null) return string.Empty;
        var entries = new List<string>();
        void Walk(FileSystemItem node, string relative)
        {
            entries.Add(relative + '\0' + node.Name);
            foreach (var child in node.Children)
            {
                var childRel = string.IsNullOrEmpty(relative)
                    ? child.Name
                    : relative + '/' + child.Name;
                Walk(child, childRel);
            }
        }
        Walk(root, string.Empty);
        entries.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join('\n', entries);
    }

    public async Task<string> LoadPageContentAsync(string folderPath)
    {
        string inner;
        if (!_fsService.HasIndexFile(folderPath))
            inner = "<p><br></p>";
        else
        {
            var indexPath = _fsService.GetIndexFilePath(folderPath);
            inner = await _fileService.OpenFileAsync(indexPath);
        }

        _currentHtml = inner;
        _htmlSyncedToDisk = inner;
        return _renderer.CreateEditableHtml(inner);
    }

    public async Task SavePageContentAsync(string folderPath, string html)
    {
        var indexPath = _fsService.GetWriteIndexFilePath(folderPath);
        try
        {
            if (!Directory.Exists(folderPath))
                Directory.CreateDirectory(folderPath);

            InternalNoteWriteStarting?.Invoke();
            await _fileService.SaveFileAsync(indexPath, html);
            PostUi(() =>
            {
                _htmlSyncedToDisk = html;
                _pendingDebouncedSave = false;
                StatusText = $"Saved at {DateTime.Now:HH:mm:ss}";
                ContentSaved?.Invoke(folderPath);
            });
        }
        catch (Exception ex)
        {
            PostUi(() =>
            {
                _pendingDebouncedSave = false;
                StatusText = "Error while saving. See details.";
                ErrorDetailDialog.Show("Error saving note", ex);
            });
        }
        finally
        {
            InternalNoteWriteCompleted?.Invoke();
        }
    }

    public void ScheduleSave(string folderPath, string html)
    {
        _saveCts?.Cancel();
        _saveCts = new CancellationTokenSource();
        var token = _saveCts.Token;
        var scheduleOwner = _saveCts;
        var contentToSave = html;
        _pendingDebouncedSave = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                if (token.IsCancellationRequested) return;
                await SavePageContentAsync(folderPath, contentToSave);
            }
            catch (OperationCanceledException)
            {
                PostUi(() =>
                {
                    if (ReferenceEquals(_saveCts, scheduleOwner))
                        _pendingDebouncedSave = false;
                });
            }
            catch (Exception ex)
            {
                PostUi(() =>
                {
                    _pendingDebouncedSave = false;
                    StatusText = "Error while saving. See details.";
                    ErrorDetailDialog.Show("Error saving note", ex);
                });
            }
        }, token);
        PostUi(() => StatusText = "Changes will be saved in 5 seconds...");
    }

    public async Task HandleEditorContentChangedAsync(string html)
    {
        if (string.IsNullOrEmpty(CurrentPagePath))
            return;

        if (IsPlaceholderEmpty(html))
        {
            if (_currentHtml.Length > 0)
            {
                _currentHtml = string.Empty;
                ScheduleSave(CurrentPagePath, string.Empty);
            }
            return;
        }

        if (html == _currentHtml)
            return;

        var oldHtml = _currentHtml;
        _currentHtml = html;

        var pagePath = CurrentPagePath;
        var newPath = await Task.Run(() => _titleRename.TryRenameFromFirstH1Async(oldHtml, html, pagePath));
        if (!string.Equals(newPath, pagePath, StringComparison.OrdinalIgnoreCase))
        {
            CurrentPagePath = newPath;
            _htmlSyncedToDisk = html;
            RefreshTree();
            StatusText = $"Page renamed to: {Path.GetFileName(newPath)}";
            NotesPagePathChanged?.Invoke(newPath);
        }

        ScheduleSave(CurrentPagePath!, html);
    }

    private static bool IsPlaceholderEmpty(string html)
    {
        if (string.IsNullOrEmpty(html))
            return true;
        var t = html.Trim();
        return t == "<p><br></p>" || t == "<br>";
    }

    public bool RenameFolder(string fullPath, string newName)
    {
        var root = FindContainingNotesRoot(fullPath);
        if (string.IsNullOrEmpty(fullPath) || string.IsNullOrEmpty(root))
            return false;
        if (string.Equals(Path.GetFullPath(fullPath), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            _fsService.RenameItem(fullPath, newName, isFolder: true);
            var parent = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(parent))
                return false;
            var newPath = Path.Combine(parent, newName);
            if (string.Equals(_currentPagePath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                CurrentPagePath = newPath;
                PersistLastOpenPage(newPath);
            }
            RefreshTree();
            StatusText = "Renamed";
            return true;
        }
        catch (Exception ex)
        {
            StatusText = "Error renaming.";
            ErrorDetailDialog.Show("Error renaming folder", ex);
            return false;
        }
    }

    /// <summary>
    /// Reparent a note folder under <paramref name="targetParentPath"/> (local FS). Name preserved.
    /// </summary>
    public bool MoveFolder(string sourcePath, string targetParentPath)
    {
        var sourceRoot = FindContainingNotesRoot(sourcePath);
        var targetRoot = FindContainingNotesRoot(targetParentPath);
        if (string.IsNullOrEmpty(sourceRoot) || string.IsNullOrEmpty(targetRoot)
            || !NotesRootSettings.PathsEqual(sourceRoot, targetRoot))
        {
            StatusText = "Move must stay inside the same Notes folder.";
            return false;
        }

        var error = NotesFileSystemService.ValidateMove(sourcePath, targetParentPath, sourceRoot);
        if (error != null)
        {
            StatusText = error;
            return false;
        }

        try
        {
            var sourceFull = Path.GetFullPath(sourcePath);
            var destFull = _fsService.MoveFolder(sourceFull, targetParentPath);
            var pathChanged = RemapCurrentPagePathAfterMove(sourceFull, destFull);
            if (!pathChanged)
                CurrentPagePath = destFull;
            PersistLastOpenPage(CurrentPagePath);
            RefreshTree();
            StatusText = "Moved";
            if (pathChanged || !string.IsNullOrEmpty(CurrentPagePath))
                NotesPagePathChanged?.Invoke(CurrentPagePath!);
            return true;
        }
        catch (Exception ex)
        {
            StatusText = "Error moving.";
            ErrorDetailDialog.Show("Error moving folder", ex);
            return false;
        }
    }

    /// <returns>True when an open page path was remapped because it was the source or under it.</returns>
    private bool RemapCurrentPagePathAfterMove(string sourceFull, string destFull)
    {
        if (string.IsNullOrEmpty(_currentPagePath))
            return false;

        string currentFull;
        try
        {
            currentFull = Path.GetFullPath(_currentPagePath);
        }
        catch
        {
            return false;
        }

        sourceFull = sourceFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        currentFull = currentFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        destFull = destFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(currentFull, sourceFull, StringComparison.OrdinalIgnoreCase))
        {
            CurrentPagePath = destFull;
            return true;
        }

        var prefix = sourceFull + Path.DirectorySeparatorChar;
        if (!currentFull.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        CurrentPagePath = destFull + currentFull.Substring(sourceFull.Length);
        return true;
    }

    public void RaiseRequestNewFolder() => RequestNewFolder?.Invoke();

    public bool DeleteFolder(string folderPath)
    {
        var root = FindContainingNotesRoot(folderPath);
        if (string.IsNullOrEmpty(folderPath) || string.IsNullOrEmpty(root)) return false;
        if (string.Equals(Path.GetFullPath(folderPath), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            // Resolve before delete so sibling order still includes the removed folder (AT-ND-1…3).
            var nextPath = NotesDeleteNavigate.ResolveNextPath(root, folderPath, _currentPagePath);
            var openAffected = NotesDeleteNavigate.IsOpenPageAffected(_currentPagePath, folderPath);

            _fsService.DeleteItem(folderPath, isFolder: true);

            if (openAffected)
            {
                CurrentPagePath = nextPath;
                PersistLastOpenPage(nextPath);
            }
            RefreshTree();
            StatusText = "Deleted";
            return true;
        }
        catch (Exception ex)
        {
            StatusText = "Error deleting.";
            ErrorDetailDialog.Show("Error deleting folder", ex);
            return false;
        }
    }
}

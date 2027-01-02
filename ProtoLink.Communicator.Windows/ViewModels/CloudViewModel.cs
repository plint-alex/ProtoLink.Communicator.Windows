using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Windows.Input;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Models.Share;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;
using ProtoLink.Communicator.Windows.Services.Sync;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels.Share;

namespace ProtoLink.Communicator.Windows.ViewModels;

public partial class CloudViewModel : ViewModelBase
{
    private readonly IAuthService _authService;
    private readonly ISettingsService _settingsService;
    private readonly CloudApiService _api;
    private readonly CloudMappedSyncCoordinator _mappedSync;
    private bool _syncFileBytesEnabled = true;
    private int _mappedSyncHostStarted;
    private readonly ISyncMappingStore _syncStore;
    private readonly Action<Exception>? _syncFullErrorReporter;
    private readonly Action? _onAuthRequired;
    private readonly Action? _onAfterMappedSync;
    private readonly Action<string>? _onSendShareLinkInMessenger;
    private readonly ICloudRecentStore _recentStore;
    private readonly CloudListingDiskCache _listingDiskCache;
    /// <summary>
    /// Shared with <see cref="CloudFolderSynchronizer"/> / SyncEngine so E10 delete meta purge
    /// cannot be overwritten by a second in-memory store rewriting cloud-sync-metadata.json.
    /// </summary>
    private readonly JsonSyncMetadataStore _listingMetaStore;
    private readonly NavigationHistory<Guid> _history = new();
    private readonly Dictionary<Guid, CloudLocation> _locations = new();
    private int _listingHydrateGeneration;
    private int _listingLoadGeneration;
    private CloudEntityRef? _currentEntity;
    private CloudItemViewModel? _selectedItem;
    private string _statusText = "Ready";
    private bool _showNetworkBanner;
    private Exception? _lastError;
    private bool _isCompactLayout;
    /// <summary>E9h: false = Folders tree full width; true = contents (+ optional entity).</summary>
    private bool _showContentsInCompact;
    private bool _showEntityInCompact;
    private Guid? _listedFolderId;
    private Guid _myCloudRootId;
    /// <summary>User-parented CloudRoot ids from the last EnsureRoot / resolve pass (multi-root guard).</summary>
    private readonly HashSet<Guid> _knownCloudRootIds = new();
    /// <summary>
    /// True after Api CloudRoot discovery (EnsureRoot / EnsureWizardCloudRoot). Offline LastOpen
    /// Soft Ready must not set this — nested Drive-child can otherwise fake a sole known root.
    /// </summary>
    private bool _cloudRootsProvenFromApi;
    private bool _recoveringFromRootListingFailure;
    private readonly Dictionary<Guid, string> _shareRootCaptions = new();
    /// <summary>CanWrite from SharedWithMe listing; survives navigation into share-root descendants.</summary>
    private readonly Dictionary<Guid, bool> _shareRootCanWrite = new();
    /// <summary>Outbound Shared-by-me root ids (E12 me/all detect without re-probe).</summary>
    private readonly HashSet<Guid> _outboundShareRootIds = new();
    /// <summary>Session tombstones after Cloud delete — Soft Ready must not resurrect them.</summary>
    private readonly HashSet<Guid> _deletedRemoteIds = new();
    /// <summary>CMS1: confirmed deletes awaiting remote success (Pending delete honesty).</summary>
    private readonly HashSet<Guid> _pendingDeleteIds = new();
    /// <summary>BF1-R: Cancel aborts in-flight Delete/Add mutation HTTP between progressive steps.</summary>
    private CancellationTokenSource? _userMutationCts;
    private string? _folderSizeSummary;
    private int _folderSizeGeneration;

    /// <param name="interactiveHttpClient">
    /// Cloud UI browse (hub / Photos library / folder list / tree / preview). Must use
    /// <see cref="GetEntitiesThrottlingHandler.Lane.Interactive"/> so mapped sync cannot starve
    /// Photos/Cloud listing into an empty chrome (NFR hang → false empty).
    /// </param>
    /// <param name="syncHttpClient">
    /// Mapped-folder sync only. Use <see cref="GetEntitiesThrottlingHandler.Lane.Sync"/>.
    /// When null, reuses <paramref name="interactiveHttpClient"/> (tests / single-client hosts).
    /// </param>
    public CloudViewModel(
        IAuthService authService,
        HttpClient interactiveHttpClient,
        ISyncMappingStore syncStore,
        ISettingsService settingsService,
        Action<Exception>? syncFullErrorReporter = null,
        Action? onAuthRequired = null,
        Action? onAfterMappedSync = null,
        Action<string>? onSendShareLinkInMessenger = null,
        ICloudRecentStore? recentStore = null,
        HttpClient? syncHttpClient = null,
        CloudListingDiskCache? listingDiskCache = null)
    {
        _authService = authService;
        _settingsService = settingsService;
        _api = new CloudApiService(interactiveHttpClient);
        var syncApi = syncHttpClient != null && !ReferenceEquals(syncHttpClient, interactiveHttpClient)
            ? new CloudApiService(syncHttpClient)
            : _api;
        // One meta store for Soft Ready + SyncEngine — dual instances let AutoPush rewrite
        // purged rows after E10 delete (Win Cloud folder delete silent no-op class).
        _listingMetaStore = new JsonSyncMetadataStore();
        _ = Task.Run(() => _listingMetaStore.WarmLoad());
        SyncLog = new MappedSyncLog();
        var folderSynchronizer = new CloudFolderSynchronizer(syncApi, _listingMetaStore, SyncLog);
        _syncStore = syncStore;
        _syncFullErrorReporter = syncFullErrorReporter;
        _onAuthRequired = onAuthRequired;
        _onAfterMappedSync = onAfterMappedSync;
        _onSendShareLinkInMessenger = onSendShareLinkInMessenger;
        _recentStore = recentStore ?? new CloudRecentStore();
        _listingDiskCache = listingDiskCache ?? new CloudListingDiskCache();
        Items = new ObservableCollection<CloudItemViewModel>();
        BreadcrumbPath = new ObservableCollection<CloudBreadcrumbEntry>();
        SyncMappings = new ObservableCollection<CloudSyncMapping>(_syncStore.Load());
        _syncFileBytesEnabled = _settingsService.LoadSettings().SyncFileBytesEnabled;
        _mappedSync = new CloudMappedSyncCoordinator(
            folderSynchronizer,
            syncApi,
            SyncMappings,
            () => LoadCurrentAsync(quiet: true),
            s => StatusText = s,
            ex =>
            {
                if (CloudFolderSynchronizer.IsAuthFailure(ex))
                {
                    StatusText = "Please log in.";
                    _onAuthRequired?.Invoke();
                    return;
                }
                _syncFullErrorReporter?.Invoke(ex);
            },
            System.Windows.Application.Current.Dispatcher,
            () => _authService.IsAuthenticated,
            () => _authService.CurrentToken?.UserId.ToString(),
            () => _onAuthRequired?.Invoke(),
            onSyncCompleted: () =>
            {
                try { onAfterMappedSync?.Invoke(); } catch { /* ignore */ }
                // LDS1: UI observes store writes and paints without awaiting GetEntities.
                _ = PaintListedFolderFromStoreAsync();
            },
            syncStore: _syncStore,
            healRunner: new Services.Sync.SameNamedCloudFolderHealRunner(syncApi, _listingMetaStore));
        _mappedSync.SetFileBytesEnabled(() => _syncFileBytesEnabled);
        ShareSheet = new ShareSheetViewModel(
            _api,
            () => _settingsService.LoadSettings().UiLanguage,
            () => _authService.CurrentToken?.UserId,
            s => StatusText = s,
            url => _onSendShareLinkInMessenger?.Invoke(url),
            onPeopleGranted: () =>
            {
                // E13 AT-CFS-2: ParentIds My Cloud refresh without requiring SWM Locations.
                _ = LoadCurrentAsync(quiet: true);
            });
        ShareSheet.CopyCanonicalLink = () => CopyLink(CurrentEntity?.Id);
        ShareSheet.GetCanonicalLink = () => CurrentEntity?.Id is { } id ? BuildLink(id) : null;
        RefreshCommand = new RelayCommand(async _ => await PaintCurrentFolderFromLocalDbAsync());
        NewFolderCommand = new RelayCommand(_ => NewFolder(), _ => CanMutateListedFolder);
        UploadCommand = new RelayCommand(_ => Upload(), _ => CanMutateListedFolder);
        DeleteCommand = new RelayCommand(
            async p => await DeleteAsync((CloudItemViewModel)p!),
            p => p is CloudItemViewModel item && CanDeleteItem(item));
        BackCommand = new RelayCommand(async _ => await HandleBackAsync(), _ => CanGoBack);
        NavigateToBreadcrumbCommand = new RelayCommand(async p => await NavigateToBreadcrumbAsync((int)p!));
        NavigateParentCommand = new RelayCommand(async _ => await NavigateToParentAsync(), _ => CanNavigateParent);
        OpenCommand = new RelayCommand(async p => await OpenItemAsync((CloudItemViewModel)p!), p => p is CloudItemViewModel);
        NewSubfolderCommand = new RelayCommand(
            p => NewSubfolder((CloudItemViewModel)p!),
            p => p is CloudItemViewModel item && item.IsFolder && !item.IsVirtualEntry && !CloudVirtualNodes.IsVirtual(item.Id));
        RenameCommand = new RelayCommand(
            p => RenameFolder((CloudItemViewModel)p!),
            p => p is CloudItemViewModel item && CanRenameItem(item));
        UploadHereCommand = new RelayCommand(
            p => UploadHere((CloudItemViewModel)p!),
            p => p is CloudItemViewModel item && item.IsFolder && !item.IsVirtualEntry && !CloudVirtualNodes.IsVirtual(item.Id));
        DownloadCommand = new RelayCommand(
            _ => { if (SelectedItem != null && !SelectedItem.IsFolder) _ = DownloadAsync(SelectedItem); },
            _ => SelectedItem != null && !SelectedItem.IsFolder);
        DownloadCurrentCommand = new RelayCommand(
            _ =>
            {
                if (CurrentEntity is { IsFolder: false } file)
                    _ = DownloadEntityAsync(file);
            },
            _ => CurrentEntity is { IsFolder: false });
        InitPreviewCommands();
        DeleteCurrentCommand = new RelayCommand(
            _ =>
            {
                if (CurrentEntity is null) return;
                var item = Items.FirstOrDefault(i => i.Id == CurrentEntity.Id)
                    ?? new CloudItemViewModel { Id = CurrentEntity.Id, Name = CurrentEntity.Name, IsFolder = CurrentEntity.IsFolder };
                _ = DeleteAsync(item);
            },
            _ => CanDeleteCurrentEntity);
        CopyLinkCommand = new RelayCommand(p => CopyLink(LinkTargetId(p)), p => LinkTargetId(p).HasValue);
        CopyIdCommand = new RelayCommand(p => CopyId(LinkTargetId(p)), p => LinkTargetId(p).HasValue);
        OpenInBrowserCommand = new RelayCommand(p => OpenInBrowser(LinkTargetId(p)), p => LinkTargetId(p).HasValue);
        OpenShareCommand = new RelayCommand(
            async p => await OpenShareAsync(ShareTargetId(p)),
            p => ShareTargetId(p).HasValue);
        SyncCurrentMappingCommand = new RelayCommand(_ => SyncCurrentMapping(), _ => HasCurrentFolderMapping);
        ForceUploadCurrentMappingCommand = new RelayCommand(_ => ForceUploadCurrentMapping(), _ => HasCurrentFolderMapping);
        ForceDownloadCurrentMappingCommand = new RelayCommand(_ => ForceDownloadCurrentMapping(), _ => HasCurrentFolderMapping);
        UnmapCurrentFolderCommand = new RelayCommand(_ => UnmapCurrentFolder(), _ => HasCurrentFolderMapping);
        AddLocalFolderCommand = new RelayCommand(
            _ => RunAddLocalOnlyRoot(),
            _ => ShowAddLocalFolderCta);
        MapLocalFolderCommand = new RelayCommand(
            _ => _ = RunAddLocalFolderWizardAsync(),
            _ => ShowMapLocalFolderCta);
        ShowErrorDetailsCommand = new RelayCommand(_ => ShowErrorDetails(), _ => HasErrorDetails);
        ShowSyncLogCommand = new RelayCommand(_ => ProtoLink.Communicator.Windows.Dialogs.SyncLogDialog.Show(SyncLog));
        CancelCloudOpCommand = new RelayCommand(
            _ => _ = CancelCloudOpAsync(),
            _ => ShowCancelCloudOp);
        RetryCloudOpCommand = new RelayCommand(
            _ => RetryCloudOp(),
            _ => ShowRetryCloudOp);
        InitLeaveCommands();
        InitFolderTreeCommands();
        _history.Changed += () =>
        {
            OnPropertyChanged(nameof(CanGoBack));
            OnPropertyChanged(nameof(ShowBack));
            CommandManager.InvalidateRequerySuggested();
        };
    }

    public ObservableCollection<CloudItemViewModel> Items { get; }
    public ObservableCollection<CloudBreadcrumbEntry> BreadcrumbPath { get; }
    public ObservableCollection<CloudSyncMapping> SyncMappings { get; }
    public bool IsEmpty => Items.Count == 0;

    public bool IsSharedWithMeListing =>
        CurrentEntity?.Id == CloudVirtualNodes.SharedWithMeId;

    public bool IsSharedByMeListing =>
        CurrentEntity?.Id == CloudVirtualNodes.SharedByMeId;

    public bool IsRecentListing =>
        CurrentEntity?.Id == CloudVirtualNodes.RecentId;

    public bool IsCloudHubListing =>
        CurrentEntity?.Id == CloudVirtualNodes.HubId;

    /// <summary>Real Cloud folders only — not hub / Shared with me / Shared by me / Recent virtual nodes.</summary>
    public bool CanMutateListedFolder =>
        ListedFolderId is { } id
        && !CloudVirtualNodes.IsVirtual(id);

    /// <summary>AT-CFD-5: hide Delete when Shared-with-me share root is known read-only.</summary>
    public bool CanDeleteItem(CloudItemViewModel item)
    {
        if (item.IsVirtualEntry || CloudVirtualNodes.IsVirtual(item.Id)) return false;
        return CloudSharedScope.AllowsWriteUnderSharedScope(
            BreadcrumbPath.Select(b => b.Id),
            item.Id,
            _shareRootCanWrite);
    }

    /// <summary>
    /// AT-SFD-9 / AT-CFD-5: header Delete for the open Cloud folder/file (not My Cloud root / virtual).
    /// ParentId null alone is insufficient after offline LastOpen — also refuse known CloudRoot ids.
    /// </summary>
    public bool CanDeleteCurrentEntity
    {
        get
        {
            if (CurrentEntity is not { } entity) return false;
            if (CloudVirtualNodes.IsVirtual(entity.Id)) return false;
            if (entity.Id == _myCloudRootId || _knownCloudRootIds.Contains(entity.Id))
            {
                _folderTreeCodes.TryGetValue(entity.Id, out var code);
                if (CloudEntityClassify.IsCloudRootCode(code) || entity.ParentId is null)
                    return false;
            }
            else if (entity.ParentId is null && BreadcrumbPath.Count < 2)
            {
                return false;
            }

            return CloudSharedScope.AllowsWriteUnderSharedScope(
                BreadcrumbPath.Select(b => b.Id),
                entity.Id,
                _shareRootCanWrite);
        }
    }

    public bool ShowEmptyUpload => IsEmpty && CanMutateListedFolder;

    /// <summary>Pattern 1 create FAB — mutable non-empty list only (empty keeps centered Upload).</summary>
    public bool ShowCreateFab => CloudCreateFabVisibility.IsVisible(CanMutateListedFolder, IsEmpty);

    public string CreateFabAutomationName =>
        CloudCreateFabStrings.FabName(_settingsService.LoadSettings().UiLanguage);

    public string CreateFabToolTip =>
        CloudCreateFabStrings.FabToolTip(_settingsService.LoadSettings().UiLanguage);

    public string CreateFabNewFolderLabel =>
        CloudCreateFabStrings.NewFolder(_settingsService.LoadSettings().UiLanguage);

    public string CreateFabUploadLabel =>
        CloudCreateFabStrings.UploadFile(_settingsService.LoadSettings().UiLanguage);

    public string EmptyListTitle
    {
        get
        {
            var lang = _settingsService.LoadSettings().UiLanguage;
            if (IsSharedWithMeListing) return ShareSheetStrings.EmptySharedTitle(lang);
            if (IsSharedByMeListing) return ShareSheetStrings.EmptySharedByMeTitle(lang);
            if (IsRecentListing) return ShareSheetStrings.EmptyRecentTitle(lang);
            return ShareSheetStrings.EmptyFolderTitle(lang);
        }
    }

    public string EmptyListBody
    {
        get
        {
            var lang = _settingsService.LoadSettings().UiLanguage;
            if (IsSharedWithMeListing) return ShareSheetStrings.EmptySharedBody(lang);
            if (IsSharedByMeListing) return ShareSheetStrings.EmptySharedByMeBody(lang);
            if (IsRecentListing) return ShareSheetStrings.EmptyRecentBody(lang);
            return ShareSheetStrings.EmptyFolderBody(lang);
        }
    }

    public string EmptyListGlyph =>
        IsSharedWithMeListing || IsSharedByMeListing ? "👥"
        : IsRecentListing ? "🕒"
        : "📁";

    /// <summary>Open entity (folder or file). Not the same as <see cref="SelectedItem"/>.</summary>
    public CloudEntityRef? CurrentEntity
    {
        get => _currentEntity;
        private set
        {
            _currentEntity = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ListedFolderId));
            NotifyHeaderAndInfoChanged();
            BeginFilePreview();
            if (CurrentEntity is { IsFolder: true } notesFolder)
                HydrateFolderTreeChromeFromStore(notesFolder.Id);
            else if (CurrentEntity?.ParentId is { } notesParent)
                HydrateFolderTreeChromeFromStore(notesParent);
            RefreshQuickStoreNotesPane();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Folder whose children the list shows: the open folder, or the open file's parent.</summary>
    public Guid? ListedFolderId => CurrentEntity is null ? null : CurrentEntity.IsFolder ? CurrentEntity.Id : CurrentEntity.ParentId;

    /// <summary>Written by the view on scroll; stored in history so Back restores it.</summary>
    public double ListScrollOffset { get; set; }
    public event Action<double>? ListScrollRestoreRequested;
    /// <summary>Raised after an entity is opened so the view can show the entity pane in compact layout.</summary>
    public event Action? EntityOpened;

    public string StatusText
    {
        get => _statusText;
        set
        {
            _statusText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowStatusBanner));
            // Force progress hides the network banner via ShowNetworkBanner getter.
            OnPropertyChanged(nameof(ShowNetworkBanner));
            OnPropertyChanged(nameof(ShowCancelCloudOp));
            OnPropertyChanged(nameof(ShowRetryCloudOp));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>BF1: Cancel in-flight Sync/Force while busy (leaves local disk intact).</summary>
    public bool ShowCancelCloudOp => CloudBigFolderOpControl.IsCancellableBusyStatus(_statusText);

    /// <summary>BF1: Retry after Cancel/fail — re-Sync without wiping already-local success.</summary>
    public bool ShowRetryCloudOp => CloudBigFolderOpControl.IsRetryableStatus(_statusText);

    /// <summary>AT-C6: shown when a folder listing fails; cleared on successful load / SignalR reconnect refresh.</summary>
    /// <remarks>
    /// Hidden while a Force lock-wait / download status is active so UIA and the user still see
    /// Force progress (tester FAIL 1.0.85 — network banner masked Waiting for sync lock…).
    /// </remarks>
    public bool ShowNetworkBanner => ComputeShowNetworkBanner(_showNetworkBanner, _statusText);

    /// <summary>
    /// CSB3/STP1: busy/honest statuses paint in the shell tabs-panel status slot; collapsed on
    /// quiet Ready/idle. Hidden when the network banner owns the slot unless Force wins.
    /// </summary>
    public bool ShowStatusBanner => ComputeShowStatusBanner(_statusText, _showNetworkBanner);

    public bool HasErrorDetails => _lastError != null;

    public bool IsCompactLayout
    {
        get => _isCompactLayout;
        set
        {
            if (_isCompactLayout == value) return;
            _isCompactLayout = value;
            if (!_isCompactLayout)
            {
                _showEntityInCompact = false;
                _showContentsInCompact = false;
            }
            OnPropertyChanged();
            NotifyCompactChromeChanged();
        }
    }

    /// <summary>
    /// E9h compact stack: false = Folders tree (cold); true = folder contents/view.
    /// Wide ignores this flag (E9e two-panel).
    /// </summary>
    public bool ShowContentsInCompact
    {
        get => _showContentsInCompact;
        set
        {
            if (_showContentsInCompact == value) return;
            _showContentsInCompact = value;
            if (!_showContentsInCompact)
                _showEntityInCompact = false;
            OnPropertyChanged();
            NotifyCompactChromeChanged();
        }
    }

    public bool ShowEntityInCompact
    {
        get => _showEntityInCompact;
        set
        {
            if (_showEntityInCompact == value) return;
            _showEntityInCompact = value;
            OnPropertyChanged();
            NotifyCompactChromeChanged();
        }
    }

    public CloudExplorerColumnLayout.CompactPanel CompactBrowsePanel =>
        ShowContentsInCompact
            ? CloudExplorerColumnLayout.CompactPanel.Contents
            : CloudExplorerColumnLayout.CompactPanel.Tree;

    public bool ShowListPane => !IsCompactLayout || (ShowContentsInCompact && !ShowEntityInCompact) || (!ShowFolderTree && !ShowEntityInCompact);
    /// <summary>
    /// QDN1: Entity pane is open-file preview only — no lasting CIP2 folder-facts strip.
    /// Wide/narrow folder browse keeps EntityPane collapsed; Info menu hosts facts.
    /// </summary>
    public bool ShowEntityPane =>
        IsFileOpen
        && (!IsCompactLayout
            || (ShowContentsInCompact && ShowEntityInCompact)
            || (!ShowFolderTree && ShowEntityInCompact));

    /// <summary>E9h: on compact Folders-tree panel, history Back must not fire under the tree.</summary>
    private bool IsOnCompactTreePanel =>
        IsCompactLayout
        && CloudExplorerColumnLayout.ShouldShowTreePanel(true, CompactBrowsePanel, ShowFolderTree)
        && !CloudExplorerColumnLayout.ShouldShowContentsPanel(true, CompactBrowsePanel, ShowFolderTree);

    public bool CanGoBack =>
        (IsCompactLayout && ShowEntityInCompact)
        || CloudExplorerColumnLayout.ShouldShowBackToTree(IsCompactLayout, CompactBrowsePanel, ShowFolderTree)
        || (_history.CanGoBack && !IsOnCompactTreePanel);
    public bool ShowBack => CanGoBack;
    /// <summary>QBP1 shell ← (Settings/actions panel). HBT1: never co-paint with Folders tree.</summary>
    public bool ShowShellBack =>
        QuickStoreShellBackChrome.ShouldShowShellBack(
            IsCompactLayout, CompactBrowsePanel, ShowFolderTree, CanGoBack);

    /// <summary>Legacy alias — list chrome no longer hosts ← (QBP1).</summary>
    public bool ShowCompactListBack => ShowShellBack && ShowListPane;

    /// <summary>CFC1/QSC1: show list chrome only when a real folder title is present (QBP1: ← is shell).</summary>
    public bool ShowListChrome =>
        !string.IsNullOrWhiteSpace(HeaderTitle);

    /// <summary>
    /// QSC1/CIT1: never paint product word Cloud as Quick store top title; omit when no entity / My Cloud root.
    /// Nested / SWM / SBM / Recent keep names.
    /// </summary>
    public string HeaderTitle =>
        CurrentEntity is null
            ? string.Empty
            : CloudFolderNavigation.ForEntityHeaderTitle(
                CurrentEntity.Id,
                CurrentEntity.Name,
                _myCloudRootId);
    public string HeaderTypeGlyph =>
        CurrentEntity is null ? ""
        : CurrentEntity.Id == CloudVirtualNodes.SharedWithMeId
          || CurrentEntity.Id == CloudVirtualNodes.SharedByMeId ? "👥"
        : CurrentEntity.Id == CloudVirtualNodes.RecentId ? "🕒"
        : _photosLibraryId is { } lib && CurrentEntity.Id == lib ? "🖼"
        : CurrentEntity.IsFolder ? "📁" : "📄";
    /// <summary>
    /// CIP3: Entity/info subtitle is share-root captions only — never parent lineage (<c>… › Parent</c>).
    /// QSB1: path navigation is Folders tree only (no path-strip crumbs).
    /// </summary>
    public string HeaderSubtitle
    {
        get
        {
            if (CurrentEntity is { } ent && _shareRootCaptions.TryGetValue(ent.Id, out var caption))
                return caption;
            return string.Empty;
        }
    }

    public bool CanNavigateParent =>
        CloudFolderNavigation.CanNavigateParent(
            CurrentEntity is { IsFolder: false },
            BreadcrumbPath.Count);
    public bool IsFolderOpen => CurrentEntity?.IsFolder == true;
    public bool IsFileOpen => CurrentEntity is { IsFolder: false };
    /// <summary>Entity id for the Info panel (AT-S40); empty when nothing is open.</summary>
    public string CurrentEntityIdText => CurrentEntity is { } e ? e.Id.ToString("D") : "";
    /// <summary>CMS1 CIP2 facts: selected/open item sync status label (EN).</summary>
    public string CurrentEntitySyncStatusText
    {
        get
        {
            if (CurrentEntity is null || CloudVirtualNodes.IsVirtual(CurrentEntity.Id))
                return string.Empty;
            if (_pendingDeleteIds.Contains(CurrentEntity.Id))
                return CloudItemSyncStatus.PendingDelete;
            var phase = ResolveSyncPhase(CurrentEntity.Id);
            if (!string.IsNullOrEmpty(phase))
                return CloudItemSyncStatus.LabelForPhase(phase);
            // Mapped folder roots without a phase row still report Synced when mapped.
            if (CurrentEntity.IsFolder && IsFolderSynced(CurrentEntity.Id))
                return CloudItemSyncStatus.Synced;
            return string.Empty;
        }
    }
    public bool HasCurrentEntitySyncStatus => !string.IsNullOrEmpty(CurrentEntitySyncStatusText);
    public bool HasCurrentEntityId =>
        CurrentEntity != null && !CloudVirtualNodes.IsVirtual(CurrentEntity.Id);
    public int ListedChildCount => Items.Count;
    public string ListedChildCountText => ListedChildCount == 1 ? "1 item" : $"{ListedChildCount} items";

    /// <summary>QDN1 / FPI2 — CIP2 facts snapshot for the Info popup (selected/current item).</summary>
    public CloudItemInfoFacts.Snapshot BuildInfoSnapshot(CloudItemViewModel item)
    {
        string? sync = null;
        if (!item.IsVirtualEntry && !CloudVirtualNodes.IsVirtual(item.Id))
        {
            if (_pendingDeleteIds.Contains(item.Id))
                sync = CloudItemSyncStatus.PendingDelete;
            else
            {
                var phase = ResolveSyncPhase(item.Id);
                if (!string.IsNullOrEmpty(phase))
                    sync = CloudItemSyncStatus.LabelForPhase(phase);
                else if (item.IsFolder && IsFolderSynced(item.Id))
                    sync = CloudItemSyncStatus.Synced;
                else if (!string.IsNullOrWhiteSpace(item.SyncBadgeText))
                    sync = item.SyncBadgeText;
            }
        }

        string? idText = null;
        if (!item.IsVirtualEntry && !CloudVirtualNodes.IsVirtual(item.Id) && item.Id != Guid.Empty)
            idText = item.Id.ToString("D");

        string? childCount = null;
        string? size = null;
        string? shareHint = null;
        var isCurrent = CurrentEntity?.Id == item.Id;
        if (item.IsFolder && isCurrent)
        {
            childCount = ListedChildCountText;
            if (!string.IsNullOrWhiteSpace(FolderSizeSummary))
                size = FolderSizeSummary;
            if (ShowSharedBrowseOnlyHint)
                shareHint = SharedBrowseOnlyHintText;
        }
        else if (!string.IsNullOrWhiteSpace(item.SizeDisplay) && item.SizeDisplay != "—")
        {
            size = item.SizeDisplay;
        }

        string? mapping = null;
        if (item.IsFolder)
        {
            var map = SyncMappings.FirstOrDefault(m => m.CloudFolderId == item.Id);
            if (!string.IsNullOrWhiteSpace(map?.LocalPath))
                mapping = map.LocalPath;
        }

        // FPI2: Presence from listing/tree chrome — never leave Id-only when presence is known.
        string? presence = null;
        if (item.IsFolder && !item.IsVirtualEntry && !CloudVirtualNodes.IsVirtual(item.Id))
        {
            var presenceKind = item.Presence;
            if (presenceKind == CloudInteractiveListing.CloudPresenceKind.Unknown
                && _folderTreePresence.TryGetValue(item.Id, out var treePresence))
                presenceKind = treePresence;
            if (presenceKind == CloudInteractiveListing.CloudPresenceKind.Unknown
                && QuickStoreLocalRoot.IsLocalBrowseId(item.Id))
                presenceKind = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
            if (presenceKind == CloudInteractiveListing.CloudPresenceKind.Unknown
                && IsFolderSynced(item.Id))
                presenceKind = CloudInteractiveListing.CloudPresenceKind.Both;
            // UAM1: provisional LocalOnly under map — never Info-default to Both.
            if (presenceKind == CloudInteractiveListing.CloudPresenceKind.Unknown
                && CloudInteractiveListing.IsProvisionalLocalId(item.Id))
                presenceKind = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
            var underMap = item.UnderSyncMap
                || _folderTreeUnderMap.Contains(item.Id)
                || IsFolderSynced(item.Id)
                || CloudInteractiveListing.IsProvisionalLocalId(item.Id);
            presence = CloudInteractiveListing.InfoPresenceLabel(presenceKind, underMap);
            if (string.IsNullOrEmpty(presence))
                presence = null;
        }

        return new CloudItemInfoFacts.Snapshot(
            Title: string.IsNullOrWhiteSpace(item.Name) ? "Info" : item.Name,
            PresenceLabel: presence,
            SyncLabel: sync,
            IdText: idText,
            ChildCountText: childCount,
            SizeText: size,
            MappingPath: mapping,
            ShareHint: shareHint);
    }

    /// <summary>
    /// Mapped local folder size. Cached and refreshed off the UI thread — never walk
    /// AllDirectories synchronously during CurrentEntity change (#cloud-folder-responsiveness).
    /// </summary>
    public string? FolderSizeSummary => _folderSizeSummary;

    public ICommand RefreshCommand { get; }
    public ICommand NewFolderCommand { get; }
    public ICommand UploadCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand DeleteCurrentCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand NavigateToBreadcrumbCommand { get; }
    public ICommand NavigateParentCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand NewSubfolderCommand { get; }
    /// <summary>QFR1: Rename writable folder (tree + list context menu).</summary>
    public ICommand RenameCommand { get; }
    public ICommand UploadHereCommand { get; }
    public ICommand DownloadCommand { get; }
    public ICommand DownloadCurrentCommand { get; }
    /// <summary>Parameter: a row (<see cref="CloudItemViewModel"/>) or null for <see cref="CurrentEntity"/>.</summary>
    public ICommand CopyLinkCommand { get; }
    /// <summary>Parameter: a row (<see cref="CloudItemViewModel"/>) or null for <see cref="CurrentEntity"/> — Guid D only.</summary>
    public ICommand CopyIdCommand { get; }
    /// <summary>Parameter: a row (<see cref="CloudItemViewModel"/>) or null for <see cref="CurrentEntity"/>.</summary>
    public ICommand OpenInBrowserCommand { get; }
    public string CopyIdLabel =>
        ShareAccountStrings.CopyIdLabel(_settingsService.LoadSettings().UiLanguage);
    /// <summary>Opens the Share side sheet for current entity or a row parameter.</summary>
    public ICommand OpenShareCommand { get; }
    public ShareSheetViewModel ShareSheet { get; }
    public string ShareButtonLabel =>
        ShareSheetStrings.ShareButton(_settingsService.LoadSettings().UiLanguage);
    public ICommand AddLocalFolderCommand { get; }
    /// <summary>QSL1: explicit E6 Map (auth-gated) — not local-only Add.</summary>
    public ICommand MapLocalFolderCommand { get; }
    public ICommand SyncCurrentMappingCommand { get; }
    public ICommand ForceUploadCurrentMappingCommand { get; }
    public ICommand ForceDownloadCurrentMappingCommand { get; }
    public ICommand UnmapCurrentFolderCommand { get; }
    public ICommand ShowErrorDetailsCommand { get; }
    /// <summary>LFB1 AT-LFB1-8: open the modeless Sync log popup.</summary>
    public ICommand ShowSyncLogCommand { get; }
    public MappedSyncLog SyncLog { get; private set; } = new();
    public ICommand CancelCloudOpCommand { get; }
    public ICommand RetryCloudOpCommand { get; }

    public CloudItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (ReferenceEquals(_selectedItem, value)) return;
            _selectedItem = value;
            OnPropertyChanged();
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public event Action<string, Stream>? DownloadFile;

    public void ReturnToListInCompact()
    {
        if (IsCompactLayout)
            ShowEntityInCompact = false;
    }

    /// <summary>E9h: open folder/file/locations while narrow → contents panel (AT-CE26).</summary>
    public void EnterCompactContents()
    {
        if (!IsCompactLayout) return;
        ShowContentsInCompact = true;
    }

    /// <summary>Esc: close Share sheet, entity→list, or contents→tree on compact; caller focuses the list.</summary>
    public bool HandleEscape()
    {
        if (ShareSheet.IsOpen)
        {
            ShareSheet.CloseCommand.Execute(null);
            return true;
        }

        if (IsCompactLayout && ShowEntityInCompact)
        {
            ShowEntityInCompact = false;
            return true;
        }

        if (CloudExplorerColumnLayout.ShouldShowBackToTree(IsCompactLayout, CompactBrowsePanel, ShowFolderTree))
        {
            ShowContentsInCompact = false;
            return true;
        }

        return false;
    }

    private void NotifyCompactChromeChanged()
    {
        OnPropertyChanged(nameof(CompactBrowsePanel));
        OnPropertyChanged(nameof(ShowEntityPane));
        OnPropertyChanged(nameof(ShowListPane));
        OnPropertyChanged(nameof(ShowQuickStoreContentsList));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(ShowBack));
        OnPropertyChanged(nameof(ShowShellBack));
        OnPropertyChanged(nameof(ShowCompactListBack));
        OnPropertyChanged(nameof(ShowListChrome));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task HandleBackAsync()
    {
        // E9h: entity → list, then contents → tree (parity with Android Back-to-tree). History after.
        if (IsCompactLayout && ShowEntityInCompact)
        {
            ShowEntityInCompact = false;
            return;
        }

        if (CloudExplorerColumnLayout.ShouldShowBackToTree(IsCompactLayout, CompactBrowsePanel, ShowFolderTree))
        {
            ShowContentsInCompact = false;
            return;
        }

        if (_history.CanGoBack && !IsOnCompactTreePanel)
            await GoBackAsync();
    }

    private void NotifyHeaderAndInfoChanged()
    {
        OnPropertyChanged(nameof(HeaderTitle));
        OnPropertyChanged(nameof(ShowListChrome));
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(HeaderTypeGlyph));
        OnPropertyChanged(nameof(CanNavigateParent));
        OnPropertyChanged(nameof(IsFolderOpen));
        OnPropertyChanged(nameof(IsFileOpen));
        OnPropertyChanged(nameof(CurrentEntityIdText));
        OnPropertyChanged(nameof(HasCurrentEntityId));
        OnPropertyChanged(nameof(CurrentEntitySyncStatusText));
        OnPropertyChanged(nameof(HasCurrentEntitySyncStatus));
        OnPropertyChanged(nameof(ListedChildCount));
        OnPropertyChanged(nameof(ListedChildCountText));
        OnPropertyChanged(nameof(CurrentFolderMapping));
        OnPropertyChanged(nameof(HasCurrentFolderMapping));
        OnPropertyChanged(nameof(CurrentFolderMappingPath));
        ScheduleFolderSizeRefresh();
        OnPropertyChanged(nameof(CanMapCurrentFolder));
        OnPropertyChanged(nameof(CanDeleteCurrentEntity));
        OnPropertyChanged(nameof(ShowAddLocalFolderCta));
        OnPropertyChanged(nameof(ShowMapLocalFolderCta));
        OnPropertyChanged(nameof(AddLocalFolderCtaLabel));
        OnPropertyChanged(nameof(AddLocalFolderAutomationName));
        OnPropertyChanged(nameof(MapLocalFolderCtaLabel));
        OnPropertyChanged(nameof(MapLocalFolderAutomationName));
        OnPropertyChanged(nameof(MapThisFolderLabel));
        OnPropertyChanged(nameof(IsInSharedWithMeScope));
        OnPropertyChanged(nameof(ShowSharedBrowseOnlyHint));
        OnPropertyChanged(nameof(SharedBrowseOnlyHintText));
        OnPropertyChanged(nameof(CanLeaveCurrentSharedRoot));
        OnPropertyChanged(nameof(ShareButtonLabel));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(ShowBack));
        OnPropertyChanged(nameof(ShowShellBack));
        OnPropertyChanged(nameof(ShowCompactListBack));
    }

    private static string FormatByteSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} {units[unit]}" : $"{size:0.#} {units[unit]}";
    }

    /// <summary>
    /// Clear size immediately, compute under mapped local path on a thread-pool worker, then bind.
    /// </summary>
    private void ScheduleFolderSizeRefresh()
    {
        _folderSizeSummary = null;
        OnPropertyChanged(nameof(FolderSizeSummary));
        var path = CurrentFolderMapping?.LocalPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;

        var gen = ++_folderSizeGeneration;
        var localPath = path;
        _ = Task.Run(() =>
        {
            string? text = null;
            try
            {
                text = FormatByteSize(CloudFolderNavigation.SumLocalBytes(localPath));
            }
            catch
            {
                // Soft-fail size only; navigation must stay responsive.
            }

            void Apply()
            {
                if (gen != _folderSizeGeneration) return;
                _folderSizeSummary = text;
                OnPropertyChanged(nameof(FolderSizeSummary));
            }

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null)
                dispatcher.BeginInvoke(Apply, CloudFolderNavigation.AfterChromePaint);
            else
                Apply();
        });
    }

    /// <summary>
    /// Change-then-wait chrome before GetEntities: paint last-good disk cache when present
    /// (#comm-win-sick-connection); otherwise clear to empty+Loading.
    /// CTS1: also paint Folders tree from Soft Ready / disk / mappings / Loading placeholder
    /// so the left pane is never silently blank while Sync/Api finishes.
    /// </summary>
    private void BeginFolderListingLoad()
    {
        SelectedItem = null;
        var folderId = ListedFolderId;
        var painted = folderId is { } id && TryPaintListingFromDisk(id, selectedId: null, reset: true);
        if (!painted && PreferOnlineUiCache.ShouldClearChromeForLoad(hasCachedPayloadForTarget: false)
            && Items.Count > 0)
            Items.Clear();
        NotifyListingChrome();
        TryPaintFolderTreeAsap();
        // Do not mask Force lock-wait / download (live FAIL 1.0.87 FORCE_NO_PROGRESS)
        // or LFB1 pipeline Syncing {root} · step (installed FAIL 1.2.94).
        if (!ShouldKeepMappedSyncStatus(_statusText))
            StatusText = "Loading...";
    }

    private static async Task YieldForChromePaintAsync()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null)
            await dispatcher.InvokeAsync(static () => { }, CloudFolderNavigation.AfterChromePaint);
        else
            await Task.Yield();
    }

    /// <summary>Refresh cloud folder listing without clearing selection or flashing empty. Clears offline banner on success.</summary>
    public async Task RefreshFromRealtimeAsync()
    {
        if (!_authService.IsAuthenticated) return;
        if (ListedFolderId.HasValue)
            await LoadCurrentAsync(quiet: true);
    }

    /// <summary>Full reconcile from SignalR <c>data_changed</c> (or coalesced after busy sync).</summary>
    public Task RequestFullSyncFromRealtimeAsync() => _mappedSync.RequestFullSyncAsync();

    /// <summary>Local-only push after Notes page save (same as interval).</summary>
    public void RequestLocalPushAfterNoteSave() => _ = _mappedSync.RequestLocalPushAsync();

    public void StopAutoSync() => _mappedSync.StopAutoSyncInterval();

    public async Task EnsureRootAsync()
    {
        if (_authService.CurrentToken == null) return;
        var userId = _authService.CurrentToken.UserId;
        var list = await _api.GetEntitiesAsync(new[] { userId }, includeValues: false);
        await ApplyCanonicalCloudRootFromUserChildrenAsync(list, userId).ConfigureAwait(true);
        _history.Clear();
        _locations.Clear();
        // E9f: cold open = My Cloud (never HubId / BuildHubListing as start).
        var lang = _settingsService.LoadSettings().UiLanguage;
        var myCloudName = ShareSheetStrings.MyCloud(lang);
        var startId = CloudEntityRestore.ColdOpenFolderId(_myCloudRootId);
        await OpenAsync(
            new CloudEntityRef(startId, CloudEntityKind.Folder, myCloudName, null),
            new[] { new CloudBreadcrumbEntry { Id = startId, Name = myCloudName } },
            pushHistory: false);
    }

    /// <summary>
    /// Resolve My Cloud among possibly duplicate user CloudRoots. Prefers non-mapped roots so a bloated
    /// Drive-style CloudRoot mapped to NotesRoot cannot become the hub “My Cloud” target. When mappings
    /// are empty, prefer LastOpen if it is a known CloudRoot (not earliest CreationTime alone).
    /// After Code=name: discover via kind-parent AND (root+folder+me) plus legacy Code=CloudRoot.
    /// Empty preferred loses to richer folder-child counts (Android Soft Ready cousin).
    /// </summary>
    private async Task ApplyCanonicalCloudRootFromUserChildrenAsync(
        IReadOnlyList<GetEntitiesResult>? underUser,
        Guid userId)
    {
        var byId = new Dictionary<Guid, CloudRootSelection.Candidate>();
        foreach (var e in underUser ?? Array.Empty<GetEntitiesResult>())
        {
            if (!CloudEntityClassify.IsCloudRootCode(e.Code)) continue;
            byId[e.Id] = new CloudRootSelection.Candidate(e.Id, e.CreationTime, e.MainParentId);
        }

        try
        {
            var kindRoots = await _api.GetMyCloudRootsAsync(userId, includeValues: false)
                .ConfigureAwait(true);
            foreach (var e in kindRoots ?? new List<GetEntitiesResult>())
            {
                if (e.Id == Guid.Empty) continue;
                if (!byId.ContainsKey(e.Id))
                    byId[e.Id] = new CloudRootSelection.Candidate(e.Id, e.CreationTime, e.MainParentId);
                else if (byId[e.Id].MainParentId is null && e.MainParentId is { } mp)
                    byId[e.Id] = new CloudRootSelection.Candidate(e.Id, e.CreationTime, mp);
            }
        }
        catch
        {
            // Soft-fail: legacy Code filter alone (pre-kind-parent Api).
        }

        // AT-FPI1-5 residual: kind-parent may be ghost-only; absorb CloudRoot ancestors of maps
        // (and owned-folder MainParent climb when still no non-self root).
        await AbsorbMissingHealthyCloudRootsAsync(userId, byId).ConfigureAwait(true);

        var roots = byId.Values.ToList();
        _knownCloudRootIds.Clear();
        foreach (var r in roots)
            _knownCloudRootIds.Add(r.Id);
        _cloudRootsProvenFromApi = true;

        var mapped = new HashSet<Guid>(SyncMappings.Select(m => m.CloudFolderId));
        var lastOpen = _settingsService.LoadSettings().LastOpenCloudEntityId;
        var preferred = CloudRootSelection.ResolvePreferredCloudRootId(
            _knownCloudRootIds, lastOpen, _myCloudRootId);

        Dictionary<Guid, int>? counts = null;
        if (roots.Count > 1)
        {
            counts = new Dictionary<Guid, int>();
            foreach (var r in roots)
            {
                try
                {
                    var kids = await _api.GetEntitiesAsync(
                        new[] { r.Id },
                        includeValues: false,
                        maxPages: 1,
                        pageSize: CloudApiService.InteractiveListingPageSize).ConfigureAwait(true);
                    counts[r.Id] = CloudInteractiveListing.FolderChildCount(kids ?? new List<GetEntitiesResult>());
                }
                catch
                {
                    counts[r.Id] = 0;
                }
            }
        }

        var picked = CloudRootSelection.PickCanonicalPreferringRichness(
            roots, mapped, preferred, counts);
        if (picked is { } id && id != Guid.Empty)
        {
            _myCloudRootId = id;
            _folderTreeCodes[id] = CloudEntityCodes.CloudRoot;
            if (preferred is { } pref && pref != id)
                PersistLastOpenCloudEntityId(id);
            return;
        }

        _myCloudRootId = await _api.AddEntityAsync(CloudEntityCodes.CloudRoot, new[] { userId })
            .ConfigureAwait(true);
        _knownCloudRootIds.Add(_myCloudRootId);
        _folderTreeCodes[_myCloudRootId] = CloudEntityCodes.CloudRoot;
    }

    /// <summary>
    /// AT-FPI1-5: when kind+under-user only yield self-parented ghosts, absorb CloudRoot
    /// ancestors of sync mappings (IdsToFindParents / MainParent chain), else climb a short
    /// AND(folder-kind, me) owned-folder sample.
    /// </summary>
    private async Task AbsorbMissingHealthyCloudRootsAsync(
        Guid userId,
        Dictionary<Guid, CloudRootSelection.Candidate> byId)
    {
        void Absorb(GetEntitiesResult e)
        {
            if (e.Id == Guid.Empty) return;
            if (!CloudEntityClassify.IsCloudRootCode(e.Code)) return;
            if (!byId.ContainsKey(e.Id))
                byId[e.Id] = new CloudRootSelection.Candidate(e.Id, e.CreationTime, e.MainParentId);
            else if (byId[e.Id].MainParentId is null && e.MainParentId is { } mp)
                byId[e.Id] = new CloudRootSelection.Candidate(e.Id, e.CreationTime, mp);
        }

        var mappingIds = CloudRootDiscovery.MappingAnchorIds(SyncMappings.Select(m => m.CloudFolderId));
        foreach (var id in mappingIds.Take(CloudRootDiscovery.OwnedFolderAnchorMax))
            await AbsorbCloudRootAncestorsOfAsync(id, Absorb).ConfigureAwait(true);

        if (!CloudRootDiscovery.ShouldClimbOwnedFolderAnchors(byId.Values.ToList()))
            return;

        List<GetEntitiesResult> owned;
        try
        {
            // AND(folder-kind, me) — same MatchAny=false default as GetEntitiesAsync.
            owned = await _api.GetEntitiesAsync(
                    new[] { CloudEntityCodes.FolderKindEntityId, userId },
                    includeValues: false,
                    maxPages: 1,
                    pageSize: CloudRootDiscovery.OwnedFolderAnchorMax)
                .ConfigureAwait(true);
        }
        catch
        {
            return;
        }

        if (owned == null || owned.Count == 0) return;

        var parentById = owned
            .Where(e => e.Id != Guid.Empty)
            .ToDictionary(e => e.Id, e => e.MainParentId);
        var seeds = CloudRootDiscovery.ClimbSeedIds(owned.Select(e => e.Id), parentById);
        foreach (var id in seeds)
        {
            await AbsorbCloudRootAncestorsOfAsync(id, Absorb).ConfigureAwait(true);
            if (!CloudRootDiscovery.ShouldClimbOwnedFolderAnchors(byId.Values.ToList()))
                return;
        }
    }

    private async Task AbsorbCloudRootAncestorsOfAsync(
        Guid entityId,
        Action<GetEntitiesResult> absorb)
    {
        if (entityId == Guid.Empty) return;
        try
        {
            var parents = await _api.GetParentEntitiesAsync(entityId, includeValues: false)
                .ConfigureAwait(true);
            foreach (var p in parents ?? new List<GetEntitiesResult>())
            {
                if (CloudEntityClassify.IsCloudRootCode(p.Code))
                    absorb(p);
            }
        }
        catch
        {
            // Soft-fail parent probe.
        }

        var cursor = entityId;
        for (var hop = 0; hop < 3; hop++)
        {
            List<GetEntitiesResult> ents;
            try
            {
                ents = await _api.GetEntitiesByIdsAsync(new[] { cursor }, includeValues: false)
                    .ConfigureAwait(true);
            }
            catch
            {
                return;
            }

            var e = ents?.FirstOrDefault();
            if (e == null) return;
            if (CloudEntityClassify.IsCloudRootCode(e.Code))
            {
                absorb(e);
                return;
            }

            if (e.MainParentId is not { } mp || mp == Guid.Empty)
                return;
            cursor = mp;
        }
    }

    public async Task LoadCurrentAsync(bool quiet = true, Guid? restoreSelectionId = null)
    {
        if (ListedFolderId is not { } folderId) return;
        // FTD2: Refresh / LastOpen stuck on QSL1 User_Test_1 must reopen the mapped Cloud folder.
        if (QuickStoreLocalRoot.IsLocalRootId(folderId)
            && TryFindLocalOnlyRootPathById(folderId, out var mappedLocal)
            && CloudMappingMirrorPaths.TryFindMappingCoveringLocalPath(
                mappedLocal, SyncMappings, out _))
        {
            if (await TryOpenMappedFolderForLocalPathAsync(mappedLocal).ConfigureAwait(true))
                return;
        }

        var folderChanged = _listedFolderId != folderId;
        if (folderChanged)
            SelectedItem = null;
        var selectedId = restoreSelectionId ?? SelectedItem?.Id;
        var loadGen = ++_listingLoadGeneration;
        // Supersede any in-flight values hydrate so Refresh cannot stack IncludeValues Take with listing.
        _listingHydrateGeneration++;

        // SYN1: mapped name-open / breadcrumb / Back paint from the local DB only.
        if (IsSyn1MappedFolderNav(folderId))
        {
            if (folderChanged)
                SelectedItem = null;
            await PaintCurrentFolderFromLocalDbAsync().ConfigureAwait(true);
            return;
        }

        // LFB1/LDS1: paint listing-cache / Soft Ready from the local store so nav stays usable.
        if (!CloudVirtualNodes.IsVirtual(folderId))
        {
            TryPaintListingFromDisk(folderId, selectedId, reset: folderChanged);
            TryPaintFolderTreeAsap();
            await YieldForChromePaintAsync();
            if (loadGen != _listingLoadGeneration || ListedFolderId != folderId) return;
            if (TryCompleteStoreFirstNav(folderId, selectedId, folderChanged, loadGen))
            {
                NotifyListingChrome();
                return;
            }
        }

        if (!quiet && !IsForceProgressStatus(_statusText))
            StatusText = "Loading...";
        try
        {
            List<CloudItemViewModel> fresh;
            if (folderId == CloudVirtualNodes.HubId)
            {
                if (PhotosLibrary.IsSurfaceEnabled())
                    await EnsurePhotosLibraryIdAsync();
                fresh = BuildHubListing();
            }
            else if (folderId == CloudVirtualNodes.SharedWithMeId)
            {
                fresh = await LoadSharedWithMeListingAsync();
            }
            else if (folderId == CloudVirtualNodes.SharedByMeId)
            {
                fresh = await LoadSharedByMeListingAsync();
            }
            else if (folderId == CloudVirtualNodes.RecentId)
            {
                fresh = await LoadRecentListingAsync();
            }
            else
            {
                // Values-light + smaller Take (API-cached): IncludeValues Take=200 on MyNotesFolder
                // ~15s alone / ~57s under cold-start; values-light alone still timed out on 1.0.93
                // when tree hydrate + Refresh stacked Interactive GetEntities past UI timeout.
                // QSL1: unmapped local-only root / child — disk listing only (no Api / no SyncEngine).
                if (QuickStoreLocalRoot.IsLocalBrowseId(folderId)
                    || (_folderTreeLocalDirectory.ContainsKey(folderId)
                        && !IsFolderSynced(folderId)
                        && CloudInteractiveListing.IsProvisionalLocalId(folderId) == false
                        && folderId != _myCloudRootId
                        && !_knownCloudRootIds.Contains(folderId)
                        && TryResolveLocalOnlyDirectory(folderId, out _, out _, out _)))
                {
                    // LDS1: paint last store listing; disk scan fills the store in background.
                    fresh = BuildListingCacheItems(folderId);
                    ScheduleLocalFolderScanBackground(folderId, selectedId, loadGen);
                }
                // CML1: provisional local-only folder under a map — skip GetEntities (not an Api id).
                else if (CloudInteractiveListing.IsProvisionalLocalId(folderId))
                {
                    fresh = new List<CloudItemViewModel>();
                }
                else
                {
                    var list = await _api.GetEntitiesAsync(
                        new[] { folderId },
                        includeValues: false,
                        maxPages: CloudApiService.InteractiveListingMaxPages,
                        pageSize: CloudApiService.InteractiveListingPageSize);
                    if (loadGen != _listingLoadGeneration || ListedFolderId != folderId) return;

                    var rawApiCount = list?.Count ?? 0;
                    var syncedIds = new HashSet<Guid>(SyncMappings.Select(m => m.CloudFolderId));
                    fresh = (list ?? new List<GetEntitiesResult>())
                        .Where(e => !_deletedRemoteIds.Contains(e.Id))
                        .Select(e => ToListItem(e, syncedIds, ResolveListingMetaName))
                        .OrderByDescending(x => x.IsFolder)
                        .ThenByDescending(x => x.UpdateTime)
                        .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    // Soft Ready only when Api is truly empty — not when tombstones emptied a
                    // stale echo of deleted ids (1.0.118 Soft Ready empty → delete no-op).
                    if (fresh.Count == 0
                        && CloudInteractiveListing.ShouldSoftReadyAfterApiListing(rawApiCount))
                    {
                        var soft = TryBuildSoftReadyItems(folderId);
                        if (soft is { Count: > 0 })
                            fresh = soft;
                    }
                }

                // CML1: mapped folder → local disk ∪ cloud/graph children + presence.
                // QSL1 local-only browse skips union (no map / no presence invent).
                if (!QuickStoreLocalRoot.IsLocalBrowseId(folderId))
                    fresh = ApplyMappedLocalUnion(folderId, fresh);
            }

                // QSL1: surface unmapped Notes roots beside My Cloud kids (Explorer entry points).
            AppendUnmappedLocalRootRows(folderId, fresh);

            // User may have navigated away / newer Refresh superseded this load.
            if (loadGen != _listingLoadGeneration || ListedFolderId != folderId) return;

            ApplyCheapItemSizes(fresh);
            PaintListingThroughLook(fresh, selectedId, reset: folderChanged);
            PersistListingDiskAsap(folderId, fresh);
            _listedFolderId = folderId;
            ClearNetworkBanner();
            // Navigate sets Loading even when quiet — settle to quiet Ready (reserved chrome stays).
            // Never clobber Force lock-wait / Force download… (tester FAIL 1.0.87)
            // or LFB1 pipeline Syncing {root} · local|cloud meta|file bytes (tester FAIL 1.2.94).
            if (!ShouldKeepMappedSyncStatus(_statusText))
                StatusText = "Ready";
            // Serialize post-paint work: tree first (values-light), then soft values hydrate.
            if (!CloudVirtualNodes.IsVirtual(folderId))
            {
                // FTD2: empty LastOpen / provisional listing must still seed hub Folders tree + look tabs.
                SeedFolderTreeFromSoftReadyItems(folderId, fresh);
                _ = ContinueAfterListingReadyAsync(folderId, selectedId, loadGen);
            }
            else
                ScheduleFolderSizeRefresh();
        }
        catch (Exception ex)
        {
            if (loadGen != _listingLoadGeneration)
                return; // superseded Refresh — do not paint Waiting over a newer in-flight load

            // Soft Ready from sync-meta / mappings — sticks past GetEntities timeout.
            // Do not early-return before NotifyListingChrome (IsEmpty stayed true on 1.0.117 Soft Ready).
            if (!CloudVirtualNodes.IsVirtual(folderId)
                && TryApplyMappedSoftReadyOrLocalUnion(folderId, selectedId, folderChanged))
            {
                _listedFolderId = folderId;
                ClearNetworkBanner();
                if (!ShouldKeepMappedSyncStatus(_statusText))
                    StatusText = "Ready";
                SeedFolderTreeFromSoftReadyItems(folderId, Items.ToList());
                _ = ContinueAfterListingReadyAsync(folderId, selectedId, loadGen);
            }
            else
            {
                // Sick connection: if chrome was cleared, paint last-good disk listing before banner.
                if (Items.Count == 0
                    && !CloudVirtualNodes.IsVirtual(folderId)
                    && TryPaintListingFromDisk(folderId, selectedId, reset: true))
                {
                    _listedFolderId = folderId;
                }

                // Keep last list (MergeListing not called); show offline banner (AT-C6).
                // Banner stays hidden while Force progress status is active (ShowNetworkBanner).
                // Keep last-good Folders tree chrome on listing soft-fail — ClearFolderTree here
                // stranded ShowFolderTree=false while contents later recovered (1.0.90 Session-1).
                // First paint: RefreshFolderTreeAsync only runs on success — paint stub when empty
                // so Waiting for network still shows Folders column (1.0.91 Session-1 FAIL).
                TryPaintFolderTreeAsap();
                ReportCaughtException(ex, asNetworkFailure: true);
                // Duplicate/bloated CloudRoot listing timeout → hub so Refresh can recover (not stuck on Drive).
                // Never hub-fallback when last-good listing rows are painted (CACHE_PAINT_CLOUD wipe).
                if (!_recoveringFromRootListingFailure
                    && PreferOnlineUiCache.ShouldFallbackToHubAfterListingSoftFail(
                        CloudRootSelection.ShouldFallbackToHubAfterListingFailure(folderId, _knownCloudRootIds),
                        hasPaintedListingRows: Items.Count > 0))
                {
                    _recoveringFromRootListingFailure = true;
                    try
                    {
                        await EnsureRootAsync().ConfigureAwait(true);
                    }
                    catch
                    {
                        // Banner stays; user can Retry / Refresh.
                    }
                    finally
                    {
                        _recoveringFromRootListingFailure = false;
                    }
                }
            }
        }
        NotifyListingChrome();
    }

    private void NotifyListingChrome()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsSharedWithMeListing));
        OnPropertyChanged(nameof(IsSharedByMeListing));
        OnPropertyChanged(nameof(IsRecentListing));
        OnPropertyChanged(nameof(IsCloudHubListing));
        OnPropertyChanged(nameof(ShowEmptyUpload));
        OnPropertyChanged(nameof(ShowCreateFab));
        OnPropertyChanged(nameof(CreateFabAutomationName));
        OnPropertyChanged(nameof(CreateFabToolTip));
        OnPropertyChanged(nameof(CreateFabNewFolderLabel));
        OnPropertyChanged(nameof(CreateFabUploadLabel));
        OnPropertyChanged(nameof(EmptyListTitle));
        OnPropertyChanged(nameof(EmptyListBody));
        OnPropertyChanged(nameof(EmptyListGlyph));
        OnPropertyChanged(nameof(CanMutateListedFolder));
        OnPropertyChanged(nameof(ShowAddLocalFolderCta));
        OnPropertyChanged(nameof(ShowMapLocalFolderCta));
        OnPropertyChanged(nameof(AddLocalFolderCtaLabel));
        OnPropertyChanged(nameof(AddLocalFolderAutomationName));
        OnPropertyChanged(nameof(MapLocalFolderCtaLabel));
        OnPropertyChanged(nameof(MapLocalFolderAutomationName));
        OnPropertyChanged(nameof(ListedChildCount));
        OnPropertyChanged(nameof(ListedChildCountText));
        OnPropertyChanged(nameof(IsInSharedWithMeScope));
        OnPropertyChanged(nameof(ShowSharedBrowseOnlyHint));
        OnPropertyChanged(nameof(SharedBrowseOnlyHintText));
        OnPropertyChanged(nameof(CanMapCurrentFolder));
        OnPropertyChanged(nameof(CanLeaveCurrentSharedRoot));
    }

    private List<CloudItemViewModel> BuildHubListing()
    {
        var lang = _settingsService.LoadSettings().UiLanguage;
        var rows = new List<CloudItemViewModel>
        {
            new()
            {
                Id = _myCloudRootId,
                Name = ShareSheetStrings.MyCloud(lang),
                IsFolder = true,
                IsVirtualEntry = false,
                TypeGlyphOverride = "📁",
                SubtitleOverride = string.Empty,
                UpdateTime = DateTime.UtcNow
            }
        };

        // Photos hub entry paused (#photos-paused-for-now); keep modules for possible resume.
        if (PhotosLibrary.IsSurfaceEnabled()
            && _photosLibraryId is { } photosLib
            && photosLib != Guid.Empty)
        {
            rows.Add(new CloudItemViewModel
            {
                Id = photosLib,
                Name = ShareSheetStrings.Photos(lang),
                IsFolder = true,
                IsVirtualEntry = false,
                TypeGlyphOverride = "🖼",
                SubtitleOverride = string.Empty,
                UpdateTime = DateTime.UtcNow
            });
        }

        rows.Add(new CloudItemViewModel
        {
            Id = CloudVirtualNodes.SharedWithMeId,
            Name = ShareSheetStrings.SharedWithMe(lang),
            IsFolder = true,
            IsVirtualEntry = true,
            TypeGlyphOverride = "👥",
            SubtitleOverride = string.Empty,
            UpdateTime = DateTime.UtcNow
        });
        rows.Add(new CloudItemViewModel
        {
            Id = CloudVirtualNodes.SharedByMeId,
            Name = ShareSheetStrings.SharedByMe(lang),
            IsFolder = true,
            IsVirtualEntry = true,
            TypeGlyphOverride = "📤",
            SubtitleOverride = string.Empty,
            UpdateTime = DateTime.UtcNow
        });
        rows.Add(new CloudItemViewModel
        {
            Id = CloudVirtualNodes.RecentId,
            Name = ShareSheetStrings.Recent(lang),
            IsFolder = true,
            IsVirtualEntry = true,
            TypeGlyphOverride = "🕒",
            SubtitleOverride = string.Empty,
            UpdateTime = DateTime.UtcNow
        });
        return rows;
    }

    /// <summary>
    /// Recent (C6): show durable MRU; silently drop deleted/forbidden (prune store).
    /// </summary>
    private async Task<List<CloudItemViewModel>> LoadRecentListingAsync()
    {
        var stored = _recentStore.Load();
        if (stored.Count == 0)
            return new List<CloudItemViewModel>();

        var ids = stored.Select(e => e.EntityId).ToArray();
        List<GetEntitiesResult> found;
        try
        {
            found = await _api.GetEntitiesByIdsAsync(ids, includeValues: true);
        }
        catch
        {
            // Offline / transient: show cached names without crashing chrome.
            return stored.Select(e => new CloudItemViewModel
            {
                Id = e.EntityId,
                Name = e.Name,
                IsFolder = e.IsFolder,
                UpdateTime = e.OpenedUtc
            }).ToList();
        }

        var byId = found
            .Where(e => CloudEntityRestore.IsNavigableCloudEntity(e.TypeEntityId, e.Code))
            .ToDictionary(e => e.Id);
        var fresh = new List<CloudItemViewModel>();
        var pruned = new List<CloudRecentEntry>();
        foreach (var entry in stored)
        {
            if (!byId.TryGetValue(entry.EntityId, out var entity))
                continue;
            var name = CloudApiService.GetDisplayName(entity);
            var isFolder = CloudEntityClassify.IsFolder(entity.TypeEntityId, entity.Code);
            fresh.Add(new CloudItemViewModel
            {
                Id = entity.Id,
                Name = name,
                IsFolder = isFolder,
                MimeType = isFolder ? null : CloudApiService.GetMimeType(entity),
                UpdateTime = entry.OpenedUtc
            });
            pruned.Add(entry with { Name = name, IsFolder = isFolder });
        }

        if (pruned.Count != stored.Count)
            _recentStore.Replace(pruned);

        return fresh;
    }

    private async Task<List<CloudItemViewModel>> LoadSharedWithMeListingAsync()
    {
        var lang = _settingsService.LoadSettings().UiLanguage;
        var list = await _api.GetSharedWithMeAsync(includeValues: true);
        _shareRootCaptions.Clear();
        _shareRootCanWrite.Clear();

        var creatorIds = list
            .Where(e => e.UserWhoCreatedId is { } uid && uid != Guid.Empty)
            .Select(e => e.UserWhoCreatedId!.Value)
            .Distinct()
            .ToArray();
        var creatorNames = new Dictionary<Guid, string>();
        if (creatorIds.Length > 0)
        {
            var creators = await _api.GetEntitiesByIdsAsync(creatorIds, includeValues: true);
            foreach (var c in creators)
                creatorNames[c.Id] = CloudApiService.GetDisplayName(c);
        }

        var syncedIds = new HashSet<Guid>(SyncMappings.Select(m => m.CloudFolderId));
        var fresh = new List<CloudItemViewModel>();
        foreach (var e in list
                     .OrderByDescending(x => CloudEntityClassify.IsFolder(x.TypeEntityId, x.Code))
                     .ThenByDescending(x => x.UpdateTime)
                     .ThenBy(x => CloudApiService.GetDisplayName(x), StringComparer.OrdinalIgnoreCase))
        {
            var canWrite = e.CanWrite == true;
            string creatorName;
            if (e.UserWhoCreatedId is { } cid && creatorNames.TryGetValue(cid, out var n) && !string.IsNullOrWhiteSpace(n))
                creatorName = n;
            else if (e.UserWhoCreatedId is { } missing)
                creatorName = missing.ToString("N")[..8];
            else
                creatorName = "—";
            var caption = ShareSheetStrings.SharedRowSubtitle(lang, creatorName, canWrite);
            _shareRootCaptions[e.Id] = caption;
            _shareRootCanWrite[e.Id] = canWrite;
            var isFolder = CloudEntityClassify.IsFolder(e.TypeEntityId, e.Code);
            fresh.Add(new CloudItemViewModel
            {
                Id = e.Id,
                Name = CloudApiService.GetDisplayName(e),
                IsFolder = isFolder,
                IsSynced = isFolder && syncedIds.Contains(e.Id),
                IsShareRoot = true,
                CanWriteShare = canWrite,
                SubtitleOverride = caption,
                UpdateTime = e.UpdateTime
            });
        }

        return fresh;
    }

    /// <summary>
    /// Shared by me (AT-S53): outbound writeable roots + people/guest summary.
    /// Sheet remains detail truth — Share… via existing OpenShareCommand. No AddParent / Leave.
    /// </summary>
    private async Task<List<CloudItemViewModel>> LoadSharedByMeListingAsync()
    {
        var lang = _settingsService.LoadSettings().UiLanguage;
        List<SharedByMeRootResult> roots;
        try
        {
            roots = await _api.ListSharedByMeAsync(skip: 0, take: 100);
        }
        catch (Exception ex)
        {
            // Prod may lag LocalStand tip; never crash Cloud chrome on HTML/404 bodies.
            // Soft-fail gateway HTML — do not append openresty dump to status strip.
            var failed = ShareSheetStrings.SharedByMeLoadFailed(lang);
            StatusText = CloudStatusFormatting.ShouldUseWaitingForNetworkStatus(ex)
                ? failed
                : failed + " " + CloudStatusFormatting.SanitizeMessage(ex.Message);
            return new List<CloudItemViewModel>();
        }

        if (roots.Count == 0)
            return new List<CloudItemViewModel>();

        var ids = roots.Select(r => r.EntityId).Where(id => id != Guid.Empty).ToArray();
        var metaById = new Dictionary<Guid, GetEntitiesResult>();
        if (ids.Length > 0)
        {
            try
            {
                var found = await _api.GetEntitiesByIdsAsync(ids, includeValues: true);
                foreach (var e in found)
                    metaById[e.Id] = e;
            }
            catch
            {
                // Listing still usable with API names; treat unknown codes as folders.
            }
        }

        var syncedIds = new HashSet<Guid>(SyncMappings.Select(m => m.CloudFolderId));
        var fresh = new List<CloudItemViewModel>();
        foreach (var root in roots)
        {
            if (root.EntityId == Guid.Empty)
                continue;
            metaById.TryGetValue(root.EntityId, out var meta);
            var name = !string.IsNullOrWhiteSpace(root.EntityName)
                ? root.EntityName!
                : meta is not null
                    ? CloudApiService.GetDisplayName(meta)
                    : root.EntityId.ToString("N")[..8];
            var isFolder = meta is null
                || CloudEntityClassify.IsFolder(meta.TypeEntityId, meta.Code)
                || !CloudEntityClassify.IsFile(meta.TypeEntityId, meta.Code);
            var peopleNames = root.PeoplePreview
                .Select(p => p.DisplayName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToList();
            var caption = SharedByMeSummary.RowSubtitle(
                lang,
                peopleNames,
                root.PeopleMoreCount,
                root.LiveGuestLinkCount,
                root.HasPublicAccess);
            if (!string.IsNullOrWhiteSpace(caption))
                _shareRootCaptions[root.EntityId] = caption;
            _outboundShareRootIds.Add(root.EntityId);
            fresh.Add(new CloudItemViewModel
            {
                Id = root.EntityId,
                Name = name,
                IsFolder = isFolder,
                IsSynced = isFolder && syncedIds.Contains(root.EntityId),
                IsShareRoot = true,
                CanWriteShare = true,
                SubtitleOverride = caption,
                UpdateTime = meta?.UpdateTime ?? DateTime.UtcNow
            });
        }

        return fresh;
    }

    /// <summary>E12: whether Delete should offer me-only vs for-all (share roots / outbound grants).</summary>
    public bool IsSwmShareRootItem(CloudItemViewModel item)
    {
        if (item.IsVirtualEntry || CloudVirtualNodes.IsVirtual(item.Id)) return false;
        if (IsSharedWithMeListing && item.IsShareRoot) return true;
        var active = CloudSharedScope.TryGetActiveShareRootId(BreadcrumbPath.Select(b => b.Id));
        return active == item.Id && _shareRootCanWrite.ContainsKey(item.Id);
    }

    public async Task<bool> ResolveIsSharedDeleteTargetAsync(CloudItemViewModel item)
    {
        if (item.IsVirtualEntry || CloudVirtualNodes.IsVirtual(item.Id)) return false;
        var swmRoot = IsSwmShareRootItem(item);
        var knownOutbound = _outboundShareRootIds.Contains(item.Id);
        var hasExternal = false;
        // AT-SFD-4: always probe grants — skipping when swmRoot already true left knownOutbound
        // false and PreferDetach fell through to creator Leave (MainParent no-op).
        try
        {
            var callerId = _authService.CurrentToken?.UserId ?? Guid.Empty;
            var grants = await _api.ListShareGrantsAsync(item.Id);
            // AT-SFD-2: owner self-grant alone is not "shared" — ignore permissionForId == caller.
            hasExternal = CloudSharedDelete.HasExternalGrants(
                grants.Select(g => g.PermissionForId),
                callerId);
            if (hasExternal)
                _outboundShareRootIds.Add(item.Id);
        }
        catch
        {
            // Probe failed — keep E10 single confirm rather than block delete.
        }

        return CloudSharedDelete.IsSharedDeleteTarget(
            swmRoot,
            knownOutbound || hasExternal,
            hasExternal);
    }

    public void RememberOutboundShareRoot(Guid entityId)
    {
        if (entityId != Guid.Empty)
            _outboundShareRootIds.Add(entityId);
    }

    private string ResolveSyncPhase(Guid remoteId)
    {
        if (_pendingDeleteIds.Contains(remoteId))
            return CloudItemSyncStatus.PhasePendingDelete;
        var meta = _listingMetaStore.FindByRemoteId(remoteId);
        return meta?.SyncPhase ?? "";
    }

    private void ApplyItemSyncPhase(CloudItemViewModel item)
    {
        if (item.IsVirtualEntry) return;
        var phase = ResolveSyncPhase(item.Id);
        if (string.IsNullOrEmpty(phase) && item.IsFolder && IsFolderSynced(item.Id))
            phase = CloudItemSyncStatus.PhaseSynced;
        item.SyncPhase = phase;
    }

    private string? ResolveListingMetaName(Guid remoteId)
    {
        var meta = _listingMetaStore.FindByRemoteId(remoteId);
        var leaf = meta == null ? null : CloudInteractiveListing.LeafName(meta.RelativePath);
        var mappingName = SyncMappings
            .FirstOrDefault(m => m.CloudFolderId == remoteId)
            ?.CloudFolderName;
        var listed = Items.FirstOrDefault(i => i.Id == remoteId && i.IsFolder)?.Name;
        return CloudInteractiveListing.ResolveAlternateFolderName(
            remoteId,
            leaf,
            mappingName,
            listed);
    }

    /// <summary>
    /// After Ready paint: Folders tree (values-light) then soft values hydrate — never parallel with
    /// each other or with a superseded listing load (1.0.93 MyNotesFolder STUCK_LISTING).
    /// </summary>
    private async Task ContinueAfterListingReadyAsync(Guid folderId, Guid? selectedId, int loadGen)
    {
        try
        {
            await RefreshFolderTreeAsync().ConfigureAwait(true);
            if (loadGen != _listingLoadGeneration || ListedFolderId != folderId)
                return;
            ScheduleFolderSizeRefresh();
            await HydrateListingValuesAsync(folderId, selectedId, ++_listingHydrateGeneration)
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private List<CloudItemViewModel>? TryBuildSoftReadyItems(Guid folderId)
    {
        var metaKids = _listingMetaStore.FindChildrenByParentRemoteId(folderId)
            .Where(c => !_deletedRemoteIds.Contains(c.RemoteId));
        var rows = CloudInteractiveListing.BuildSoftReadyRows(
            folderId,
            metaKids,
            CloudApiService.InteractiveListingMaxRows);
        // After sync-meta quarantine: CloudRoot Soft Ready had 0 meta kids while Api/map kids exist.
        if (rows.Count == 0)
        {
            _folderTreeCodes.TryGetValue(folderId, out var folderCode);
            rows = CloudInteractiveListing.BuildSoftReadyRowsFromMappings(
                folderId,
                SyncMappings.Select(m => (m.CloudFolderId, m.CloudFolderName ?? "")),
                _knownCloudRootIds,
                CloudApiService.InteractiveListingMaxRows,
                myCloudRootId: _myCloudRootId,
                folderCode: folderCode);
        }

        if (rows.Count == 0)
            return null;

        var fresh = rows
            .Where(r => !_deletedRemoteIds.Contains(r.Id))
            .Select(r =>
            {
                var item = new CloudItemViewModel
                {
                    Id = r.Id,
                    Name = r.Name,
                    IsFolder = r.IsFolder,
                    UpdateTime = r.UpdateTime
                };
                ApplyItemSyncPhase(item);
                // FSC1 Soft Ready Soft Only + FTM1 complete: SyncMapping Soft Ready Soft Only
                // stamps Both so Folders-tree paints Mapped green (not stuck Incomplete gray).
                if (item.IsFolder && IsFolderSynced(item.Id))
                {
                    item.Presence = CloudInteractiveListing.CloudPresenceKind.Both;
                    item.UnderSyncMap = true;
                }
                return item;
            })
            .ToList();
        return fresh.Count == 0 ? null : fresh;
    }

    private bool TryApplySyncMetaSoftReady(Guid folderId, Guid? selectedId, bool reset)
    {
        var fresh = TryBuildSoftReadyItems(folderId);
        if (fresh is not { Count: > 0 })
            fresh = new List<CloudItemViewModel>();
        if (!QuickStoreLocalRoot.IsLocalBrowseId(folderId)
            && UiLocalDbSyncLds1.ShouldScanMappedDiskOnClickPath(storeHasFolder: true))
            fresh = ApplyMappedLocalUnion(folderId, fresh);
        fresh = UnionStoredLeftoverLocalOnly(folderId, fresh);
        if (fresh.Count == 0)
            return false;
        ApplyCheapItemSizes(fresh);
        CoalesceCombinedListingRows(folderId, fresh);
        PaintListingThroughLook(fresh, selectedId, reset: reset);
        return true;
    }

    /// <summary>
    /// Soft Ready catch / timeout: Soft Ready rows ∪ local disk when mapped (CML1).
    /// Returns true when any rows painted.
    /// </summary>
    private bool TryApplyMappedSoftReadyOrLocalUnion(Guid folderId, Guid? selectedId, bool reset)
    {
        var soft = TryBuildSoftReadyItems(folderId) ?? new List<CloudItemViewModel>();
        // Timeout/Soft Ready must keep listing-cache Cloud Guids so Cloud look is not
        // overwritten by disk-only LocalOnly rows (AT-FTD2-4).
        if (soft.Count == 0)
            soft = BuildListingCacheItems(folderId);
        var fresh = ApplyMappedLocalUnion(folderId, soft);
        AppendUnmappedLocalRootRows(folderId, fresh);
        if (fresh.Count == 0)
            return false;
        ApplyCheapItemSizes(fresh);
        PaintListingThroughLook(fresh, selectedId, reset: reset);
        return true;
    }

    /// <summary>
    /// FTD2: recover Cloud Guids from listing-cache + Soft Ready when the live listing is
    /// empty or disk-only so Cloud look contents agree with the Folders tree.
    /// </summary>
    private List<CloudItemViewModel> FillMappedCloudInventoryRows(
        Guid folderId,
        List<CloudItemViewModel> cloudRows)
    {
        cloudRows ??= new List<CloudItemViewModel>();
        cloudRows = CloudInteractiveListing.FillMissingCloudInventoryRows(
            cloudRows,
            BuildListingCacheItems(folderId),
            r => r.Name,
            r => r.IsFolder);
        var soft = TryBuildSoftReadyItems(folderId);
        if (soft is { Count: > 0 })
        {
            cloudRows = CloudInteractiveListing.FillMissingCloudInventoryRows(
                cloudRows,
                soft,
                r => r.Name,
                r => r.IsFolder);
        }

        return cloudRows;
    }

    private List<CloudItemViewModel> BuildListingCacheItems(Guid folderId)
    {
        var cached = _listingDiskCache.TryLoad(folderId);
        if (cached.Count == 0)
            return new List<CloudItemViewModel>();
        return cached
            .Where(c => !_deletedRemoteIds.Contains(c.Id))
            .Select(c =>
            {
                var item = new CloudItemViewModel
                {
                    Id = c.Id,
                    Name = c.Name,
                    IsFolder = c.IsFolder,
                    MimeType = c.MimeType,
                    UpdateTime = c.UpdateTimeUtc
                };
                if (FolderTreeStoredChrome.TryParsePresence(c.Presence, out var storedPresence))
                    item.Presence = storedPresence;
                if (CloudInteractiveListing.IsProvisionalLocalId(c.Id)
                    || item.Presence == CloudInteractiveListing.CloudPresenceKind.LocalOnly)
                {
                    item.IsLocalProvisional = CloudInteractiveListing.IsProvisionalLocalId(c.Id);
                    if (item.Presence == CloudInteractiveListing.CloudPresenceKind.Unknown)
                        item.Presence = CloudInteractiveListing.CloudPresenceKind.LocalOnly;
                }
                if (!string.IsNullOrWhiteSpace(c.Status))
                    item.SyncPhase = c.Status;
                else
                    ApplyItemSyncPhase(item);
                return item;
            })
            .OrderByDescending(x => x.IsFolder)
            .ThenByDescending(x => x.UpdateTime)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool TryPaintListingFromDisk(Guid folderId, Guid? selectedId, bool reset)
    {
        if (CloudVirtualNodes.IsVirtual(folderId)) return false;
        if (!_listingDiskCache.HasSavedListing(folderId))
            return false;
        var cached = _listingDiskCache.TryLoad(folderId);
        if (!PreferOnlineUiCache.ShouldPaintCacheBeforeOnline(cached.Count > 0))
            return false;

        var fresh = BuildListingCacheItems(folderId);
        // LDS1: store-first paint does not walk mapped disk on the click path.
        if (!QuickStoreLocalRoot.IsLocalBrowseId(folderId)
            && UiLocalDbSyncLds1.ShouldScanMappedDiskOnClickPath(storeHasFolder: true))
            fresh = ApplyMappedLocalUnion(folderId, fresh);
        fresh = UnionStoredLeftoverLocalOnly(folderId, fresh);
        AppendUnmappedLocalRootRows(folderId, fresh);
        // Known-empty listing-cache is a store hit (AT-LDS1-2).
        ApplyCheapItemSizes(fresh);
        PaintListingThroughLook(fresh, selectedId, reset: reset);
        return true;
    }

    private void PersistListingDiskAsap(Guid folderId, IReadOnlyList<CloudItemViewModel> fresh)
    {
        if (CloudVirtualNodes.IsVirtual(folderId)) return;
        _listingDiskCache.SaveAsap(
            folderId,
            fresh
                .Where(i => FolderTreeExpandCollapseRefreshLocalFxc1.ShouldPersistListingItem(i.IsVirtualEntry))
                .Select(ToCachedListingItem),
            FolderChromeForListedFolder(folderId));
    }

    private CloudListingDiskCache.CachedListingItem ToCachedListingItem(CloudItemViewModel i)
    {
        var meta = i.Id == Guid.Empty ? null : _listingMetaStore.FindByRemoteId(i.Id);
        var hash = meta?.ContentHash;
        var kidsKnown = i.IsFolder && _listingDiskCache.HasSavedListing(i.Id);
        _folderTreeContentKind.TryGetValue(i.Id, out var kind);
        return new CloudListingDiskCache.CachedListingItem(
            i.Id,
            i.Name,
            i.IsFolder,
            i.MimeType,
            i.UpdateTime.Kind == DateTimeKind.Utc ? i.UpdateTime : i.UpdateTime.ToUniversalTime(),
            Presence: i.Presence == CloudInteractiveListing.CloudPresenceKind.Unknown
                ? null
                : FolderTreeStoredChrome.FormatPresence(i.Presence),
            KidsKnown: i.IsFolder ? kidsKnown : null,
            Status: string.IsNullOrWhiteSpace(i.SyncPhase) ? meta?.SyncPhase : i.SyncPhase,
            ContentHash: hash,
            ContentKind: _folderTreeContentKind.ContainsKey(i.Id)
                ? FolderTreeStoredChrome.FormatContentKind(kind)
                : null);
    }

    private CloudListingDiskCache.FolderChrome FolderChromeForListedFolder(Guid folderId)
    {
        _folderTreePresence.TryGetValue(folderId, out var presence);
        _folderTreeContentKind.TryGetValue(folderId, out var kind);
        var meta = _listingMetaStore.FindByRemoteId(folderId);
        return new CloudListingDiskCache.FolderChrome(
            Presence: presence == CloudInteractiveListing.CloudPresenceKind.Unknown
                ? null
                : FolderTreeStoredChrome.FormatPresence(presence),
            KidsKnown: true,
            Status: meta?.SyncPhase,
            ContentHash: meta?.ContentHash,
            ContentKind: _folderTreeContentKind.ContainsKey(folderId)
                ? FolderTreeStoredChrome.FormatContentKind(kind)
                : null);
    }

    /// <summary>
    /// CML1: when listed folder is under a mapping, union Api/Soft Ready kids with local disk
    /// children (match by leaf name). Unmapped → unchanged (E8). Missing LocalPath soft-fails.
    /// </summary>
    private List<CloudItemViewModel> ApplyMappedLocalUnion(
        Guid folderId,
        List<CloudItemViewModel> cloudRows)
    {
        if (CloudVirtualNodes.IsVirtual(folderId))
            return cloudRows;

        var breadcrumb = BreadcrumbPath.ToList();
        var mappings = SyncMappings.ToList();
        CloudSyncMapping? rootMapping;
        string localDirectory;
        if (!CloudMappingMirrorPaths.TryGetSyncedMirror(
                folderId, breadcrumb, mappings, out rootMapping, out localDirectory))
        {
            // MLC1: tree-stamped mirror when breadcrumb lacks map ancestry (deep expand / provisional).
            if (TryGetFolderTreeLocalDirectory(folderId, out var cachedDir)
                && !string.IsNullOrWhiteSpace(cachedDir)
                && (IsFolderTreeParentUnderMap(folderId)
                    || CloudInteractiveListing.IsProvisionalLocalId(folderId)
                    || IsFolderSynced(folderId)))
            {
                localDirectory = cachedDir;
                rootMapping = mappings.FirstOrDefault(
                    m => m.CloudFolderId == folderId && !string.IsNullOrWhiteSpace(m.LocalPath));
                if (rootMapping == null)
                {
                    rootMapping = mappings.FirstOrDefault(m =>
                        !string.IsNullOrWhiteSpace(m.LocalPath)
                        && localDirectory.StartsWith(
                            m.LocalPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase));
                }

                rootMapping ??= mappings.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.LocalPath));
                if (rootMapping == null)
                {
                    foreach (var row in cloudRows)
                    {
                        row.Presence = CloudInteractiveListing.CloudPresenceKind.Unknown;
                        row.UnderSyncMap = false;
                        row.IsLocalProvisional = false;
                    }

                    return cloudRows;
                }
            }
            else
            {
                // Clear presence when not under a map (E8 / unmapped).
                foreach (var row in cloudRows)
                {
                    row.Presence = CloudInteractiveListing.CloudPresenceKind.Unknown;
                    row.UnderSyncMap = false;
                    row.IsLocalProvisional = false;
                }

                return cloudRows;
            }
        }

        var localKids = CloudInteractiveListing.TryListLocalChildren(localDirectory);
        cloudRows = FillMappedCloudInventoryRows(folderId, cloudRows);
        if (localKids.Count == 0 && cloudRows.Count == 0)
            return cloudRows;

        // Prefer tree-stamped map-relative prefix for deep / provisional parents (breadcrumb may lag).
        var mapRelPrefix = BuildFolderTreeMapRelPrefix(folderId);
        if (string.IsNullOrEmpty(mapRelPrefix))
            mapRelPrefix = BuildRelativePathUnderMap(folderId, breadcrumb, rootMapping);
        var matches = CloudInteractiveListing.MergeMappedLocalUnion(
            cloudRows,
            nameOf: r => r.Name,
            isFolderOf: r => r.IsFolder,
            localKids);

        var result = new List<CloudItemViewModel>(matches.Count);
        foreach (var m in matches)
        {
            if (m.Presence == CloudInteractiveListing.CloudPresenceKind.LocalOnly
                && m.Local is { } local)
            {
                var rel = string.IsNullOrEmpty(mapRelPrefix)
                    ? local.LeafName
                    : mapRelPrefix + "/" + local.LeafName;
                var id = CloudInteractiveListing.ProvisionalLocalId(rel);
                result.Add(new CloudItemViewModel
                {
                    Id = id,
                    Name = local.LeafName,
                    IsFolder = local.IsFolder,
                    UpdateTime = local.LastWriteUtc,
                    Presence = CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                    UnderSyncMap = true,
                    IsLocalProvisional = true,
                    LocalRelativePath = rel,
                    SyncPhase = CloudItemSyncStatus.PhasePendingMeta
                });
                continue;
            }

            if (m.CloudRow is not { } cloud)
                continue;

            cloud.Presence = m.Presence;
            cloud.UnderSyncMap = true;
            cloud.IsLocalProvisional = false;
            if (m.Local is { } disk)
                cloud.UpdateTime = disk.LastWriteUtc;
            if (m.Presence == CloudInteractiveListing.CloudPresenceKind.Both
                && string.IsNullOrEmpty(cloud.SyncPhase))
                cloud.SyncPhase = CloudItemSyncStatus.PhaseSynced;
            if (m.Presence == CloudInteractiveListing.CloudPresenceKind.CloudOnly
                && string.IsNullOrEmpty(cloud.SyncPhase))
                cloud.SyncPhase = CloudItemSyncStatus.PhasePendingMeta;
            result.Add(cloud);
        }

        // UAM1/CTV1: feed contents presence + LocalOnly file-debt into Folders-tree caches.
        StampFolderTreePresenceFromListingItems(result, folderId);
        return result;
    }

    private static string BuildRelativePathUnderMap(
        Guid folderId,
        IReadOnlyList<CloudBreadcrumbEntry> breadcrumb,
        CloudSyncMapping rootMapping)
    {
        var folderIndex = -1;
        var mapIndex = -1;
        for (var i = 0; i < breadcrumb.Count; i++)
        {
            if (breadcrumb[i].Id == folderId) folderIndex = i;
            if (breadcrumb[i].Id == rootMapping.CloudFolderId) mapIndex = i;
        }

        if (folderIndex < 0 || mapIndex < 0 || folderIndex < mapIndex)
            return "";

        var segments = new List<string>();
        for (var j = mapIndex + 1; j <= folderIndex; j++)
            segments.Add(breadcrumb[j].Name);
        return string.Join("/", segments).Trim('/');
    }

    /// <summary>
    /// Best-effort IncludeValues re-list after values-light paint. Soft-fails on timeout so Ready
    /// listing is never blanked; updates names/mime when the values page arrives in time.
    /// Uses the same smaller Take as interactive listing so hydrate cannot re-contend past UI timeout.
    /// </summary>
    private async Task HydrateListingValuesAsync(Guid folderId, Guid? selectedId, int generation)
    {
        // CML1 provisional + QSL1 local-only browse: no Api Values page.
        if (CloudInteractiveListing.IsProvisionalLocalId(folderId)
            || QuickStoreLocalRoot.ShouldSkipApiListing(folderId))
            return;
        try
        {
            var list = await _api.GetEntitiesAsync(
                new[] { folderId },
                includeValues: true,
                maxPages: CloudApiService.InteractiveListingMaxPages,
                pageSize: CloudApiService.InteractiveListingPageSize);
            if (generation != _listingHydrateGeneration || ListedFolderId != folderId)
                return;

            var syncedIds = new HashSet<Guid>(SyncMappings.Select(m => m.CloudFolderId));
            // Keep sync-meta leaf when IncludeValues still lacks Name (empty-folder / folder-guid class).
            // Tombstones: hydrate must not MergeListing-resurrect ids DeleteAsync already removed.
            var fresh = (list ?? new List<GetEntitiesResult>())
                .Where(e => !_deletedRemoteIds.Contains(e.Id))
                .Select(e => ToListItem(e, syncedIds, ResolveListingMetaName))
                .OrderByDescending(x => x.IsFolder)
                .ThenByDescending(x => x.UpdateTime)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            // Never blank Soft Ready / values-light Ready when values page returns [] (1.0.117 wipe).
            if (CloudInteractiveListing.ShouldKeepListingOverEmptyHydrate(Items.Count, fresh.Count))
                return;
            // CML1: keep local-only rows across hydrate (Api-only fresh would wipe them).
            fresh = ApplyMappedLocalUnion(folderId, fresh);
            // QSL1: re-inject unmapped Notes roots (Api hydrate would otherwise drop them).
            AppendUnmappedLocalRootRows(folderId, fresh);
            ApplyCheapItemSizes(fresh);
            PaintListingThroughLook(fresh, selectedId, reset: false);
            // Values-light tree cache never re-fetches IncludeValues — push hydrate Names into it.
            ApplyHydratedNamesToFolderTree(fresh);
        }
        catch (Exception ex) when (ApiExceptionHelper.IsExpectedConnectivityFailure(ex))
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private CloudItemViewModel ToListItem(
        GetEntitiesResult e,
        HashSet<Guid> syncedIds,
        Func<Guid, string?>? syncMetaLeafNameByRemoteId = null)
    {
        var isFolder = CloudEntityClassify.IsFolder(e.TypeEntityId, e.Code);
        var item = new CloudItemViewModel
        {
            Id = e.Id,
            Name = CloudInteractiveListing.ResolveRowName(e, syncMetaLeafNameByRemoteId),
            IsFolder = isFolder,
            MimeType = isFolder ? null : CloudApiService.GetMimeType(e),
            UpdateTime = e.UpdateTime
        };
        ApplyItemSyncPhase(item);
        // Mapped roots without a SyncPhase row still count as Synced (legacy folder ✓).
        if (string.IsNullOrEmpty(item.SyncPhase) && isFolder && syncedIds.Contains(e.Id))
            item.SyncPhase = CloudItemSyncStatus.PhaseSynced;
        return item;
    }

    /// <summary>
    /// AT-CE2: Size from mapped local FileInfo only — never N+1 content-length probes.
    /// </summary>
    private void ApplyCheapItemSizes(List<CloudItemViewModel> items)
    {
        var breadcrumb = BreadcrumbPath.ToList();
        var mappings = SyncMappings.ToList();
        foreach (var item in items)
        {
            if (item.IsFolder || item.IsVirtualEntry)
            {
                item.SizeBytes = null;
                continue;
            }

            var local = CloudMappingMirrorPaths.GetLocalPathForCloudItem(item, breadcrumb, mappings);
            item.SizeBytes = CloudItemSizeCue.TryReadLocalFileLength(local, isFolder: false);
        }
    }

    /// <summary>
    /// LCO2: cache full union listing, paint Items through the active look filter.
    /// Soft-clears selection when the selected id is filtered out.
    /// </summary>
    private void PaintListingThroughLook(
        List<CloudItemViewModel> fullUnion,
        Guid? selectedId,
        bool reset)
    {
        StampListingPresenceForLook(fullUnion);
        _lookSourceListing = fullUnion;
        var projected = CloudLookFilter.ProjectItems(fullUnion, FolderLookMode, LookPresenceOf);
        var keepSelected = selectedId is { } sid && projected.Any(i => i.Id == sid)
            ? selectedId
            : null;
        if (keepSelected is null && SelectedItem is not null
            && selectedId is { } want
            && SelectedItem.Id == want)
        {
            SelectedItem = null;
        }

        MergeListing(projected, keepSelected, reset: reset);
    }

    /// <summary>
    /// Update <see cref="Items"/> in place so ListBox does not flash empty and selection stays on the same row.
    /// Dedupe fresh by Id first — duplicate Soft Ready RemoteIds otherwise Insert past Count
    /// (ArgumentOutOfRangeException, tip 1.1.26 Notes map collapse).
    /// </summary>
    private void MergeListing(List<CloudItemViewModel> fresh, Guid? selectedId, bool reset)
    {
        fresh = CloudInteractiveListing.DedupeByIdKeepOrder(fresh, x => x.Id);

        if (reset)
            Items.Clear();

        var freshIds = new HashSet<Guid>(fresh.Select(f => f.Id));
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!freshIds.Contains(Items[i].Id))
                Items.RemoveAt(i);
        }

        for (var target = 0; target < fresh.Count; target++)
        {
            var want = fresh[target];
            var currentIndex = -1;
            for (var i = 0; i < Items.Count; i++)
            {
                if (Items[i].Id == want.Id)
                {
                    currentIndex = i;
                    break;
                }
            }

            if (currentIndex < 0)
            {
                Items.Insert(target, want);
                continue;
            }

            var existing = Items[currentIndex];
            existing.Name = want.Name;
            existing.IsFolder = want.IsFolder;
            existing.SyncPhase = want.SyncPhase;
            existing.IsSynced = want.IsSynced;
            existing.MimeType = want.MimeType;
            existing.SizeBytes = want.SizeBytes;
            existing.UpdateTime = want.UpdateTime;
            existing.IsVirtualEntry = want.IsVirtualEntry;
            existing.IsShareRoot = want.IsShareRoot;
            existing.CanWriteShare = want.CanWriteShare;
            existing.SubtitleOverride = want.SubtitleOverride;
            existing.TypeGlyphOverride = want.TypeGlyphOverride;
            existing.Presence = want.Presence;
            existing.UnderSyncMap = want.UnderSyncMap;
            existing.IsLocalProvisional = want.IsLocalProvisional;
            existing.LocalRelativePath = want.LocalRelativePath;
            if (currentIndex != target)
            {
                Items.RemoveAt(currentIndex);
                Items.Insert(target, existing);
            }
        }

        if (selectedId.HasValue)
        {
            var sel = Items.FirstOrDefault(i => i.Id == selectedId.Value);
            if (!ReferenceEquals(SelectedItem, sel))
                SelectedItem = sel;
        }

        // AT-LDS1-2: CloudView ListBox stays hidden while IsEmpty is true.
        NotifyListingChrome();
    }

    private void ReportCaughtException(Exception ex, bool asNetworkFailure = false)
    {
        if (CloudFolderSynchronizer.IsAuthFailure(ex))
        {
            ClearNetworkBanner();
            _lastError = null;
            OnPropertyChanged(nameof(HasErrorDetails));
            StatusText = "Please log in.";
            _onAuthRequired?.Invoke();
            return;
        }

        if (asNetworkFailure)
        {
            SetNetworkBanner();
            return;
        }

        ClearNetworkBanner();
        _lastError = ex;
        OnPropertyChanged(nameof(HasErrorDetails));
        // AT-CFD-5: permission refuse must be visible — never a silent no-op.
        StatusText = ApiExceptionHelper.IndicatesForbiddenHttp(ex)
            ? "You don't have permission. See details."
            : "Something went wrong. See details.";
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Force acquire / progressive download statuses must win over the network banner
    /// so lock-wait and Force download… stay visible to UIA and the user.
    /// </summary>
    internal static bool IsForceProgressStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return false;
        return status.StartsWith("Waiting for sync lock", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Timed out waiting for sync lock", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Force download", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Force upload", StringComparison.OrdinalIgnoreCase)
               || status.StartsWith("Cancelling", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Listing Ready/Loading must not wipe Force progress or LFB1 pipeline/AutoPush busy status
    /// (tester FAIL 1.2.94 — live mapped Sync never stayed on Syncing {root} · local).
    /// </summary>
    internal static bool ShouldKeepMappedSyncStatus(string? status) =>
        IsForceProgressStatus(status)
        || CloudBigFolderOpControl.IsCancellableBusyStatus(status);

    /// <summary>
    /// BF1 / BF1-R user Cancel: abort in-flight Delete/Add mutation CTS + exclusive Sync/Force;
    /// local files stay (no empty-inventory wipe).
    /// </summary>
    private async Task CancelCloudOpAsync()
    {
        StatusText = CloudBigFolderOpControl.CancellingStatus;
        try
        {
            try { _userMutationCts?.Cancel(); }
            catch (ObjectDisposedException) { /* raced dispose */ }
            await _mappedSync.CancelUserCloudOpAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        // Do not call prune / ForcePull — Cancel must leave partial local tree intact (AT-BF1-2).
        if (CloudBigFolderOpControl.IsCancellableBusyStatus(_statusText)
            || string.Equals(_statusText, CloudBigFolderOpControl.CancellingStatus, StringComparison.OrdinalIgnoreCase))
            StatusText = CloudBigFolderOpControl.CancelledStatus;
    }

    /// <summary>
    /// BF1 Retry after Cancel/fail — RequestFullSync; Soft Ready EIN + NFR-SYNC-1 keep local success.
    /// </summary>
    private void RetryCloudOp()
    {
        StatusText = "Syncing…";
        _ = _mappedSync.RequestFullSyncAsync();
    }

    /// <summary>Network strip visible only when flagged and Force progress is not owning status.</summary>
    internal static bool ComputeShowNetworkBanner(bool networkBannerFlag, string? statusText) =>
        networkBannerFlag && !IsForceProgressStatus(statusText);

    /// <summary>Quiet Ready / blank / Notes-ready — CSB3/NER1 collapses status and never paints Ready.</summary>
    internal static bool IsQuietReadyStatus(string? statusText) =>
        NotesQuietReadyStatus.IsQuiet(statusText);

    /// <summary>
    /// CSB3/STP1 shell status slot: busy/honest statuses paint; quiet Ready collapses (CSB3).
    /// Yields to network banner unless Force progress must stay painted.
    /// </summary>
    internal static bool ComputeShowStatusBanner(string? statusText, bool networkBannerFlag)
    {
        if (IsQuietReadyStatus(statusText))
            return false;
        if (IsForceProgressStatus(statusText))
            return true;
        return !networkBannerFlag;
    }
}

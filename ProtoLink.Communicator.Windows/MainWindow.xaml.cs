using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Logging;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Utilities;
using ProtoLink.Communicator.Windows.ViewModels;
using ProtoLink.Communicator.Windows.Views;

namespace ProtoLink.Communicator.Windows;

public partial class MainWindow : Window
{
    private readonly IAuthService _authService;
    private readonly ITokenService _tokenService;
    private readonly ISettingsService _settingsService;
    private readonly ILogger<MainWindow> _logger;
    private HttpClient _httpClient;
    private readonly NotesViewModel _notesViewModel;
    private readonly Views.NotesView _notesView;
    private CloudViewModel _cloudViewModel = null!;
    private MessengerViewModel? _messengerViewModel;
    /// <summary>Cloud UI browse (Interactive lane) — Photos/folder list must not wait on sync.</summary>
    private readonly HttpClient _cloudUiHttpClient;
    /// <summary>Mapped sync + Notes share API (Sync lane / throttled GetEntities).</summary>
    private readonly HttpClient _cloudHttpClient;
    private readonly SyncMappingStore _syncStore;
    private readonly SignalRService _realtime = new();
    private readonly object _unauthorizedLock = new();
    private bool _logoutUiQueued;
    private System.Windows.Controls.Panel? _tabToolbarPanel;
    private DockPanel? _shellTabStatusSlot;
    private TextBlock? _shellTabStatusText;
    private System.Windows.Controls.Button? _shellTabStatusCancel;
    private System.Windows.Controls.Button? _shellTabStatusRetry;
    private System.Windows.Controls.Button? _shellTabStatusDetails;
    private PropertyChangedEventHandler? _cloudStatusChangedHandler;
    private PropertyChangedEventHandler? _messengerStatusChangedHandler;
    private bool _developerToolsOpen;
    private bool _authTabRedirecting;
    private int _previousMainTabIndex;
    private int _realtimeRefreshBusy;
    private int _realtimeRefreshPending;
    private string? _pendingLoginRequiredBanner;
    private string? _pendingLoginRequiredTitle;

    public MainWindow()
    {
        InitializeComponent();
        Title = $"ProtoLink Communicator {AppVersionInfo.Current}";
        DeveloperToolsHost.CloseRequested += () => SetDeveloperToolsVisible(false);
        _logger = App.LoggerFactory.CreateLogger<MainWindow>();
        _tokenService = new TokenService(App.LoggerFactory.CreateLogger<TokenService>());
        _settingsService = new SettingsService(App.LoggerFactory.CreateLogger<SettingsService>());
        var settings = _settingsService.LoadSettings();
        _httpClient = new HttpClient(new GetEntitiesThrottlingHandler(GetEntitiesThrottlingHandler.Lane.Interactive)
        {
            InnerHandler = WrapWithDevToolsLogging(new HttpClientHandler())
        }) { BaseAddress = new Uri(settings.ApiBaseAddress) };
        _authService = new AuthService(_httpClient, _tokenService, App.LoggerFactory.CreateLogger<AuthService>());
        _realtime.RefreshRequested += OnRealtimeRefreshRequested;
        MessengerToastNotifier.EnsureRegistered();
        MessengerToastNotifier.OpenConversationRequested += OnMessengerToastOpenConversation;
        // Cold start: signed-in → Messenger main tab; unsigned → Notes (#messenger-startup-priority).
        MainTabControl.SelectedIndex = AuthShellGate.ResolveInitialTab(_authService.IsAuthenticated);
        _previousMainTabIndex = MainTabControl.SelectedIndex;
        ShowMessengerContent();
        UpdateAuthGate();
        _syncStore = new SyncMappingStore(App.LoggerFactory.CreateLogger<SyncMappingStore>());
        var cloudUiHandler = CreateAuthHandler();
        cloudUiHandler.InnerHandler = new GetEntitiesThrottlingHandler(GetEntitiesThrottlingHandler.Lane.Interactive)
        {
            InnerHandler = WrapWithDevToolsLogging(new HttpClientHandler())
        };
        // Interactive listing uses values-light + InteractiveListingPageSize; 90s gives cold-start
        // headroom without waiting forever on a blackholed GetEntities (default HttpClient is 100s).
        _cloudUiHttpClient = new HttpClient(cloudUiHandler)
        {
            BaseAddress = new Uri(settings.ApiBaseAddress),
            Timeout = TimeSpan.FromSeconds(90)
        };
        var cloudSyncHandler = CreateAuthHandler();
        cloudSyncHandler.InnerHandler = new GetEntitiesThrottlingHandler(GetEntitiesThrottlingHandler.Lane.Sync)
        {
            InnerHandler = WrapWithDevToolsLogging(new HttpClientHandler())
        };
        // Explicit timeout (default 100s) so a blackholed GetEntities/getFile cannot hang
        // exclusive sync forever; coordinator still distinguishes preempt cancel via CTS.
        _cloudHttpClient = new HttpClient(cloudSyncHandler)
        {
            BaseAddress = new Uri(settings.ApiBaseAddress),
            Timeout = TimeSpan.FromSeconds(100)
        };
        var noteRemoteIdResolver = new ProtoLink.Communicator.Windows.Services.Notes.NoteRemoteIdResolver(_syncStore);
        var notesShareApi = new CloudApiService(_cloudHttpClient);
        _notesViewModel = new NotesViewModel(
            _settingsService,
            noteRemoteIdResolver,
            _syncStore,
            notesShareApi,
            () => _authService.CurrentToken?.UserId,
            () => _cloudViewModel == null || !_cloudViewModel.ShowNetworkBanner);
        RebuildQuickStoreTab();
        _notesView = new Views.NotesView { DataContext = _notesViewModel };
        _notesViewModel.EmbeddedInQuickStore = true;
        _notesViewModel.ContentSaved += _ => _cloudViewModel.RequestLocalPushAfterNoteSave();
        // QSL1: NotesRootPaths changes from Quick store Add → keep Notes pane roots in sync.
        _cloudViewModel.LocalOnlyRootsChanged += () => _notesViewModel.ReloadFromSettings();
        // QS1: Map/Add-local lives on Quick store chrome — no Notes→Cloud tab hop.
        FindQuickStoreCloudView()?.AttachQuickStoreNotesView(_notesView);
        _ = EnsureRealtimeConnectedAsync();
    }

    private AuthHandler CreateAuthHandler()
        => new AuthHandler(
            _tokenService,
            App.LoggerFactory.CreateLogger<AuthHandler>(),
            OnApiUnauthorized,
            () => _authService.RefreshTokenOutcomeAsync());

    private static DevToolsLoggingHandler WrapWithDevToolsLogging(HttpClientHandler inner)
        => new DevToolsLoggingHandler(inner);

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.F12)
            return;
        e.Handled = true;
        SetDeveloperToolsVisible(!_developerToolsOpen);
    }

    private void OnMessengerToastOpenConversation(Guid conversationId, bool isGroup)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!_authService.IsAuthenticated) return;
            MainTabControl.SelectedIndex = AuthShellGate.SignedInDefaultTabIndex;
            if (_messengerViewModel == null)
                ShowMessengerContent();
            _messengerViewModel?.TryOpenConversation(conversationId, isGroup);
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        });
    }

    private void Window_Activated(object sender, EventArgs e)
    {
        if (_messengerViewModel != null && WindowState != WindowState.Minimized)
            _messengerViewModel.IsAppForeground = true;
        // AT-N12: restore Notes airspace Popups that still have desired-open state.
        _notesView.ResumeAirspacePopupsForForeground();
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (_messengerViewModel != null)
            _messengerViewModel.IsAppForeground = false;
        // AT-N12 / E5b: close Popup HWNDs so Folder files / format bar / Share sheet
        // do not stay desktop-topmost over other apps.
        _notesView.SuspendAirspacePopupsForBackground();
        // NBS1 AT-NBS-3: Alt-Tab / OS leave while Notes has unsaved/pending work → flush.
        _ = _notesView.FlushUnsavedWorkAsync();
    }

    private void Window_StateChanged(object sender, EventArgs e)
    {
        // Minimize often keeps Activated=true until focus moves — treat Minimized / Win32 iconic
        // as background so AT-UN-4 toast gate sees !IsAppForeground while in the taskbar.
        if (_messengerViewModel == null) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            _messengerViewModel.IsAppForeground = MessengerAppForeground.IsForegroundHwnd(hwnd);
        else if (WindowState == WindowState.Minimized)
            _messengerViewModel.IsAppForeground = false;
        else if (IsActive)
            _messengerViewModel.IsAppForeground = true;
        // Soft re-bind only when the hub already dropped — never Disconnect a live socket on minimize
        // (ConnectAsync tears down first; that was a SIGNALR_LIVE_NO_HANDLER risk).
        if (!_realtime.IsConnected)
            _ = EnsureRealtimeConnectedAsync();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        CommunicatorCleanExit.BeginShutdown();
        try
        {
            _cloudViewModel?.StopAutoSync();
            _notesView?.ShutdownForAppExit();
            FindQuickStoreCloudView()?.ShutdownForAppExit();

            _messengerViewModel?.SyncBackgroundUnreadWatch(false);
            MessengerToastNotifier.Unregister();

            // Bounded wait — fire-and-forget DisconnectAsync can leave the process pumping.
            try
            {
                if (!_realtime.DisconnectAsync().Wait(CommunicatorCleanExit.RealtimeDisconnectTimeout))
                    _logger.LogWarning("SignalR disconnect timed out during exit");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SignalR disconnect failed during exit");
            }

            TaskbarUnreadBadge.Apply(this, 0);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Shutdown cleanup failed");
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        if (!CommunicatorCleanExit.MustForceApplicationShutdownAfterMainClosed)
            return;
        // OnLastWindowClose can miss modeless ErrorDetailDialog / toast-activated leftovers → zombie.
        CommunicatorCleanExit.CloseLeftoverWindowsAndShutdown();
    }

    private void SetDeveloperToolsVisible(bool visible)
    {
        _developerToolsOpen = visible;
        if (visible)
        {
            RootLayout.RowDefinitions[1].Height = new GridLength(5);
            RootLayout.RowDefinitions[2].Height = new GridLength(220);
            RootLayout.RowDefinitions[2].MinHeight = 80;
            DevToolsSplitter.Visibility = Visibility.Visible;
            DeveloperToolsHost.Visibility = Visibility.Visible;
            DevToolsStore.AppendConsole("Developer tools (F12). Console: ILogger output. Network: HttpClient requests.");
        }
        else
        {
            RootLayout.RowDefinitions[1].Height = new GridLength(0);
            RootLayout.RowDefinitions[2].Height = new GridLength(0);
            RootLayout.RowDefinitions[2].MinHeight = 0;
            DevToolsSplitter.Visibility = Visibility.Collapsed;
            DeveloperToolsHost.Visibility = Visibility.Collapsed;
        }
    }

    private void OnApiUnauthorized()
    {
        // Defense in depth: never ClearToken during exit (zombie/hang races wiped sessions
        // and made Messenger/Cloud → Settings look like a nav bug).
        if (!AuthSessionDurability.ShouldClearSessionOnUnauthorized(
                CommunicatorCleanExit.IsShuttingDown, TokenRefreshOutcome.Rejected))
        {
            _logger.LogWarning(
                "Skipping session clear during shutdown — preserving {Token}",
                AuthSessionDurability.TokenFileName);
            return;
        }

        _authService.Logout();
        lock (_unauthorizedLock)
        {
            if (_logoutUiQueued)
                return;
            _logoutUiQueued = true;
        }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                CloseSettingsPanel();
                RebuildQuickStoreTab();
                UpdateAuthGate();
                if (_tabToolbarPanel != null)
                    UpdateTabToolbar(_tabToolbarPanel);
            }
            finally
            {
                lock (_unauthorizedLock) { _logoutUiQueued = false; }
            }
        }));
    }

    private void RebuildQuickStoreTab()
    {
        QuickStoreTabContent.Children.Clear();
        DetachCloudStatusListener();
        _cloudViewModel?.StopAutoSync();
        _cloudViewModel = new CloudViewModel(
            _authService,
            _cloudUiHttpClient,
            _syncStore,
            _settingsService,
            ex =>
            {
                // Auto-sync / mapped sync: connectivity refuse is expected offline — status already set; no modal spam.
                if (ApiExceptionHelper.IsExpectedConnectivityFailure(ex))
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                    return;
                }

                Dispatcher.InvokeAsync(() =>
                    ProtoLink.Communicator.Windows.Dialogs.ErrorDetailDialog.Show("Sync error", ex));
            },
            () => OpenSettingsForLogin(),
            () =>
            {
                _notesViewModel?.RefreshTree();
                _notesViewModel?.RefreshRemoteLinkState();
            },
            syncHttpClient: _cloudHttpClient);
        AttachCloudStatusListener();
        var cloudView = new Views.CloudView { DataContext = _cloudViewModel };
        QuickStoreTabContent.Children.Add(cloudView);
        if (_notesView != null)
            cloudView.AttachQuickStoreNotesView(_notesView);
        // Messenger is the signed-in default tab; Quick store CloudView may never Load.
        _cloudViewModel.EnsureMappedSyncStarted();
        RefreshShellTabStatus();
    }

    private Views.CloudView? FindQuickStoreCloudView()
    {
        foreach (var child in QuickStoreTabContent.Children)
        {
            if (child is Views.CloudView cloud)
                return cloud;
        }

        return null;
    }

    private void OpenSettingsForLogin(string? loginRequiredBanner = null, string? loginRequiredTitle = null)
    {
        if (_authService.IsAuthenticated)
            return;

        _pendingLoginRequiredBanner = loginRequiredBanner
            ?? AuthShellGate.LoginRequiredMessageForTab(AuthShellGate.MessengerTabIndex);
        _pendingLoginRequiredTitle = loginRequiredTitle
            ?? AuthShellGate.LoginRequiredSettingsTitle;
        Settings_Click(this, new RoutedEventArgs());
    }

    private void MainTabControl_Loaded(object sender, RoutedEventArgs e)
    {
        var btn = MainTabControl.Template?.FindName("SettingsButtonInTemplate", MainTabControl) as System.Windows.Controls.Button;
        if (btn != null)
            btn.Click += (s2, e2) => Settings_Click(s2, e2);
        WireShellTabStatusSlot();
        var toolbarPanel = MainTabControl.Template?.FindName("TabToolbarPanel", MainTabControl) as System.Windows.Controls.Panel;
        if (toolbarPanel != null)
        {
            _tabToolbarPanel = toolbarPanel;
            MainTabControl.SelectionChanged += (s2, e2) =>
            {
                if (_authTabRedirecting)
                    return;

                // NBS1 AT-NBS-2: leaving Quick store flushes dirty/pending Notes HTML first.
                if (_previousMainTabIndex == AuthShellGate.QuickStoreTabIndex
                    && MainTabControl.SelectedIndex != AuthShellGate.QuickStoreTabIndex)
                    _ = _notesView.FlushUnsavedWorkAsync();

                // QS1: only Messenger is login-gated at the tab; Quick store local stays unsigned.
                var requestedTab = MainTabControl.SelectedIndex;
                if (AuthShellGate.ShouldOpenSettingsForLogin(
                        _authService.IsAuthenticated, requestedTab))
                {
                    _authTabRedirecting = true;
                    try
                    {
                        MainTabControl.SelectedIndex = AuthShellGate.ResolveTabAfterLoginGate(
                            _authService.IsAuthenticated, requestedTab);
                    }
                    finally
                    {
                        _authTabRedirecting = false;
                    }
                    OpenSettingsForLogin(
                        AuthShellGate.LoginRequiredMessageForTab(requestedTab),
                        AuthShellGate.LoginRequiredSettingsTitle);
                    UpdateTabToolbar(toolbarPanel);
                    RefreshShellTabStatus();
                    _previousMainTabIndex = MainTabControl.SelectedIndex;
                    if (MainTabControl.SelectedIndex == AuthShellGate.QuickStoreTabIndex)
                        _notesView.ActivateNotesTab();
                    return;
                }

                UpdateTabToolbar(toolbarPanel);
                RefreshShellTabStatus();
                if (MainTabControl.SelectedIndex == AuthShellGate.QuickStoreTabIndex)
                    _notesView.ActivateNotesTab();
                _previousMainTabIndex = MainTabControl.SelectedIndex;
            };
            ApplyUnsignedDefaultTabIfNeeded();
            UpdateTabToolbar(toolbarPanel);
            RefreshShellTabStatus();
            if (MainTabControl.SelectedIndex == AuthShellGate.QuickStoreTabIndex)
                _notesView.ActivateNotesTab();
        }
    }

    private void WireShellTabStatusSlot()
    {
        _shellTabStatusSlot = MainTabControl.Template?.FindName("ShellTabStatusSlot", MainTabControl) as DockPanel;
        _shellTabStatusText = MainTabControl.Template?.FindName("ShellTabStatusText", MainTabControl) as TextBlock;
        _shellTabStatusCancel = MainTabControl.Template?.FindName("ShellTabStatusCancel", MainTabControl) as System.Windows.Controls.Button;
        _shellTabStatusRetry = MainTabControl.Template?.FindName("ShellTabStatusRetry", MainTabControl) as System.Windows.Controls.Button;
        _shellTabStatusDetails = MainTabControl.Template?.FindName("ShellTabStatusDetails", MainTabControl) as System.Windows.Controls.Button;

        if (_shellTabStatusCancel != null)
            _shellTabStatusCancel.Click += (_, _) =>
            {
                if (_cloudViewModel?.CancelCloudOpCommand.CanExecute(null) == true)
                    _cloudViewModel.CancelCloudOpCommand.Execute(null);
            };
        if (_shellTabStatusRetry != null)
            _shellTabStatusRetry.Click += (_, _) =>
            {
                if (_cloudViewModel?.RetryCloudOpCommand.CanExecute(null) == true)
                    _cloudViewModel.RetryCloudOpCommand.Execute(null);
            };
        if (_shellTabStatusDetails != null)
            _shellTabStatusDetails.Click += (_, _) =>
            {
                if (_cloudViewModel?.ShowErrorDetailsCommand.CanExecute(null) == true)
                    _cloudViewModel.ShowErrorDetailsCommand.Execute(null);
            };

        AttachCloudStatusListener();
        AttachMessengerStatusListener();
        RefreshShellTabStatus();
    }

    private void AttachCloudStatusListener()
    {
        if (_cloudViewModel == null)
            return;
        _cloudStatusChangedHandler ??= (_, e) =>
        {
            if (e.PropertyName is null
                or nameof(CloudViewModel.StatusText)
                or nameof(CloudViewModel.ShowStatusBanner)
                or nameof(CloudViewModel.ShowNetworkBanner)
                or nameof(CloudViewModel.ShowCancelCloudOp)
                or nameof(CloudViewModel.ShowRetryCloudOp)
                or nameof(CloudViewModel.HasErrorDetails))
                RefreshShellTabStatus();
        };
        _cloudViewModel.PropertyChanged -= _cloudStatusChangedHandler;
        _cloudViewModel.PropertyChanged += _cloudStatusChangedHandler;
    }

    private void DetachCloudStatusListener()
    {
        if (_cloudViewModel != null && _cloudStatusChangedHandler != null)
            _cloudViewModel.PropertyChanged -= _cloudStatusChangedHandler;
    }

    private void AttachMessengerStatusListener()
    {
        if (_messengerViewModel == null)
            return;
        _messengerStatusChangedHandler ??= (_, e) =>
        {
            if (e.PropertyName is null
                or nameof(MessengerViewModel.BottomStatusText)
                or nameof(MessengerViewModel.ShowBottomStatusStrip)
                or nameof(MessengerViewModel.IsChatLoading)
                or nameof(MessengerViewModel.IsContactsLoading)
                or nameof(MessengerViewModel.StatusText))
                RefreshShellTabStatus();
        };
        _messengerViewModel.PropertyChanged -= _messengerStatusChangedHandler;
        _messengerViewModel.PropertyChanged += _messengerStatusChangedHandler;
    }

    private void DetachMessengerStatusListener()
    {
        if (_messengerViewModel != null && _messengerStatusChangedHandler != null)
            _messengerViewModel.PropertyChanged -= _messengerStatusChangedHandler;
    }

    private void RefreshShellTabStatus()
    {
        if (_shellTabStatusSlot == null || _shellTabStatusText == null)
            return;

        var display = ShellTabStatusPanel.ResolveDisplayText(
            MainTabControl.SelectedIndex,
            _messengerViewModel?.BottomStatusText,
            _cloudViewModel?.StatusText,
            _cloudViewModel?.ShowNetworkBanner == true,
            _cloudViewModel?.ShowStatusBanner == true);

        var show = ShellTabStatusPanel.ShowStatusText(display);
        _shellTabStatusSlot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _shellTabStatusText.Text = display ?? string.Empty;

        var cloudTab = MainTabControl.SelectedIndex == AuthShellGate.QuickStoreTabIndex;
        var showCancel = cloudTab && _cloudViewModel?.ShowCancelCloudOp == true && show
            && display != ShellTabStatusPanel.NetworkStatusText;
        var showRetry = cloudTab && _cloudViewModel?.ShowRetryCloudOp == true && show
            && display != ShellTabStatusPanel.NetworkStatusText;
        var showDetails = cloudTab && _cloudViewModel?.HasErrorDetails == true && show
            && display != ShellTabStatusPanel.NetworkStatusText;

        if (_shellTabStatusCancel != null)
            _shellTabStatusCancel.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;
        if (_shellTabStatusRetry != null)
            _shellTabStatusRetry.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
        if (_shellTabStatusDetails != null)
            _shellTabStatusDetails.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTabToolbar(System.Windows.Controls.Panel toolbarPanel)
    {
        // QS1: Quick store gear chrome = CARG1 Refresh + Add-local + Map.
        // MCA1: Messenger New group icon in this same panel (near Settings).
        // MBP1: Messenger ← Back immediately left of Settings (visibility-bound).
        // QBP1: Quick store ← Back last in QS actions (immediately left of Settings).
        toolbarPanel.Children.Clear();
        var actionIds = ShellTabToolbarChrome.PermanentActionIds(MainTabControl.SelectedIndex);
        foreach (var id in actionIds)
        {
            if (!ShellTabToolbarChrome.IsWiredPermanentAction(id))
                throw new InvalidOperationException($"Shell TabToolbar action '{id}' is not wired; extend UpdateTabToolbar.");

            toolbarPanel.Children.Add(id switch
            {
                ShellTabToolbarChrome.MessengerNewGroupActionId => CreateMessengerNewGroupButton(),
                ShellTabToolbarChrome.MessengerBackActionId => CreateMessengerBackButton(),
                ShellTabToolbarChrome.QuickStoreBackActionId => CreateQuickStoreBackButton(),
                _ => CreateCloudChromeButton(id)
            });
        }
    }

    private System.Windows.Controls.Button CreateMessengerNewGroupButton()
    {
        var button = CreateShellChromeButton();
        button.Content = "👥";
        button.ToolTip = "New group";
        System.Windows.Automation.AutomationProperties.SetName(button, "New group");
        if (_messengerViewModel == null)
        {
            button.IsEnabled = false;
            return button;
        }

        button.Command = _messengerViewModel.CreateGroupCommand;
        return button;
    }

    private System.Windows.Controls.Button CreateMessengerBackButton()
    {
        var button = CreateShellChromeButton();
        button.Content = "←";
        button.ToolTip = "Back to chats";
        System.Windows.Automation.AutomationProperties.SetName(button, "Back to chats");
        if (_messengerViewModel == null)
        {
            button.Visibility = Visibility.Collapsed;
            return button;
        }

        button.Command = _messengerViewModel.BackToContactsCommand;
        button.SetBinding(
            UIElement.VisibilityProperty,
            new System.Windows.Data.Binding(nameof(MessengerViewModel.ShowChatBackButton))
            {
                Source = _messengerViewModel,
                Converter = (System.Windows.Data.IValueConverter)FindResource("BooleanToVisibilityConverter")
            });
        return button;
    }

    private System.Windows.Controls.Button CreateQuickStoreBackButton()
    {
        var button = CreateShellChromeButton();
        button.Content = "←";
        button.ToolTip = "Back to Folders (Alt+←)";
        System.Windows.Automation.AutomationProperties.SetName(button, "Back");
        if (_cloudViewModel == null)
        {
            button.Visibility = Visibility.Collapsed;
            return button;
        }

        button.Command = _cloudViewModel.BackCommand;
        button.SetBinding(
            UIElement.VisibilityProperty,
            new System.Windows.Data.Binding(nameof(CloudViewModel.ShowShellBack))
            {
                Source = _cloudViewModel,
                Converter = (System.Windows.Data.IValueConverter)FindResource("BooleanToVisibilityConverter")
            });
        return button;
    }

    private System.Windows.Controls.Button CreateShellChromeButton() =>
        new()
        {
            MinWidth = 36,
            Height = 36,
            Margin = new Thickness(0, 0, 4, 0),
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false,
            Foreground = (System.Windows.Media.Brush)FindResource("ForegroundBrush")
        };

    private System.Windows.Controls.Button CreateCloudChromeButton(string actionId)
    {
        var button = CreateShellChromeButton();

        switch (actionId)
        {
            case ShellTabToolbarChrome.CloudRefreshActionId:
                button.Content = "↻";
                button.ToolTip = "Refresh from local DB (F5)";
                System.Windows.Automation.AutomationProperties.SetName(button, "Refresh Cloud listing");
                button.Command = _cloudViewModel.RefreshCommand;
                break;
            case ShellTabToolbarChrome.CloudAddLocalActionId:
                button.Content = "📁";
                button.SetBinding(
                    System.Windows.Controls.Button.ToolTipProperty,
                    new System.Windows.Data.Binding(nameof(CloudViewModel.AddLocalFolderCtaLabel))
                    {
                        Source = _cloudViewModel
                    });
                button.SetBinding(
                    System.Windows.Automation.AutomationProperties.NameProperty,
                    new System.Windows.Data.Binding(nameof(CloudViewModel.AddLocalFolderAutomationName))
                    {
                        Source = _cloudViewModel
                    });
                button.Command = _cloudViewModel.AddLocalFolderCommand;
                button.SetBinding(
                    UIElement.VisibilityProperty,
                    new System.Windows.Data.Binding(nameof(CloudViewModel.ShowAddLocalFolderCta))
                    {
                        Source = _cloudViewModel,
                        Converter = (System.Windows.Data.IValueConverter)FindResource("BooleanToVisibilityConverter")
                    });
                break;
            case ShellTabToolbarChrome.CloudMapLocalActionId:
                button.Content = "☁";
                button.SetBinding(
                    System.Windows.Controls.Button.ToolTipProperty,
                    new System.Windows.Data.Binding(nameof(CloudViewModel.MapLocalFolderCtaLabel))
                    {
                        Source = _cloudViewModel
                    });
                button.SetBinding(
                    System.Windows.Automation.AutomationProperties.NameProperty,
                    new System.Windows.Data.Binding(nameof(CloudViewModel.MapLocalFolderAutomationName))
                    {
                        Source = _cloudViewModel
                    });
                button.Command = _cloudViewModel.MapLocalFolderCommand;
                button.SetBinding(
                    UIElement.VisibilityProperty,
                    new System.Windows.Data.Binding(nameof(CloudViewModel.ShowMapLocalFolderCta))
                    {
                        Source = _cloudViewModel,
                        Converter = (System.Windows.Data.IValueConverter)FindResource("BooleanToVisibilityConverter")
                    });
                break;
            default:
                throw new InvalidOperationException($"Unknown Cloud chrome action '{actionId}'.");
        }

        return button;
    }

    private void CloseSettingsPanel()
    {
        SettingsPanel.Children.Clear();
        SettingsPanel.Visibility = Visibility.Collapsed;
        MainTabControl.Visibility = Visibility.Visible;
        ShowMessengerContent();
        UpdateAuthGate();
    }

    private void UpdateAuthGate()
    {
        // Notes-without-login: never collapse MainTabControl behind AuthFlow when unsigned.
        AuthFlowPanel.Children.Clear();
        AuthFlowPanel.Visibility = Visibility.Collapsed;

        if (SettingsPanel.Visibility != Visibility.Visible)
            MainTabControl.Visibility = Visibility.Visible;

        ApplyUnsignedDefaultTabIfNeeded();

        if (_tabToolbarPanel != null)
            UpdateTabToolbar(_tabToolbarPanel);
    }

    private void ApplyUnsignedDefaultTabIfNeeded()
    {
        if (AuthShellGate.HideTabsUntilAuthenticated)
            return;

        var resolved = AuthShellGate.ResolveTabAfterAuthChange(
            _authService.IsAuthenticated, MainTabControl.SelectedIndex);
        if (resolved == MainTabControl.SelectedIndex)
            return;

        _authTabRedirecting = true;
        try
        {
            MainTabControl.SelectedIndex = resolved;
        }
        finally
        {
            _authTabRedirecting = false;
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsPanel.Visibility == Visibility.Visible)
        {
            CloseSettingsPanel();
            return;
        }

        // Change chrome first (hide tabs / show Settings host), then build content
        // (#shell-tab-responsiveness / change-then-wait).
        MainTabControl.Visibility = Visibility.Collapsed;
        AuthFlowPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Visible;

        if (SettingsPanel.Children.Count > 0)
            return;

        ShellTabActivation.ScheduleAfterChromePaint(Dispatcher, EnsureSettingsContent);
    }

    private void EnsureSettingsContent()
    {
        if (SettingsPanel.Children.Count > 0)
            return;

        // While logged out, settings gear opens API/theme + login; tabs stay available for Notes.
        var settings = _settingsService.LoadSettings();
        var handler = CreateAuthHandler();
        handler.InnerHandler = new GetEntitiesThrottlingHandler(GetEntitiesThrottlingHandler.Lane.Interactive)
        {
            InnerHandler = WrapWithDevToolsLogging(new HttpClientHandler())
        };
        var settingsClient = new HttpClient(handler) { BaseAddress = new Uri(settings.ApiBaseAddress) };
        var loginBanner = _pendingLoginRequiredBanner;
        var loginTitle = _pendingLoginRequiredTitle;
        _pendingLoginRequiredBanner = null;
        _pendingLoginRequiredTitle = null;
        var vm = new SettingsViewModel(
            _settingsService, _authService, _tokenService, settingsClient, _logger,
            loginRequiredBanner: loginBanner,
            headerTitle: loginTitle);
        vm.OnLoginSuccess += () =>
        {
            // After login land on Messenger (main signed-in tab); then rebuild content.
            MainTabControl.SelectedIndex = AuthShellGate.SignedInDefaultTabIndex;
            CloseSettingsPanel();
            _ = EnsureRealtimeConnectedAsync();
            _cloudViewModel?.EnsureMappedSyncStarted();
        };
        vm.OnCloseRequested += CloseSettingsPanel;
        vm.OnContactAdded += CloseSettingsPanel;
        vm.OnSettingsSaved += () =>
        {
            var updated = _settingsService.LoadSettings();
            _httpClient = new HttpClient(new GetEntitiesThrottlingHandler(GetEntitiesThrottlingHandler.Lane.Interactive)
            {
                InnerHandler = WrapWithDevToolsLogging(new HttpClientHandler())
            }) { BaseAddress = new Uri(updated.ApiBaseAddress) };
            _notesViewModel.ReloadFromSettings();
            ShowMessengerContent();
            UpdateAuthGate();
        };
        SettingsPanel.Children.Add(new SettingsView
        {
            DataContext = vm,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            VerticalAlignment = System.Windows.VerticalAlignment.Stretch
        });
    }

    private void OnRealtimeRefreshRequested(string? commandType, System.Text.Json.JsonElement? parameters)
    {
        // Messenger realtime: message_sent / message_read / M15 edit+delete — fast path.
        if ((IsMessageSentCommand(commandType)
             || IsMessageReadCommand(commandType)
             || IsMessageEditedOrDeletedCommand(commandType))
            && _messengerViewModel != null)
        {
            // Capture Win32 foreground on the SignalR thread before Dispatcher hop.
            // External SW_MINIMIZE + late Invoke after restore would otherwise see foreground
            // and suppress toast while chatOpen (wide Contacts[0]) — AT-UN-4.
            bool? foregroundSnapshot = null;
            if (IsMessageSentCommand(commandType))
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                    foregroundSnapshot = MessengerAppForeground.IsForegroundHwnd(hwnd);
                else
                    foregroundSnapshot = IsActive && WindowState != WindowState.Minimized;
            }

            var fgSnap = foregroundSnapshot;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await _messengerViewModel.HandleRealtimeCommandAsync(commandType, parameters, fgSnap);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "messenger realtime failed ({CommandType})", commandType);
                }
            }, System.Windows.Threading.DispatcherPriority.Send);
            return;
        }

        // Never drop a live update: if a refresh is already running, queue one more pass.
        if (System.Threading.Interlocked.CompareExchange(ref _realtimeRefreshBusy, 1, 0) != 0)
        {
            System.Threading.Interlocked.Exchange(ref _realtimeRefreshPending, 1);
            // Coalesce Cloud full sync even when UI refresh is busy.
            if (IsCloudDataChangedCommand(commandType) && _cloudViewModel != null)
                _ = _cloudViewModel.RequestFullSyncFromRealtimeAsync();
            return;
        }

        _ = Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                do
                {
                    System.Threading.Interlocked.Exchange(ref _realtimeRefreshPending, 0);
                    if (_messengerViewModel != null)
                        await _messengerViewModel.RefreshFromRealtimeAsync();
                    if (_cloudViewModel != null)
                    {
                        await _cloudViewModel.RefreshFromRealtimeAsync();
                        if (IsCloudDataChangedCommand(commandType))
                            await _cloudViewModel.RequestFullSyncFromRealtimeAsync();
                    }
                    _notesViewModel?.RefreshTree();
                }
                while (System.Threading.Interlocked.Exchange(ref _realtimeRefreshPending, 0) == 1);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Realtime refresh failed ({CommandType})", commandType);
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _realtimeRefreshBusy, 0);
                if (System.Threading.Interlocked.Exchange(ref _realtimeRefreshPending, 0) == 1)
                    OnRealtimeRefreshRequested("queued", null);
            }
        });
    }

    private static bool IsCloudDataChangedCommand(string? commandType) =>
        string.Equals(commandType, "data_changed", StringComparison.OrdinalIgnoreCase);

    private static bool IsMessageSentCommand(string? commandType) =>
        string.Equals(commandType, "message_sent", StringComparison.OrdinalIgnoreCase);

    private static bool IsMessageReadCommand(string? commandType) =>
        string.Equals(commandType, "message_read", StringComparison.OrdinalIgnoreCase);

    private static bool IsMessageEditedOrDeletedCommand(string? commandType) =>
        string.Equals(commandType, "message_edited", StringComparison.OrdinalIgnoreCase)
        || string.Equals(commandType, "message_deleted", StringComparison.OrdinalIgnoreCase);

    private async Task EnsureRealtimeConnectedAsync()
    {
        if (!_authService.IsAuthenticated) return;
        var settings = _settingsService.LoadSettings();
        try
        {
            await _realtime.ConnectAsync(
                settings.ApiBaseAddress,
                () => Task.FromResult(_authService.CurrentToken?.AccessToken));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SignalR connect failed");
        }
    }

    private void ShowMessengerContent()
    {
        _messengerViewModel?.SyncBackgroundUnreadWatch(false);
        DetachMessengerStatusListener();
        MessengerTabContent.Children.Clear();
        _messengerViewModel = null;
        if (!_authService.IsAuthenticated)
        {
            MessengerTabContent.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = "Please log in in Settings.",
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center
            });
            RefreshShellTabStatus();
            _ = _realtime.DisconnectAsync();
            return;
        }
        var settings = _settingsService.LoadSettings();
        var handler = CreateAuthHandler();
        handler.InnerHandler = new GetEntitiesThrottlingHandler(GetEntitiesThrottlingHandler.Lane.Interactive)
        {
            InnerHandler = WrapWithDevToolsLogging(new HttpClientHandler())
        };
        // Contacts/init share this client — keep Cloud-UI-class headroom. Chat Loading hang is bounded
        // inside LoadMessagesCoreAsync (MessengerChatLoad.InteractiveHttpTimeout), not here.
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(settings.ApiBaseAddress),
            Timeout = TimeSpan.FromSeconds(45)
        };
        var vm = new MessengerViewModel(_authService, client, _settingsService);
        // Live Win32 foreground for AT-UN-4 — external ShowWindow(SW_MINIMIZE) can leave WPF
        // WindowState/IsActive stale while IsIconic=true (wide layout auto-selects Contacts[0]).
        vm.IsAppForegroundProbe = () =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                return MessengerAppForeground.IsForegroundHwnd(hwnd);
            return IsActive && WindowState != WindowState.Minimized;
        };
        vm.UnreadChanged += count => TaskbarUnreadBadge.Apply(this, count);
        vm.TryOpenEntityInAppAsync = async entityId =>
        {
            // E4 — Cloud native when navigable; switch to Cloud tab.
            MainTabControl.SelectedIndex = 2;
            if (_cloudViewModel == null) return false;
            return await _cloudViewModel.TryOpenEntityAsync(entityId);
        };
        _messengerViewModel = vm;
        AttachMessengerStatusListener();
        MessengerTabContent.Children.Add(new MessengerView { DataContext = vm });
        // MBP1: rebind shell ← after Messenger VM is created.
        if (_tabToolbarPanel != null)
            UpdateTabToolbar(_tabToolbarPanel);
        RefreshShellTabStatus();
        _ = EnsureRealtimeConnectedAsync();
    }
}

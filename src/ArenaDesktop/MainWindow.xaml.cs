using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Windows.Threading;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Button = System.Windows.Controls.Button;
using StackPanel = System.Windows.Controls.StackPanel;
using MenuItem = System.Windows.Controls.MenuItem;
using TextChangedEventArgs = System.Windows.Controls.TextChangedEventArgs;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using ArenaDesktop.Core;

namespace ArenaDesktop;

public partial class MainWindow : Window
{
    // Microsoft's official Evergreen bootstrapper link (see DECISIONS.md).
    private const string WebView2BootstrapperUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    private readonly AppSettings _settings;
    private readonly DiagnosticLog _log;
    private readonly DownloadTracker _downloads;
    private readonly TrayController _tray;
    private bool _reallyExit;
    private bool _webReady;

    // Multi-view tabs (docs/MULTI_VIEW_TABS.md): Browser is the
    // ACTIVE tab's WebView2 control — the field is repointed on every
    // tab switch, so the window's many call sites keep meaning "the
    // page the user is looking at". Every tab's view is created from
    // the profile's ONE environment (_env), so sign-in is shared.
    // Assigned in the constructor before anything can read it.
    private Microsoft.Web.WebView2.Wpf.WebView2 Browser = null!;
    private CoreWebView2Environment? _env;
    private readonly Dictionary<string, TabView> _views = new();
    private TabView? _activeView;

    // Shared-folder bridge (2026-12-01): the one script/message
    // surface, wired per tab view through WireView. Lazy because it
    // captures this window's Audit/log, which exist after the fields
    // above are set.
    private SharedFolderBridgeHost? _sharedFolderBridge;
    private SharedFolderBridgeHost BridgeHost =>
        _sharedFolderBridge ??= new SharedFolderBridgeHost(
            () => _settings, Audit, message => _log.Warn(message));

    // v0.5.0 (S1) — navigation history model, focus mode, find, auto-retry.
    private readonly NavigationHistory _history = new();
    private bool _focusMode;
    private bool _suppressNavClick;
    private DispatcherTimer? _navPressTimer;
    private string _pageTitle = "";
    private bool _webInitFailed;
    private bool _isFullScreen;
    private WindowState _preFullScreenState;
    private WindowStyle _preFullScreenStyle;

    // v0.2.0 — update check (the check itself lives in UpdateService)
    /// <summary>
    /// Re-entry guard for the update check (hardening pack). Disposing the
    /// scope is what clears it, so no return or throw path can leave the
    /// check permanently refused.
    /// </summary>
    private readonly BusyGuard _updateCheckGuard = new();

    private string? _updateTag;
    private string? _updateUrl;
    // v0.13.0 (S9 #81/#88) — the full selected release (assets included),
    // so the ⋯ item opens the in-app update window instead of the
    // browser; the page URL stays as the window's fallback.
    private GitHubRelease? _updateRelease;

    // v0.3.0 — the active profile's WebView2 data folder (per-profile sign-ins).
    private readonly string _profileDir;

    // v0.6.0 (S2) — taskbar progress mirror (#19), its latched failure
    // state, and the hidden retry web view's readiness (#15).
    private TaskbarProgress? _taskbar;
    private bool _downloadError;
    private bool _retryWebReady;

    // v0.8.0 (S4) — attention signal from the page title (#31/#39) and
    // the microphone-grant heuristic for tray suspend (#35). The pinned
    // WebView2 SDK exposes no microphone-capture state (see DECISIONS),
    // so a grant is remembered for the session and treated as "a voice
    // session may be live" until the page navigates. Multi-view tabs:
    // the flag lives per view (TabView.MicGrantedThisSession); this
    // field mirrors the ACTIVE view's flag for the watchdog and the
    // other single-page readers, and AnyMicGranted answers for the
    // whole window (tray suspend offers every live view).
    private AttentionSignal _lastAttention = AttentionSignal.None;
    private bool _micGrantedThisSession;

    private bool AnyMicGranted =>
        _micGrantedThisSession || _views.Values.Any(v => v.MicGrantedThisSession);

    // Enhancement pack (v0.4.0) — the session's own facts (counted in
    // memory, saved nowhere), the visibility clock the reading time is
    // measured against, and the find bar's options.
    private readonly SessionStats _session = new();
    private readonly DispatcherTimer _readingTimer = new();
    private DateTimeOffset? _visibleSince;
    private bool _findWholeWord;
    private bool _findMatchCase;

    // v0.11.0 (S7) — privacy: the Settings gateway to the live profile,
    // the counts-only privacy report state, and this session's
    // certificate-error decisions (#69: per host, session-only, never
    // persisted — a restart forgets every "continue anyway").
    private readonly WebPrivacyGateway _privacyGateway;
    private readonly PrivacyStats _privacyStats;
    private readonly Dictionary<string, bool> _certDecisions = new();

    // S7 #64 — app lock state. _isLocked is the gate every surface
    // checks; _initDeferred marks the startup case (locked before the
    // web view ever initialized — unlock runs the deferred init, so no
    // page ever renders or navigates pre-unlock); _lockThrottle is
    // shared by every lock screen this session, so closing and
    // reopening one doesn't reset the wrong-try count.
    private bool _isLocked;
    private bool _initDeferred;
    private readonly AppLockThrottle _lockThrottle = new();
    private LockWindow? _lockWindow;

    // Battle Lab (v0.8.0): a side pane of this window, not a window of
    // its own — a prompt can be read while writing the battle it
    // belongs to. Built on first open and kept afterwards, so closing
    // and reopening lands back on the same prompt and filters.
    private BattleLabView? _battleLab;
    private bool _sidePaneOpen;
    private double _paneWidthRemembered;

    // Field pass (v0.2.0): also modeless, for the same reason — its
    // "Open feature" buttons bring Settings / Battle Lab / Downloads
    // forward while the pass stays open.
    private FieldPassWindow? _fieldPassWindow;

    // Prompt pad (v0.9.0): modeless like the field pass, but deliberately
    // single-instance — one pad, and asking for it again brings it forward
    // rather than stacking a second window on the same file.
    private PromptPadWindow? _promptPadWindow;

    /// <summary>True when the pad was hidden by the lock rather than closed, so unlocking can bring it back.</summary>
    private bool _promptPadHiddenForLock;

    // Clipboard lifetime for a pad copy (v0.9.0): Battle Lab arms its own
    // timer, but the pad closes the moment it copies, so the clear is
    // armed HERE, on the window that outlives it — otherwise the opt-in
    // "clear copied prompts" setting would quietly stop applying to pad
    // copies. One timer, one copied text, same Core rules.
    private string? _padClipboardCopiedText;
    private DateTimeOffset? _padClipboardClearAtUtc;
    private DispatcherTimer? _padClipboardTimer;

    // v1.0.0 (S11) — the global show/hide hotkey (#96: its manager
    // owns the RegisterHotKey registration on this window's handle),
    // the launch intent queued behind the lock (#99/#100: one slot,
    // last wins), and the drop-hint/focus state of the web frame ring
    // (#98 + the S6 #58 focus ring share the one border).
    private GlobalHotkeyManager? _hotkeyManager;
    private readonly PendingIntentQueue _pendingIntents = new();
    private bool _browserFocused;
    private bool _dropHintOn;

    // v0.12.0 (S8) — reliability: ONE recovery coordinator (#71/#76)
    // decides every automatic reload/recreate (the S1 network retry
    // and the ProcessFailed handler used to keep separate flags); the
    // hung-page watchdog (#80); safe mode (#72); startup timings
    // (#73); the tray-suspend memory pair (#74); runtime health (#78).
    private readonly RecoveryCoordinator _recovery = new();
    private readonly WatchdogPolicy _watchdog = new();
    private DispatcherTimer? _watchdogTimer;
    private readonly bool _safeMode;
    private readonly StartupClock? _startupClock;
    private bool _firstNavigationRecorded;
    private string? _lastGoodUrl;
    private MemorySnapshot? _memBeforeSuspend;
    private MemorySnapshot? _memAfterResume;
    private RuntimeHealthResult? _runtimeHealth;

    /// <summary>True while the app lock is engaged (the shell checks this before showing any content surface).</summary>
    public bool IsLocked => _isLocked;

    public MainWindow(AppSettings settings, DiagnosticLog log, bool lockedAtStart = false,
        bool safeMode = false, StartupClock? startupClock = null)
    {
        _settings = settings;
        _log = log;
        _safeMode = safeMode;
        _startupClock = startupClock;
        // Locked-at-start is only ever the background (tray) launch
        // path — visible launches pass App's modal startup gate first.
        // The double check keeps a stray flag from locking an app
        // whose lock was removed.
        _isLocked = lockedAtStart && AppLock.IsLockActive(settings);
        _profileDir = AppPaths.ProfileDir(settings.ActiveProfileId);
        InitializeComponent();

        // v0.9.0 (S5): the web view's pre-load background follows the
        // shell palette (App applied the theme before constructing us),
        // the toolbar strips are rebuilt from the user's layout (#45),
        // shell text is scaled (#46), and later theme changes re-sync
        // the title bar + web background. (Per-view backgrounds are
        // set when each tab's control is created, and re-synced for
        // all live views in OnThemeChanged.)
        ApplyToolbarLayout();
        ApplyShellLayout();
        ApplySimpleMode();
        ShellTextScaling.Apply(this, _settings.ShellFontScale);
        ThemeManager.Changed += OnThemeChanged;

        // S7: the privacy gateway Settings talks to (clear data,
        // permissions, site data), and the privacy report's counters.
        _privacyGateway = new WebPrivacyGateway(
            () => _webReady ? Browser.CoreWebView2 : null,
            () => _settings.ActiveProfileId,
            () => new System.Windows.Interop.WindowInteropHelper(this).Handle,
            _log,
            OnActiveProfileCleared);
        try { _privacyStats = PrivacyStatsStore.Load(AppPaths.PrivacyStatsPath); }
        catch { _privacyStats = new PrivacyStats(); }

        _downloads = new DownloadTracker(_log, SetStatus, record =>
        {
            // Completed AND failed records land in history (S2 #16),
            // honoring the configured cap.
            try { DownloadHistoryStore.Add(AppPaths.DownloadsHistoryPath, record, _settings.DownloadHistoryCap); }
            catch (Exception ex) { _log.Warn($"Download history save failed: {ex.Message}"); }
        }, NotifyDownloadComplete);
        _downloads.ActiveChanged += active =>
        {
            CancelDownloadButton.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            if (active) StatusText.ToolTip = "";
        };
        _downloads.Completed += () => StatusText.ToolTip = "Click to open the file";
        // S2 #19: taskbar progress mirror. A failure latches the Error
        // state until the next download starts.
        _downloads.Started += () => { _downloadError = false; UpdateTaskbarProgress(); };
        _downloads.Failed += () => { _downloadError = true; UpdateTaskbarProgress(); };
        _downloads.Changed += UpdateTaskbarProgress;

        _tray = new TrayController(
            _log, Dispatcher,
            ShowFromTray,
            () => { if (_webReady) Browser.Reload(); },
            ExitApp,
            () => _settings.SuspendWhenInTray,
            () => _webReady,
            () => _downloads.IsTransferring,
            TrySuspendWebViewAsync,
            ResumeWebView,
            () => _settings.Profiles,
            () => _settings.ActiveProfileId,
            SwitchToProfileFromMenu,
            OpenDownloadsFromTray,
            OpenSettingsWindow,
            () => OnOpenInNewWindow(this, new RoutedEventArgs()),
            OpenRecentDownload,
            RecentDownloadsForTray,
            () => _settings.TraySuspendTimeout,
            () => AnyMicGranted,
            () => _settings.TraySingleClickRestore,
            CurrentNotificationSuppression,
            () => _isLocked,
            () => AppLock.IsLockActive(_settings),
            LockNow,
            quickDictate: QuickDictate,
            openArenaMode: NavigateArenaMode,
            openBattleLab: OpenBattleLabFromTray,
            favoriteModeIds: () => _settings.FavoriteModeIds,
            openPromptPad: OpenPromptPadWindow,
            openCommandPalette: OpenCommandPaletteWindow,
            simpleMode: () => _settings.SimpleMode);

        // S6 #54: live regions for assistive-tech announcements, and
        // the download events that feed them (the wording is Core's).
        Announcer.Register(LiveRegionPolite, LiveRegionAssertive);
        _downloads.Completed += () =>
        {
            if (_downloads.CompletedPath is { } path)
                Announcer.Polite(AnnouncementText.DownloadCompleted(Path.GetFileName(path)));
        };
        _downloads.Failed += () =>
            Announcer.Assertive(AnnouncementText.DownloadFailed(
                _downloads.LastFailedName ?? "A download", _downloads.LastFailedReason));

        // S6 #58: the ring around the web view lights up while
        // keyboard focus is inside the page, so a keyboard user can
        // always tell page focus from shell focus. The focus handlers
        // are attached per control in CreateTabView (named handlers,
        // not lambdas: the S8 #71 recreate path re-attaches them to
        // the replacement controls).

        PinItem.IsChecked = _settings.AlwaysOnTop;
        Topmost = _settings.AlwaysOnTop;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        // S8 #76: availability changes and resume-from-sleep feed the
        // same recovery signal as address changes — one coordinator
        // decides whether a failed page gets its one automatic reload.
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SetWindowIcon();
        ApplySavedPlacement();
        _tray.Build();
        if (_isLocked)
            _tray.SetLocked(true);
        RefreshProfileIndicator();
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += (_, _) => _hotkeyManager?.Dispose();
        PreviewKeyDown += OnPreviewKeyDown;
        EnsureInitialTab();
        // Multi-view tabs: the initial tab's control exists from the
        // start (its CoreWebView2 is ensured by InitWebViewAsync), so
        // Browser is never null after construction — the same shape
        // the single XAML control used to give every call site.
        var initialView = CreateTabView(Tabs.Active!);
        _activeView = initialView;
        Browser = initialView.Control;
        WebFocusRing.Child = initialView.Control;
        RefreshTabStrip();
        // Slice D4: the tab strip is the first surface on the
        // externalized string table (ShellStrings).
        NewTabButton.ToolTip = ShellStrings.Get(UiCulture, "tab.new.tip");
        System.Windows.Automation.AutomationProperties.SetName(NewTabButton, ShellStrings.Get(UiCulture, "tab.new"));
        // v0.14.0: if the ledger says the last run ended in an error, say so
        // once, in the status bar — the ledger is cleared on a clean exit, so
        // this cannot nag a user whose runs are fine.
        NotePreviousRunOnce();
    }

    /// <summary>
    /// The one-line notice that the previous run ended in a crash (v0.14.0).
    /// The detail — exception summary, time, and the data-file inventory —
    /// lives in Diagnostics, which this line points at.
    /// </summary>
    private void NotePreviousRunOnce()
    {
        if (CrashHistory.LastCrashLine(CrashHistoryStore.Load(AppPaths.CrashHistoryPath)) is not { } line)
            return;
        _log.Warn(line);
        SetStatus("The last run ended in an error — Diagnostics (⋯ → Help) has the details.");
    }

    /// <summary>
    /// S11 #96: the global hotkey hooks this window's handle — the
    /// handle that lives for the whole process (closing hides to the
    /// tray; it doesn't destroy the window), so the registration
    /// survives every hide/show cycle and is re-applied here and after
    /// each Settings OK.
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hotkeyManager = new GlobalHotkeyManager(_log, OnGlobalHotkeyPressed);
        _hotkeyManager.Attach(this);
        _hotkeyManager.Apply(_settings);
    }

    // S6 #58 focus-ring handlers (named so S8 #71's recreated web view
    // control gets the same pair). S11 #98: the same ring doubles as
    // the file-drag highlight — RefreshWebFocusRing owns the brush so
    // the two signals compose instead of fighting over it.
    private void OnBrowserGotKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        _browserFocused = true;
        RefreshWebFocusRing();
        RefreshToolbarOpacity();
    }

    private void OnBrowserLostKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        _browserFocused = false;
        RefreshWebFocusRing();
        RefreshToolbarOpacity();
    }

    private void RefreshWebFocusRing() =>
        WebFocusRing.BorderBrush = _dropHintOn || _browserFocused
            ? (System.Windows.Media.Brush)FindResource("AccentBrush")
            : System.Windows.Media.Brushes.Transparent;

    /// <summary>
    /// Rebuild the toolbar button strips from the saved layout (S5 #45):
    /// the XAML declares the buttons once (handlers, tooltips, styles);
    /// this only re-parents them into the user's order and omits the
    /// hidden ones. The ⋯ menu button is not a layout item — it is
    /// re-added last, always.
    /// </summary>
    private void ApplyToolbarLayout()
    {
        var elements = new Dictionary<string, FrameworkElement>
        {
            ["back"] = BackButton,
            ["forward"] = ForwardButton,
            ["reload"] = ReloadButton,
            ["home"] = HomeButton,
            ["zoomout"] = ZoomOutButton,
            ["zoomlabel"] = ZoomLabel,
            ["zoomin"] = ZoomInButton,
            ["pin"] = PinButton,
            ["browser"] = BrowserButton,
        };
        LeftStrip.Children.Clear();
        foreach (var id in ToolbarLayout.VisibleIds(_settings.ToolbarOrder, _settings.ToolbarHidden, ToolbarGroup.Left))
            LeftStrip.Children.Add(elements[id]);
        RightStrip.Children.Clear();
        foreach (var id in ToolbarLayout.VisibleIds(_settings.ToolbarOrder, _settings.ToolbarHidden, ToolbarGroup.Right))
            RightStrip.Children.Add(elements[id]);
        RightStrip.Children.Add(MenuButton);
    }

    /// <summary>
    /// Apply the active shell layout's chrome (v0.2.0) — the Core
    /// metrics decide: the toolbar/status row heights, which status
    /// presentation shows, the ⋯ menu's layout checkmarks, and the
    /// Left Rail. The root grid's rows are fixed by the XAML layout:
    /// 0 = toolbar, last = status bar; column 0 is the rail.
    /// </summary>
    private void ApplyShellLayout()
    {
        var metrics = ShellLayoutMetrics.For(_settings.ShellLayout);
        if (Content is System.Windows.Controls.Grid root && root.RowDefinitions.Count >= 2)
        {
            root.RowDefinitions[0].Height = new GridLength(metrics.ToolbarHeight);
            root.RowDefinitions[root.RowDefinitions.Count - 1].Height = new GridLength(metrics.StatusBarHeight);
        }
        StatusBar.Visibility = metrics.StatusBarVisible && !_focusMode
            ? Visibility.Visible : Visibility.Collapsed;
        StatusPill.Visibility = metrics.StatusPillVisible && !_focusMode
            ? Visibility.Visible : Visibility.Collapsed;
        StandardLayoutItem.IsChecked = _settings.ShellLayout == ShellLayout.Standard;
        CompactFocusItem.IsChecked = _settings.ShellLayout == ShellLayout.CompactFocus;
        LeftRailLayoutItem.IsChecked = _settings.ShellLayout == ShellLayout.LeftRail;
        ApplyRailChrome(metrics);
        // Left Rail: the rail carries navigation, the Arena modes,
        // Downloads, profile switching and the ⋯ menu, so the top
        // strip keeps only the title/address and the zoom cluster —
        // the thin strip the layout promises. Every other layout
        // shows the full strips. (The pin and Open-in-browser stay
        // one ⋯-menu click away in that layout.)
        var rail = metrics.RailVisible;
        LeftStrip.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        PinButton.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        BrowserButton.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        MenuButton.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// The Left Rail's column and visibility, resolved against the
    /// window's transient states: focus mode and full screen hide ALL
    /// chrome, the rail included, and leaving either restores the rail
    /// when the active layout wants one. Called from ApplyShellLayout
    /// (layout changes), SetFocusMode and SetFullScreen, so every path
    /// that changes any of those inputs re-resolves it.
    /// </summary>
    private void ApplyRailChrome(ShellLayoutMetrics metrics)
    {
        var show = metrics.RailVisible && !_focusMode && !_isFullScreen;
        LeftRail.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        RailColumn.Width = new GridLength(show ? metrics.RailWidth : 0);
    }

    // ───────────── enhancement pack: reading time, dimming, arrival ─────────────

    /// <summary>
    /// The window's own visibility is the session clock's only input
    /// (enhancement pack): the timer below adds elapsed time to the
    /// current visit only while the window is on screen, so a session
    /// left hidden in the tray never counts as reading. Nothing is
    /// persisted — the numbers live as long as the process does.
    /// </summary>
    private void OnShellVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _visibleSince = DateTimeOffset.UtcNow;
            _readingTimer.Start();
        }
        else
        {
            FlushReadingTime();
            _readingTimer.Stop();
        }
        RefreshToolbarOpacity();
    }

    /// <summary>Hand the time since the last flush to the session stats (skipped while hidden or after a clock jump).</summary>
    private void FlushReadingTime()
    {
        if (_visibleSince is not { } since)
            return;
        _visibleSince = DateTimeOffset.UtcNow;
        // Only a live web view is "on Arena"; a hidden or failed page is
        // not reading time, and AddTime already drops absurd gaps.
        if (Browser.CoreWebView2 is not null)
            _session.AddTime(DateTimeOffset.UtcNow - since);
    }

    private void OnReadingTimerTick(object? sender, EventArgs e)
    {
        if (!IsVisible)
            return;
        FlushReadingTime();
        // The pointer/focus state can change without a focus event (a
        // menu closing, a window switch), so the dim state re-resolves on
        // the same slow tick — cheap, and never more than 30 s stale.
        RefreshToolbarOpacity();
    }

    /// <summary>
    /// Enhancement pack: dim the toolbar while the Arena page has focus,
    /// when the setting asks for it. The page is never touched — this is
    /// the shell's own toolbar, and it returns to full strength on hover
    /// or as soon as focus moves back to the shell.
    /// </summary>
    private void RefreshToolbarOpacity() =>
        Toolbar.Opacity = ShellQuiet.ToolbarOpacity(
            _settings.DimToolbarWhenReading, _browserFocused, Toolbar.IsMouseOver);

    private void OnToolbarMouseEnter(object sender, System.Windows.Input.MouseEventArgs e) => RefreshToolbarOpacity();

    private void OnToolbarMouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => RefreshToolbarOpacity();

    /// <summary>
    /// Enhancement pack: the Session window's timer starts with the web
    /// view; the hooks live here so the constructor's ordering stays as
    /// it was.
    /// </summary>
    private bool _sessionClockWired;

    /// <summary>
    /// One-shot timer behind the arrival notice (enhancement pack): the
    /// status line says where you just landed for a few seconds, then
    /// returns to Ready. Restarted by every notice, so two quick jumps
    /// never leave the second one expiring on the first one's schedule.
    /// </summary>
    private readonly DispatcherTimer _arrivalTimer = new();

    /// <summary>
    /// Polls the OS idle time for the idle lock (enhancement pack 10).
    /// Created once and left stopped unless the setting is on — an off-by-
    /// default feature must not tick in the background.
    /// </summary>
    private DispatcherTimer? _idleLockTimer;

    /// <summary>How often the idle lock asks the OS. A minute's resolution needs nothing faster, and a slow tick cannot lock anyone early.</summary>
    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Set when the idle watchdog is the thing that locked the app, and
    /// consumed on unlock (enhancement pack 10).
    ///
    /// The status line is the wrong place to report this when it happens:
    /// the window is hidden a moment later, so the message would never be
    /// read — and it would still be sitting there on the status bar the
    /// next time the user looked, describing something that finished. The
    /// useful moment to say "it locked itself" is the unlock, which is
    /// exactly when the user is wondering why.
    /// </summary>
    private int? _lockedAfterIdleMinutes;


    private void StartSessionClock()
    {
        // The web view can initialize more than once (a deferred unlock,
        // a recovery recreate); the clock is wired exactly once so the
        // tick never flushes the same span twice.
        if (!_sessionClockWired)
        {
            _sessionClockWired = true;
            _readingTimer.Interval = TimeSpan.FromSeconds(30);
            _readingTimer.Tick += OnReadingTimerTick;
            IsVisibleChanged += OnShellVisibilityChanged;
        }
        if (IsVisible)
        {
            _visibleSince = DateTimeOffset.UtcNow;
            _readingTimer.Start();
        }
    }

    /// <summary>Show a finished jump's notice and start its clock (enhancement pack).</summary>
    /// <summary>
    /// Move the keyboard into the Arena page (hardening pack, F6). The
    /// web view's own child window is what actually takes focus; the
    /// control's Focus() is the supported way in, and a failure (the
    /// runtime hasn't started) says so rather than doing nothing.
    /// </summary>
    private void FocusArenaPage()
    {
        if (!_webReady || Browser.CoreWebView2 is null)
        {
            SetStatus("The page isn't ready yet");
            return;
        }
        // The WPF control's Focus() is what moves keyboard focus into the
        // web content; CoreWebView2 itself has no Focus method (that
        // lives on CoreWebView2Controller.MoveFocus, which the WPF
        // wrapper does not expose). A refusal is worth saying out loud
        // rather than leaving the key silently doing nothing.
        try
        {
            if (!Browser.Focus())
                _log.Warn("Focusing the page was refused (the host window may not be active)");
        }
        catch (Exception ex)
        {
            _log.Warn($"Focusing the page failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Copy the status bar's text (hardening pack, Ctrl+Shift+S): the
    /// left segment and the right segment, when one is showing. Uses the
    /// same clipboard handling as every other copy in the shell.
    /// </summary>
    private void CopyStatusLine()
    {
        var left = StatusText.Text ?? "";
        var right = StatusRight.Text ?? "";
        var text = string.IsNullOrWhiteSpace(right) ? left : $"{left} — {right}";
        if (string.IsNullOrWhiteSpace(text))
        {
            SetStatus("There's nothing in the status bar to copy");
            return;
        }
        try
        {
            System.Windows.Clipboard.SetText(text);
            SetStatus("Status line copied");
        }
        catch (Exception ex)
        {
            _log.Warn($"Status line copy failed: {ex.Message}");
            SetStatus("Copying to the clipboard failed — try again.");
        }
    }

    private void ShowArrivalNotice(ArenaMode mode)
    {
        SetStatus(ArrivalNotice.ForMode(mode));
        _arrivalTimer.Stop();
        _arrivalTimer.Interval = ArrivalNotice.DisplayDuration;
        _arrivalTimer.Tick -= OnArrivalTimerTick;
        _arrivalTimer.Tick += OnArrivalTimerTick;
        _arrivalTimer.Start();
    }

    /// <summary>The notice has had its few seconds: put the ordinary status back, unless something newer has spoken.</summary>
    private void OnArrivalTimerTick(object? sender, EventArgs e)
    {
        _arrivalTimer.Stop();
        if (StatusText.Text.StartsWith("Arrived at ", StringComparison.Ordinal))
            SetStatus("Ready");
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnThemeChanged(sender, e)));
            return;
        }
        ApplyDarkTitleBar();
        // Every live tab view re-syncs its pre-load background, not
        // just the visible one — a background tab switched to later
        // must not flash the old palette while it repaints.
        foreach (var view in _views.Values)
            view.Control.DefaultBackgroundColor = ThemeManager.BrowserBackground;
    }

    /// <summary>
    /// The window icon is set in code, never from a XAML attribute: v0.1.0
    /// crashed at startup because XAML's Icon="arena.ico" needed the file as
    /// a pack resource and it was only the exe's Win32 icon. Any failure
    /// here is cosmetic and must never take the app down.
    /// </summary>
    private void SetWindowIcon()
    {
        try
        {
            Icon = new BitmapImage(new Uri("pack://application:,,,/arena.ico"));
            return;
        }
        catch (Exception ex)
        {
            _log.Warn($"Pack icon failed, falling back to exe icon: {ex.Message}");
        }
        try
        {
            var handle = System.Drawing.Icon.ExtractAssociatedIcon(
                Environment.ProcessPath ?? "")?.Handle;
            if (handle is { } h && h != IntPtr.Zero)
            {
                Icon = Imaging.CreateBitmapSourceFromHIcon(
                    h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Exe icon fallback failed: {ex.Message}");
        }
    }

    // ───────────────────────── lifecycle ─────────────────────────

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyDarkTitleBar();
        // S8 #73: the window is up — the first startup milestone.
        _startupClock?.MarkWindowShown();
        try
        {
            _taskbar = new TaskbarProgress(new WindowInteropHelper(this).Handle, _log);
        }
        catch (Exception ex) { _log.Warn($"Taskbar progress init failed: {ex.Message}"); }
        // User shortcuts and the idle watchdog are independent of the web
        // view, so they start even on a locked launch: the unlock path
        // restarts the watchdog from the unlock itself.
        SyncIdleLockTimer();
        // S7 #64: locked at start (background launch) — the web view
        // does not initialize, let alone navigate, until unlock. The
        // deferred work runs in OnAppUnlocked.
        if (_isLocked)
        {
            _initDeferred = true;
            _log.Info("App lock is on — web view initialization waits for unlock");
            return;
        }
        await InitWebViewAsync();
        // S8 #72: safe mode skips the automatic update check.
        MaybeAutoCheckForUpdates();
    }

    /// <summary>Started via --background: create the window, then park it in the tray.</summary>
    public void StartHidden()
    {
        Show();
        HideToTray(showBalloon: false);
    }

    public void ShowFromTray()
    {
        // S7 #64: while locked, "show the window" means the lock
        // screen — the main window (and its page) stays hidden.
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        _tray.OnShown();
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Focus();
        // S11: an intent that queued (behind the lock, or behind a
        // hidden cold start) applies once the window is actually up.
        DrainPendingIntent();
    }

    /// <summary>
    /// Apply the queued launch intent, if any (S11 #99/#100). The
    /// queue is single-slot last-wins and Take clears it first, so
    /// the re-entry through ApplyLaunchIntentNow → ShowFromTray
    /// finds an empty queue and stops.
    /// </summary>
    private void DrainPendingIntent()
    {
        if (_pendingIntents.Take() is not { } queued)
            return;
        _log.Info($"Applying the queued launch intent: {DescribeIntent(queued)}");
        ApplyLaunchIntentNow(queued);
    }

    /// <summary>
    /// File a launch intent away without acting on it or showing
    /// anything (S11): a cold start that begins hidden in the tray
    /// must not pop the lock screen or a window at sign-in (the S7
    /// hidden-start contract) — the intent applies at the first real
    /// show (or right after unlock, via the same drain).
    /// </summary>
    public void QueueLaunchIntent(LaunchIntent intent)
    {
        _pendingIntents.Offer(intent);
        _log.Info($"Launch intent queued for the first show: {DescribeIntent(intent)}");
    }

    private void HideToTray(bool showBalloon)
    {
        Hide();
        _tray.OnHidden(showBalloon);
        // S7 #64 trigger (c): hiding to the tray locks the app when
        // the sub-setting is on (it is by default). No lock UI yet —
        // it appears when the user next asks for the window.
        if (!_isLocked && _settings.AppLockOnTrayHide && AppLock.IsLockActive(_settings))
            EngageLock(presentUi: false);
    }

    // ── tray delegates (v0.8.0, S4 #32): the tray menu's window actions.
    // Each shows the window first where the action needs a visible
    // owner, then runs the exact handler the ⋯ menu uses — no
    // duplicated logic behind the tray's back.

    private void OpenDownloadsFromTray()
    {
        // S7 #64: the Downloads window is behind the lock too.
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        ShowFromTray();
        OnDownloads(this, new RoutedEventArgs());
    }

    private void OnBattleLab(object sender, RoutedEventArgs e)
    {
        // One item, two states: open the pane, or close it if it is
        // already on screen. The label follows (RefreshBattleLabItem).
        if (SidePaneShowing)
            HideSidePane();
        else
            OpenBattleLabPane();
    }

    /// <summary>Open Battle Lab from the tray — behind the lock like every other window (S7 #64).</summary>
    private void OpenBattleLabFromTray()
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        ShowFromTray();
        OpenBattleLabPane();
    }

    /// <summary>
    /// Battle Lab (v0.8.0): a side pane of THIS window, not a window of
    /// its own. Copying a prompt still brings the page the Lab picked
    /// forward (see <see cref="OpenBattleWithCopiedPrompt"/>), so the
    /// two-ways-at-once promise is now literal: the page and the Lab are
    /// side by side in one window. Every entry point — the ⋯ menu, the
    /// tray, --battle-lab and arenadesktop://battle-lab — lands here.
    /// </summary>
    public void OpenBattleLabPane()
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        // Simple Mode: every door (menu, tray, key, CLI, link) lands
        // here, so this one check retires the Lab completely.
        if (!SimpleModePolicy.AllowsBattleLab(_settings.SimpleMode))
        {
            SetStatus("Battle Lab is hidden in Simple Mode — turn Simple Mode off in Settings → Behavior to bring it back");
            return;
        }
        ShowSidePane();
    }

    /// <summary>
    /// Simple Mode, applied to the live shell: the Battle Lab, prompt
    /// pad and command palette items leave the ⋯ menu, and anything
    /// already open closes. Runs at startup (the persisted setting is
    /// respected from the first frame) and again when Settings is OK'd.
    /// The tray reads the same setting live on every menu open, and the
    /// open-methods above refuse while it is on, so the keyboard
    /// shortcuts (Ctrl+Shift+B, Ctrl+Shift+P, Ctrl+K) — which all route
    /// through those methods — are disabled by the same rule.
    /// </summary>
    private void ApplySimpleMode()
    {
        var simple = _settings.SimpleMode;
        var visibility = simple ? Visibility.Collapsed : Visibility.Visible;
        BattleLabItem.Visibility = visibility;
        PromptPadItem.Visibility = visibility;
        CommandPaletteItem.Visibility = visibility;
        BattleNextQueuedItem.Visibility = visibility;
        if (simple)
        {
            if (SidePaneShowing)
                HideSidePane();
            if (_promptPadWindow is not null)
            {
                _promptPadWindow.Close();
                _promptPadWindow = null;
            }
        }
    }

    /// <summary>
    /// Open the Battle Lab pane. When the window is too narrow to hold
    /// both panes at their floors it widens first rather than squeezing
    /// the page — SplitWorkspace owns that arithmetic and refuses the
    /// split outright below its minimum.
    /// </summary>
    public void ShowSidePane()
    {
        if (_battleLab is null)
        {
            // The Lab reads the clipboard lifetime from the live
            // settings, so a change made in Settings applies the next
            // time it is built.
            _battleLab = new BattleLabView(_log, OpenBattleWithCopiedPrompt, _settings);
            _battleLab.CloseRequested += (_, _) => HideSidePane();
            SidePaneHost.Children.Add(_battleLab);
        }
        if (!SplitWorkspace.CanSplit(ContentSplit.ActualWidth))
            WidenForSidePane();
        _sidePaneOpen = true;
        // A window too narrow even after widening keeps the single-pane
        // promise: say so instead of showing two slivers.
        if (!SplitWorkspace.CanSplit(ContentSplit.ActualWidth))
        {
            _sidePaneOpen = false;
            RefreshBattleLabItem();
            SetStatus("Battle Lab needs a wider window — enlarge it and try again");
            return;
        }
        ApplySidePaneWidth();
        ShellTextScaling.Apply(_battleLab, _settings.ShellFontScale);
        RefreshBattleLabItem();
        _log.Info("Battle Lab opened in the side pane");
    }

    /// <summary>Close the Lab pane and give the page its full width back (the control and its state are kept).</summary>
    public void HideSidePane()
    {
        if (!_sidePaneOpen)
            return;
        _sidePaneOpen = false;
        ApplySidePaneWidth();
        RefreshBattleLabItem();
        Browser.Focus();
        SetStatus("Battle Lab closed");
    }

    /// <summary>Whether the Lab pane is on screen. One answer, used by every caller — including the field pass.</summary>
    public bool SidePaneOpen => SidePaneShowing;

    /// <summary>
    /// True only when the Lab is actually on screen. The pane can be open
    /// by intent and still hidden — a window shrunk below the split floor
    /// keeps the Lab loaded but gives the page the width — and the menu
    /// must not claim "Hide" for something the user cannot see.
    /// </summary>
    private bool SidePaneShowing => _sidePaneOpen && SidePane.Visibility == Visibility.Visible;

    /// <summary>The ⋯ item names the action it will perform: show the pane, or hide the one on screen.</summary>
    private void RefreshBattleLabItem()
    {
        // MenuItem.Header is an object; the automation name is a string.
        var label = SidePaneShowing ? "Hide Battle Lab pane" : "Show Battle Lab pane";
        BattleLabItem.Header = label;
        System.Windows.Automation.AutomationProperties.SetName(BattleLabItem, label);
    }

    /// <summary>
    /// Put the split in its current state: the remembered (or default)
    /// pane width, clamped by Core so the page keeps its floor, and the
    /// columns collapsed to nothing when the pane is closed so the page
    /// gets the whole width rather than a dead gutter.
    /// </summary>
    private void ApplySidePaneWidth()
    {
        if (!_sidePaneOpen)
        {
            PageColumn.Width = new GridLength(1, GridUnitType.Star);
            PaneSplitterColumn.Width = new GridLength(0);
            PaneColumn.Width = new GridLength(0);
            PaneSplitter.Visibility = Visibility.Collapsed;
            SidePane.Visibility = Visibility.Collapsed;
            return;
        }
        var paneWidth = SplitWorkspace.ResolvePaneWidth(ContentSplit.ActualWidth, _paneWidthRemembered);
        if (paneWidth <= 0)
        {
            _sidePaneOpen = false;
            SetStatus("Battle Lab needs a wider window — enlarge it and try again");
            return;
        }
        PaneSplitter.Visibility = Visibility.Visible;
        SidePane.Visibility = Visibility.Visible;
        PaneSplitterColumn.Width = new GridLength(SplitWorkspace.SplitterWidth);
        PaneColumn.Width = new GridLength(paneWidth, GridUnitType.Pixel);
        PageColumn.Width = new GridLength(1, GridUnitType.Star);
        _battleLab?.ApplyArrangement(paneWidth);
    }

    /// <summary>
    /// Widening for the pane: grow the window by however much the split
    /// is short, up to the screen it is on. The user asked for the Lab,
    /// so it is better to give them room than to refuse on a window they
    /// simply had not sized for two panes yet.
    /// </summary>
    private void WidenForSidePane()
    {
        var deficit = SplitWorkspace.MinSplitContentWidth - ContentSplit.ActualWidth;
        if (deficit <= 0 || WindowState != WindowState.Normal)
            return;
        var work = SystemParameters.WorkArea;
        var grown = Math.Min(Width + deficit + 12, work.Width);
        if (grown <= Width)
            return;
        Width = grown;
        UpdateLayout();
    }

    /// <summary>
    /// The splitter moved. The new width is the pane's, clamped by Core
    /// and remembered so reopening the pane comes back to it — this is
    /// the only place the remembered width changes.
    /// </summary>
    private void OnPaneSplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!_sidePaneOpen || PaneColumn.Width.GridUnitType != GridUnitType.Pixel)
            return;
        var wanted = PaneColumn.Width.Value;
        _paneWidthRemembered = wanted;
        ApplySidePaneWidth();
        _battleLab?.ApplyArrangement(PaneColumn.Width.Value);
    }

    /// <summary>Keep the split legal as the window resizes: the page never drops below its floor, and the Lab reflows.</summary>
    private void OnContentSplitSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_sidePaneOpen)
            return;
        var paneWidth = SplitWorkspace.ResolvePaneWidth(e.NewSize.Width, _paneWidthRemembered);
        if (paneWidth <= 0)
        {
            // Too narrow to hold both: keep the Lab loaded but hand the
            // page the width, rather than showing two unusable columns.
            PaneSplitter.Visibility = Visibility.Collapsed;
            SidePane.Visibility = Visibility.Collapsed;
            PaneSplitterColumn.Width = new GridLength(0);
            PaneColumn.Width = new GridLength(0);
            PageColumn.Width = new GridLength(1, GridUnitType.Star);
            RefreshBattleLabItem();
            return;
        }
        PaneSplitter.Visibility = Visibility.Visible;
        SidePane.Visibility = Visibility.Visible;
        PaneSplitterColumn.Width = new GridLength(SplitWorkspace.SplitterWidth);
        PaneColumn.Width = new GridLength(paneWidth, GridUnitType.Pixel);
        _battleLab?.ApplyArrangement(paneWidth);
        RefreshBattleLabItem();
    }

    // ───────────────────────── tabs (slice D1 + multi-view) ─────────────────────────
    // The Core TabSet is the durable model (persisted per profile).
    // Each tab owns a live WebView2 view (TabView) on the profile's
    // one shared environment, created lazily on first activation and
    // capped by Core's LRU bookkeeping: beyond TabSet.MaxLiveViews
    // the least-recently-used background view is disposed and its tab
    // falls back to a state tab (page reloads on next activation).
    // Browser always points at the ACTIVE tab's control.

    /// <summary>The shell UI culture for externalized strings (slice D4).</summary>
    private string UiCulture =>
        ShellStrings.ResolveCulture(_settings.UiLanguage, System.Globalization.CultureInfo.CurrentUICulture.Name);

    private TabSet Tabs
    {
        get
        {
            var id = _settings.ActiveProfileId;
            if (!_settings.OpenTabsByProfile.TryGetValue(id, out var set) || set is null)
            {
                set = new TabSet();
                _settings.OpenTabsByProfile[id] = set;
            }
            return set;
        }
    }

    private bool _switchingTab;

    private void EnsureInitialTab()
    {
        if (Tabs.Tabs.Count == 0)
            Tabs.Open(_settings.ActiveLastUrl ?? UrlPolicy.HomeUrl);
    }

    /// <summary>
    /// Create a tab's view control (no core yet — that is ensured
    /// against the shared environment when the tab is shown) and
    /// register it with Core's live-view bookkeeping, disposing the
    /// evicted least-recently-used background view when the cap is
    /// exceeded. The control is NOT placed in the window here; the
    /// caller puts the active tab's control into WebFocusRing.
    /// </summary>
    private TabView CreateTabView(BrowserTab tab)
    {
        var control = new Microsoft.Web.WebView2.Wpf.WebView2
        {
            DefaultBackgroundColor = ThemeManager.BrowserBackground,
        };
        System.Windows.Automation.AutomationProperties.SetName(control, "Arena web content");
        // S6 #58 focus ring: named handlers, re-attached per control.
        control.GotKeyboardFocus += OnBrowserGotKeyboardFocus;
        control.LostKeyboardFocus += OnBrowserLostKeyboardFocus;
        control.ZoomFactorChanged += (s, _) =>
        {
            // The zoom label belongs to the visible page only.
            if (s is Microsoft.Web.WebView2.Wpf.WebView2 c && ReferenceEquals(c, Browser))
                ZoomLabel.Text = ZoomMath.FormatPercent(c.ZoomFactor);
        };
        var view = new TabView { TabId = tab.Id, Control = control };
        _views[tab.Id] = view;
        if (Tabs.RegisterLiveView(tab.Id) is { } evictId && _views.TryGetValue(evictId, out var evicted))
        {
            _log.Info($"Tab view cap reached: disposing the least-recently-used background view (tab '{evicted.TabId}')");
            DisposeTabView(evicted);
        }
        return view;
    }

    /// <summary>Dispose a tab's view and forget it in Core's bookkeeping. Never called on the active view by eviction (Core guarantees that); tab close disposes the active view only after activation has moved.</summary>
    private void DisposeTabView(TabView view)
    {
        _views.Remove(view.TabId);
        Tabs.UnregisterLiveView(view.TabId);
        if (ReferenceEquals(WebFocusRing.Child, view.Control))
            WebFocusRing.Child = null;
        try { view.Control.Dispose(); } catch { /* a dead view is why some callers are here */ }
    }

    /// <summary>The live view for a tab, or null when the tab is currently a state tab.</summary>
    private TabView? ViewForTab(string tabId) =>
        _views.TryGetValue(tabId, out var view) ? view : null;

    /// <summary>The live view owning a CoreWebView2 (event senders are cores), or null for the retry view / unknown cores.</summary>
    private TabView? ViewForCore(CoreWebView2? core) =>
        core is null ? null : _views.Values.FirstOrDefault(v => ReferenceEquals(v.Core, core));

    private bool IsActiveView(TabView? view) => view is not null && ReferenceEquals(view, _activeView);

    /// <summary>
    /// True when an event sender belongs to the active view — or to
    /// no tab view at all (the retry view), whose events have always
    /// driven the chrome. Chrome effects (status, overlay, titles)
    /// are gated on this; policy and durable-state effects are not.
    /// </summary>
    private bool SenderIsActive(object? sender) =>
        ViewForCore(sender as CoreWebView2) is not { } view || IsActiveView(view);

    /// <summary>
    /// Ensure a view's CoreWebView2 against the shared environment and
    /// wire it (the one WireView path — every tab gets identical
    /// settings and policy handlers by construction).
    /// </summary>
    private async Task EnsureTabViewCoreAsync(TabView view)
    {
        if (view.Core is not null || _env is null) return;
        await view.Control.EnsureCoreWebView2Async(_env);
        WireView(view);
        view.Control.ZoomFactor = EffectiveZoom();
        view.Ready = true;
    }

    /// <summary>
    /// Make a tab the visible one: swap its control into the focus
    /// ring, repoint Browser and the active-view mirrors, refresh the
    /// chrome from the incoming view, and — for a tab with no live
    /// view yet — create its view and navigate to its persisted URL.
    /// Background tabs' pages are never touched: they keep running.
    /// </summary>
    private async Task ShowActiveTabAsync()
    {
        var tab = Tabs.Active;
        if (tab is null) return;
        var view = ViewForTab(tab.Id) ?? CreateTabView(tab);
        _activeView = view;
        Browser = view.Control;
        if (!ReferenceEquals(WebFocusRing.Child, view.Control))
            WebFocusRing.Child = view.Control;
        _webReady = view.Ready;
        _pageTitle = tab.Title;
        _lastGoodUrl = view.LastGoodUrl;
        _micGrantedThisSession = view.MicGrantedThisSession;
        RefreshChromeFromActiveView();
        if (view.Core is null)
        {
            // No environment yet (locked launch, or init still in
            // flight): InitWebViewAsync creates the active view's
            // core with the full startup resolution when it runs.
            if (_env is null) return;
            _switchingTab = true;
            try
            {
                await EnsureTabViewCoreAsync(view);
                _webReady = view.Ready;
                view.Core?.Navigate(tab.Url);
            }
            catch (Exception ex)
            {
                _log.Warn($"Tab view init failed: {ex.GetType().Name}: {ex.Message}");
                ShowOverlay(
                    "Arena could not start",
                    $"Something went wrong starting the web view ({ex.Message}). " +
                    $"The log at {AppPaths.LogPath} has the details.",
                    "Retry", null);
            }
            finally { _switchingTab = false; }
        }
    }

    /// <summary>Repaint the window chrome (address, titles, nav buttons, zoom, overlay) from the active view's current state.</summary>
    private void RefreshChromeFromActiveView()
    {
        var view = _activeView;
        var src = view?.Control.Source?.ToString() ?? "";
        AddressText.Text = Uri.TryCreate(src, UriKind.Absolute, out var u) ? u.Host : src;
        TitleText.Text = string.IsNullOrWhiteSpace(_pageTitle) ? "Arena" : _pageTitle;
        ApplyWindowTitle();
        if (view is not null && view.Ready)
        {
            Overlay.Visibility = Visibility.Collapsed;
            ZoomLabel.Text = ZoomMath.FormatPercent(view.Control.ZoomFactor);
        }
        UpdateNavButtons();
    }

    private void RefreshTabStrip()
    {
        TabItems.Items.Clear();
        foreach (var tab in Tabs.Tabs)
        {
            var isActive = tab.Id == Tabs.ActiveTabId;
            var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            var button = new Button
            {
                Content = tab.DisplayTitle.Length > 28 ? tab.DisplayTitle[..27] + "…" : tab.DisplayTitle,
                Tag = tab.Id,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = new Thickness(2, 2, 0, 2),
                ToolTip = tab.DisplayTitle,
            };
            button.Click += OnTabClicked;
            System.Windows.Automation.AutomationProperties.SetName(button, $"Tab: {tab.DisplayTitle}");
            panel.Children.Add(button);
            var close = new Button { Content = "×", Tag = tab.Id, Width = 20, Margin = new Thickness(0, 2, 2, 2), ToolTip = ShellStrings.Get(UiCulture, "tab.close.tip") };
            close.Click += OnTabCloseClicked;
            System.Windows.Automation.AutomationProperties.SetName(close, $"Close tab {tab.DisplayTitle}");
            panel.Children.Add(close);
            TabItems.Items.Add(panel);
        }
    }

    /// <summary>Copy the ACTIVE view's current page into its tab (the wrapper most callers mean).</summary>
    private void SyncActiveTabFromPage() => SyncTabFromView(_activeView);

    /// <summary>
    /// Copy one view's current page (URL + title) into its tab and
    /// persist when anything changed. Runs for background views too —
    /// a background tab's strip entry must name the page it is
    /// actually on — but never while a switch is mid-flight.
    /// </summary>
    private void SyncTabFromView(TabView? view)
    {
        if (_switchingTab || view is null || !view.Ready) return;
        var tab = Tabs.Tabs.FirstOrDefault(t => t.Id == view.TabId);
        if (tab is null) return;
        var src = view.Control.Source?.ToString() ?? "";
        var changed = false;
        if (src.Length > 0 && UrlPolicy.ClassifyNavigation(src) == LinkDisposition.InApp && tab.Url != src)
        {
            tab.Url = src;
            changed = true;
        }
        var title = view.Core?.DocumentTitle ?? "";
        if (title.Length > 0 && tab.Title != title)
        {
            tab.Title = title;
            changed = true;
        }
        if (changed)
        {
            RefreshTabStrip();
            SaveSettings();
        }
    }

    private void SwitchToTab(string tabId)
    {
        SyncActiveTabFromPage();
        if (!Tabs.Activate(tabId)) return;
        RefreshTabStrip();
        SaveSettings();
        _ = ShowActiveTabAsync();
    }

    private void OnTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string id }) SwitchToTab(id);
    }

    private void OnTabCloseClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string id }) CloseTab(id);
    }

    private void OnNewTab(object sender, RoutedEventArgs e) => OpenNewTab();

    private void OpenNewTab()
    {
        SyncActiveTabFromPage();
        Tabs.Open(UrlPolicy.HomeUrl);
        RefreshTabStrip();
        SaveSettings();
        _ = ShowActiveTabAsync();
        SetStatus(ShellStrings.Get(UiCulture, "status.newtab"));
    }

    private void CloseActiveTab()
    {
        if (Tabs.Active is { } active) CloseTab(active.Id);
    }

    private void CloseTab(string tabId)
    {
        SyncActiveTabFromPage();
        var closing = ViewForTab(tabId);
        var wasActive = Tabs.ActiveTabId == tabId;
        var next = Tabs.Close(tabId);
        if (next is null)
            next = Tabs.Open(UrlPolicy.HomeUrl);
        // The closed tab's view dies with it (Tabs.Close already
        // forgot it in the live-view bookkeeping; DisposeTabView's
        // own unregister is then a no-op). A reopened tab gets a
        // fresh view at its persisted URL.
        if (closing is not null)
            DisposeTabView(closing);
        RefreshTabStrip();
        SaveSettings();
        if (wasActive)
            _ = ShowActiveTabAsync();
    }

    private bool ReopenClosedTab()
    {
        var tab = Tabs.ReopenClosed();
        if (tab is null) return false;
        RefreshTabStrip();
        SaveSettings();
        _ = ShowActiveTabAsync();
        return true;
    }

    private void OnFieldPass(object sender, RoutedEventArgs e) => OpenFieldPassWindow();

    private void OnProviders(object sender, RoutedEventArgs e) => OpenProvidersWindow();

    private void OnCompare(object sender, RoutedEventArgs e) => OpenCompareWindow();

    private void OnGit(object sender, RoutedEventArgs e) => OpenGitWindow();

    private void OnLibrary(object sender, RoutedEventArgs e) => OpenLibraryWindow();

    private void OnNotifications(object sender, RoutedEventArgs e) => OpenNotificationsWindow();

    private NotificationStore? _notificationStore;

    /// <summary>The notification centre store, loaded on first use (slice D3).</summary>
    internal NotificationStore Notifications => _notificationStore ??= NotificationStore.Load(AppPaths.NotificationsPath);

    /// <summary>
    /// Record a notification-centre entry (and a balloon when the
    /// window is hidden and the category is not muted). Producers:
    /// downloads, terminal/git tasks, scratch comparisons, updates.
    /// </summary>
    internal void RecordNotification(NotificationCategory category, string title, string body)
    {
        try
        {
            if (!NotificationStore.IsCategoryEnabled(_settings.MutedNotificationCategories, category))
                return;
            Notifications.Add(category, title, body);
            if (!IsVisible && !_isLocked)
                _tray.ShowNotification(title, body);
        }
        catch (Exception ex) { _log.Warn($"Notification record failed: {ex.Message}"); }
    }

    private NotificationsWindow? _notificationsWindow;

    private void OpenNotificationsWindow()
    {
        if (_notificationsWindow is not null) { _notificationsWindow.Activate(); return; }
        _notificationsWindow = new NotificationsWindow(Notifications, _settings, () => FlushSettings()) { Owner = this };
        _notificationsWindow.Closed += (_, _) => _notificationsWindow = null;
        _notificationsWindow.Show();
    }

    private LibraryWindow? _libraryWindow;

    private void OpenLibraryWindow()
    {
        if (_libraryWindow is not null) { _libraryWindow.Activate(); return; }
        _libraryWindow = new LibraryWindow(_log) { Owner = this };
        _libraryWindow.Closed += (_, _) => _libraryWindow = null;
        _libraryWindow.Show();
    }

    private void OnTerminal(object sender, RoutedEventArgs e) => OpenTerminalWindow();

    private ProcessRunner? _processRunner;
    private ProcessRunner Processes => _processRunner ??= new ProcessRunner();

    private GitWindow? _gitWindow;

    private void OpenGitWindow()
    {
        if (_gitWindow is not null) { _gitWindow.Activate(); return; }
        _gitWindow = new GitWindow(_settings, Processes, _log, () => FlushSettings(),
            summary => { SetStatus(summary); RecordNotification(NotificationCategory.Agent, "Git", summary); }) { Owner = this };
        _gitWindow.Closed += (_, _) => _gitWindow = null;
        _gitWindow.Show();
    }

    /// <summary>Run a user script command (slice D5) in the terminal, in its folder or the project folder.</summary>
    private void RunScriptCommand(string paletteId)
    {
        if (ScriptCommandCatalog.ForPaletteId(_settings.ScriptCommands, paletteId) is not { } script)
        {
            SetStatus("That script command no longer exists.");
            return;
        }
        OpenTerminalWindow();
        _terminalWindow?.RunExternalCommand(script.Command, script.WorkingFolder ?? _settings.ProjectFolder);
    }

    private void OnScripts(object sender, RoutedEventArgs e) => OpenScriptsWindow();

    private ScriptsWindow? _scriptsWindow;

    private void OpenScriptsWindow()
    {
        if (_scriptsWindow is not null) { _scriptsWindow.Activate(); return; }
        _scriptsWindow = new ScriptsWindow(_settings, () => FlushSettings()) { Owner = this };
        _scriptsWindow.Closed += (_, _) => _scriptsWindow = null;
        _scriptsWindow.Show();
    }

    private void OnProfileBackup(object sender, RoutedEventArgs e) => CreateProfileBackup();

    private void OnProfileRestore(object sender, RoutedEventArgs e) => RestoreProfileBackup();

    /// <summary>Encrypted profile backup (slice E): settings + profile metadata, never cookies.</summary>
    private void CreateProfileBackup()
    {
        var prompt = new PasswordPromptWindow(
            "Choose a passphrase for the profile backup. The backup holds your settings and profile preferences — never cookies or sign-ins (Windows binds those to this PC and user, so they cannot be restored from a file).",
            confirm: true, minLength: 8) { Owner = this };
        if (FocusReturn.ShowDialog(prompt) != true) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "arenadesktop-profile-backup.txt",
            Filter = "ArenaDesktop profile backup (*.txt)|*.txt",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, ProfileBackup.Create(_settings, prompt.Password));
            Audit(AuditLog.BackupCreated, Path.GetFileName(dialog.FileName));
            SetStatus("Profile backup written (settings + profile preferences; no sign-ins).");
        }
        catch (Exception ex) { SetStatus($"Profile backup failed: {ex.Message}"); }
    }

    private void RestoreProfileBackup()
    {
        var open = new Microsoft.Win32.OpenFileDialog { Filter = "ArenaDesktop profile backup (*.txt)|*.txt|All files (*.*)|*.*" };
        if (open.ShowDialog(this) != true) return;
        string text;
        try { text = File.ReadAllText(open.FileName); }
        catch (Exception ex) { SetStatus($"Could not read that file: {ex.Message}"); return; }
        if (!ProfileBackup.IsBackup(text)) { SetStatus("That file is not an ArenaDesktop profile backup."); return; }
        var prompt = new PasswordPromptWindow("Enter the backup's passphrase.", confirm: false) { Owner = this };
        if (FocusReturn.ShowDialog(prompt) != true) return;
        if (!ProfileBackup.TryRead(text, prompt.Password, out var payload, out var error) || payload is null)
        {
            SetStatus(error ?? "The backup could not be read.");
            return;
        }
        if (!SettingsStore.TryImport(payload.SettingsJson, out var restored, out var importError) || restored is null)
        {
            SetStatus(importError ?? "The backup's settings could not be read.");
            return;
        }
        var preview = SettingsRestorePreview.Compare(_settings, restored);
        var confirm = System.Windows.MessageBox.Show(this,
            $"Restore this backup? It was made {payload.CreatedUtc.LocalDateTime:yyyy-MM-dd HH:mm} and covers {payload.Profiles.Count} profile(s).\n\n{preview.Summary}\n\nSign-ins are not in the backup and are not touched. The app restarts after restoring.",
            "Restore profile backup", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        restored.Sanitized();
        SettingsStore.Save(AppPaths.SettingsPath, restored);
        Audit(AuditLog.BackupRestored, Path.GetFileName(open.FileName));
        SetStatus("Backup restored — restarting ArenaDesktop…");
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                Process.Start(new ProcessStartInfo("cmd.exe", $"/c timeout /t 2 /nobreak > NUL & start \"\" \"{exe}\"")
                { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        }
        catch (Exception ex) { _log.Warn($"Post-restore relaunch failed: {ex.Message}"); }
        ExitApp();
    }

    private TerminalWindow? _terminalWindow;

    private void OpenTerminalWindow()
    {
        if (_terminalWindow is not null) { _terminalWindow.Activate(); return; }
        _terminalWindow = new TerminalWindow(Processes, () => _settings.ProjectFolder, _log,
            summary => { SetStatus(summary); RecordNotification(NotificationCategory.Agent, "Terminal", summary); }) { Owner = this };
        _terminalWindow.Closed += (_, _) => _terminalWindow = null;
        _terminalWindow.Show();
    }

    private CompareWindow? _compareWindow;

    private void OpenCompareWindow()
    {
        if (_compareWindow is not null) { _compareWindow.Activate(); return; }
        _compareWindow = new CompareWindow(_settings, ApiKeys, _log,
            summary => RecordNotification(NotificationCategory.Battle, "Scratch comparison", summary)) { Owner = this };
        _compareWindow.Closed += (_, _) => _compareWindow = null;
        _compareWindow.Show();
    }

    private ApiKeyVault? _apiKeyVault;

    /// <summary>The BYOK key vault, loaded on first use. DPAPI on this machine; keys never enter settings.</summary>
    private ApiKeyVault ApiKeys => _apiKeyVault ??= ApiKeyVault.Load(AppPaths.ApiKeysPath, new DpapiSecretProtector());

    private ProvidersWindow? _providersWindow;

    private void OpenProvidersWindow()
    {
        if (_providersWindow is not null) { _providersWindow.Activate(); return; }
        _providersWindow = new ProvidersWindow(_settings, ApiKeys, () => FlushSettings(), _log) { Owner = this };
        _providersWindow.Closed += (_, _) => _providersWindow = null;
        _providersWindow.Show();
    }

    /// <summary>Open the Field pass from a launch intent — behind the lock like every other window (S7 #64).</summary>
    private void OpenFieldPassFromLaunch()
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        ShowFromTray();
        OpenFieldPassWindow();
    }

    /// <summary>
    /// The field pass (v0.2.0): a single modeless window, like Battle
    /// Lab — its "Open feature" buttons open Settings / Battle Lab /
    /// Downloads while the pass stays open. The open-target callback
    /// dispatches the very handlers the ⋯ menu uses.
    /// </summary>
    public void OpenFieldPassWindow()
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        if (_fieldPassWindow is not null)
        {
            _fieldPassWindow.Activate();
            return;
        }
        var window = new FieldPassWindow(_log, OpenFieldPassTarget,
            $"{typeof(App).Assembly.GetName().Version}") { Owner = this };
        window.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(window);
        ShellTextScaling.Apply(window, _settings.ShellFontScale);
        window.Closed += (_, _) => _fieldPassWindow = null;
        _fieldPassWindow = window;
        window.Show();
    }

    /// <summary>A field-pass check's "Open feature" button: the ⋯ menu's own open commands, nothing new.</summary>
    private void OpenFieldPassTarget(FieldPassTarget target)
    {
        switch (target)
        {
            case FieldPassTarget.Settings:
                OpenSettings();
                break;
            case FieldPassTarget.BattleLab:
                OpenBattleLabPane();
                break;
            case FieldPassTarget.Downloads:
                OnDownloads(this, new RoutedEventArgs());
                break;
        }
    }

    private void OnPromptPad(object sender, RoutedEventArgs e) => OpenPromptPadWindow();

    /// <summary>
    /// The prompt pad (v0.9.0): one modeless window, behind the app lock
    /// like every other surface (S7 #64). The ⋯ menu, the tray,
    /// Ctrl+Shift+P, <c>--prompt-pad</c> and an
    /// <c>arenadesktop://prompt-pad</c> link all land here, so there is
    /// only ever one pad.
    /// </summary>
    public void OpenPromptPadWindow()
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        if (!SimpleModePolicy.AllowsPromptPad(_settings.SimpleMode))
        {
            SetStatus("The prompt pad is hidden in Simple Mode — turn Simple Mode off in Settings → Behavior to bring it back");
            return;
        }
        ShowFromTray();
        if (_promptPadWindow is not null)
        {
            // It may be hidden because the app locked while it was open
            // (see PresentLockWindow); showing it again returns the text
            // the user left in the box.
            if (!_promptPadWindow.IsVisible)
                _promptPadWindow.Show();
            _promptPadWindow.Activate();
            return;
        }
        var window = new PromptPadWindow(_log, OnPromptPadCopied, PadKeepPrompt) { Owner = this };
        window.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(window);
        ShellTextScaling.Apply(window, _settings.ShellFontScale);
        window.Closed += (_, _) =>
        {
            _promptPadWindow = null;
            _promptPadHiddenForLock = false;
        };
        _promptPadWindow = window;
        window.Show();
    }

    private void OnCommandPalette(object sender, RoutedEventArgs e) => OpenCommandPaletteWindow();

    /// <summary>
    /// The command palette (v0.10.0). Ctrl+K, the ⋯ menu, the tray,
    /// <c>--palette</c> and an <c>arenadesktop://palette</c> link all land
    /// here. Behind the app lock like every other surface (S7 #64), and it
    /// runs nothing itself: the chosen id comes back and goes through
    /// <see cref="ExecutePaletteCommand"/> once the dialog has closed, so a
    /// command that opens another window cannot do it while this one is
    /// still modal.
    /// </summary>
    public void OpenCommandPaletteWindow()
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        // Simple Mode disables the palette entirely — Ctrl+K, the ⋯
        // menu, the tray, --palette and arenadesktop://palette all
        // land here, so this one check covers every door. Unlike the
        // Lab and the pad there is no status line: the palette is a
        // transient launcher, and silence is the honest "off".
        if (!SimpleModePolicy.AllowsCommandPalette(_settings.SimpleMode))
            return;
        ShowFromTray();
        var dialog = new CommandPaletteWindow(_settings, IsPaletteCommandAvailable, ScriptCommandCatalog.ToPaletteCommands(_settings.ScriptCommands)) { Owner = this };
        dialog.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(dialog);
        // S5: transient shell windows follow the text scale too.
        ShellTextScaling.Apply(dialog, _settings.ShellFontScale);
        // S6 #56: focus returns to the invoker when the palette closes.
        FocusReturn.ShowDialog(dialog);
        if (dialog.SelectedCommandId is { } id)
            ExecutePaletteCommand(id);
    }

    /// <summary>
    /// Run an argumented palette query (v0.14.0). Every branch goes through the
    /// same door the equivalent menu item uses — the zoom goes through the web
    /// view's zoom, the profile through the existing switch-and-restart, the
    /// mode through the mode registry — so the palette is still only a second
    /// way to do things the app already does. The argument is never logged:
    /// "find cables" is the user's text, not the app's business.
    /// </summary>
    private void RunPaletteArgument(PaletteQuery query)
    {
        switch (query.Kind)
        {
            case PaletteArgumentKind.Zoom:
                if (!_webReady)
                {
                    SetStatus("The page isn't ready yet — zoom applies once it has loaded.");
                    return;
                }
                if (!int.TryParse(query.Argument, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var percent))
                    return;
                Browser.ZoomFactor = Math.Clamp(
                    percent / 100.0,
                    ZoomMath.MinFor(_settings.ExtendedZoomRange),
                    ZoomMath.MaxFor(_settings.ExtendedZoomRange));
                SetStatus(ZoomMath.Report(Browser.ZoomFactor, atLimit: false, _settings.ExtendedZoomRange));
                break;
            case PaletteArgumentKind.Find:
                ShowFindBar();
                FindTextBox.Text = query.Argument;
                FindTextBox.SelectAll();
                break;
            case PaletteArgumentKind.Profile:
                // The menu's own path: it clones, flushes and restarts.
                SwitchToProfileFromMenu(query.Argument);
                break;
            case PaletteArgumentKind.Mode:
                NavigateArenaMode(query.Argument);
                break;
            case PaletteArgumentKind.Prompt:
                RunSavedPrompt(query.Argument);
                break;
        }
        _log.Info($"Palette argument: {query.Kind}");
    }

    /// <summary>
    /// Which palette commands apply right now (v0.11.0). Two do not always:
    /// a named zoom level that the active range cannot hold, and "Lock
    /// ArenaDesktop" before there is a lock to open. Hiding them is better
    /// than offering a command whose only outcome is a refusal.
    /// </summary>
    private bool IsPaletteCommandAvailable(PaletteCommand command)
    {
        if (!SimpleModePolicy.AllowsPaletteCommand(command.Id, _settings.SimpleMode))
            return false;
        if (CommandPalette.ZoomPresetFor(command.Id) is { } preset)
            return ZoomPresets.IsAvailable(preset, _settings.ExtendedZoomRange);
        return command.Id switch
        {
            "lock-now" => AppLock.IsLockActive(_settings),
            _ => true,
        };
    }

    /// <summary>
    /// Run one palette command by id. Every branch mirrors a menu item or
    /// a key handler that already existed — the palette is a second door
    /// onto those, never a second implementation, which is why nothing
    /// here reaches the page directly. <c>mode:</c> ids carry the mode to
    /// navigate to. An id nobody recognises is logged and ignored: a
    /// stale catalog entry must not close a window or move the page.
    /// </summary>
    private void ExecutePaletteCommand(string id)
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        // v0.14.0: an argumented palette row ("zoom 125", "find cables",
        // "profile Work", "mode side") — the palette reports an id, this runs it.
        if (PaletteArguments.FromId(id) is { } argumented)
        {
            RunPaletteArgument(argumented);
            return;
        }
        if (id.StartsWith(ScriptCommandCatalog.Prefix, StringComparison.Ordinal))
        {
            RunScriptCommand(id);
            return;
        }
        if (id.StartsWith(CommandPalette.ModePrefix, StringComparison.Ordinal))
        {
            NavigateArenaMode(id[CommandPalette.ModePrefix.Length..]);
            return;
        }
        if (CommandPalette.ZoomPresetFor(id) is { } preset)
        {
            ApplyZoomPreset(preset);
            return;
        }
        switch (id)
        {
            case "settings": OpenSettingsWindow(); break;
            case "downloads": OnDownloads(this, new RoutedEventArgs()); break;
            case "battle-lab-pane":
                if (SidePaneShowing)
                    HideSidePane();
                else
                    OpenBattleLabPane();
                break;
            case "prompt-pad": OpenPromptPadWindow(); break;
            case "battle-next-queue": RunNextQueuedPrompt(); break;
            case "field-pass": OpenFieldPassWindow(); break;
            case "providers": OpenProvidersWindow(); break;
            case "scratch-compare": OpenCompareWindow(); break;
            case "git-panel": OpenGitWindow(); break;
            case "library": OpenLibraryWindow(); break;
            case "notifications": OpenNotificationsWindow(); break;
            case "script-commands": OpenScriptsWindow(); break;
            case "profile-backup": CreateProfileBackup(); break;
            case "profile-restore": RestoreProfileBackup(); break;
            case "terminal": OpenTerminalWindow(); break;
            case "shortcuts": OnShortcuts(this, new RoutedEventArgs()); break;
            case "diagnostics": OnDiagnostics(this, new RoutedEventArgs()); break;
            case "session": OnSessionWindow(this, new RoutedEventArgs()); break;
            case "help": OnHelp(this, new RoutedEventArgs()); break;
            case "check-updates": OnCheckForUpdates(this, new RoutedEventArgs()); break;
            case "focus-mode": SetFocusMode(!_focusMode); break;
            case "always-on-top": OnTogglePin(this, new RoutedEventArgs()); break;
            case "layout-standard": SetShellLayout(ShellLayout.Standard); break;
            case "layout-compact": SetShellLayout(ShellLayout.CompactFocus); break;
            case "layout-left-rail": SetShellLayout(ShellLayout.LeftRail); break;
            case "layout-cycle": CycleShellLayout(); break;
            case "find": ShowFindBar(); break;
            case "back": OnBack(this, new RoutedEventArgs()); break;
            case "forward": OnForward(this, new RoutedEventArgs()); break;
            case "home": OnHome(this, new RoutedEventArgs()); break;
            case "reload": OnReload(this, new RoutedEventArgs()); break;
            case "restore-closed": OnRestoreClosedPage(this, new RoutedEventArgs()); break;
            case "zoom-in": StepZoom(up: true); break;
            case "zoom-out": StepZoom(up: false); break;
            case "print": OnPrint(this, new RoutedEventArgs()); break;
            case "save-as-pdf": OnSaveAsPdf(this, new RoutedEventArgs()); break;
            case "copy-address": OnCopyPageAddress(this, new RoutedEventArgs()); break;
            case "open-in-browser": OnOpenInBrowser(this, new RoutedEventArgs()); break;
            case "open-in-new-window": OnOpenInNewWindow(this, new RoutedEventArgs()); break;
            // v0.11.0: the rest of the ⋯ menu, which the palette had not
            // reached yet.
            case "quick-ask": QuickDictate(); break;
            case "connection-security": OnConnectionSecurity(this, new RoutedEventArgs()); break;
            case "view-log": OnViewLog(this, new RoutedEventArgs()); break;
            case "open-log-folder": OnOpenLogFolder(this, new RoutedEventArgs()); break;
            case "export-support-bundle": OnExportSupportBundle(this, new RoutedEventArgs()); break;
            case "about": OnAbout(this, new RoutedEventArgs()); break;
            case "lock-now": OnLockNow(this, new RoutedEventArgs()); break;
            default:
                _log.Warn($"Palette command '{id}' has no handler — ignoring it");
                break;
        }
    }

    /// <summary>
    /// The menu item (v0.14.0): the head of the run queue, copied and the
    /// Battle page brought forward — Battle Lab's "Use next" without the pane.
    /// The rule lives in Core (<see cref="BattleQueueRunner"/>), so the blanks
    /// refusal and the wording are testable; this supplies the clipboard, the
    /// page and the log line, which never names the prompt.
    /// </summary>
    private void OnBattleNextQueued(object sender, RoutedEventArgs e) => RunNextQueuedPrompt();

    private void RunNextQueuedPrompt()
    {
        var library = _battleLab?.Library ?? BattleLabLibrary.Open(AppPaths.BattleLabPath);
        var run = BattleQueueRunner.Next(library);
        if (run is null)
        {
            SetStatus("The run queue is empty — add prompts in Battle Lab (⋯ → Tools → Show Battle Lab pane).");
            _log.Info("Queue run: nothing queued");
            return;
        }
        CopyThenOpen(run, "Queue run", "Queue run: copied the next prompt, Battle opened");
    }

    /// <summary>
    /// The palette's <c>saved &lt;text&gt;</c> (v0.14.0): one match is copied and
    /// Battle opened; several are shown in the filtered pane rather than
    /// guessed between; none says where the library is. The status line comes
    /// from Core, so the wording is tested; the log records the outcome and
    /// never the words that were typed.
    /// </summary>
    private void RunSavedPrompt(string argument)
    {
        var library = _battleLab?.Library ?? BattleLabLibrary.Open(AppPaths.BattleLabPath);
        var pick = PromptPicker.Find(library, argument);
        switch (pick.Kind)
        {
            case PromptPickKind.One:
                CopyThenOpen(BattleQueueRunner.For(pick.Prompt!, " — paste it into the Battle page."),
                    "Saved prompt", "Saved prompt: copied, Battle opened");
                break;
            case PromptPickKind.Many:
                OpenBattleLabPane();
                _battleLab?.ShowSearch(argument);
                SetStatus(pick.Status);
                _log.Info($"Saved prompt: {pick.Matches.Count} matches, Battle Lab filtered");
                break;
            default:
                SetStatus(pick.Status);
                _log.Info("Saved prompt: no match");
                break;
        }
    }

    /// <summary>
    /// The shared tail of "run a saved prompt": clipboard, Battle page, status.
    /// A prompt that still has blanks is refused by name and nothing is copied.
    /// </summary>
    private void CopyThenOpen(QueueRun run, string logContext, string copiedLine)
    {
        if (!run.Ready)
        {
            SetStatus(run.Status);
            _log.Info($"{logContext}: blanks to fill first");
            return;
        }
        try
        {
            System.Windows.Clipboard.SetText(run.Text);
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't copy the prompt — the clipboard is busy. Try again.");
            _log.Warn($"{logContext}: clipboard refused ({ex.GetType().Name})");
            return;
        }
        NavigateArenaMode(ArenaModes.BattleId);
        SetStatus(run.Status);
        _log.Info(copiedLine);
    }

    /// <summary>
    /// The pad asked to keep a prompt in Battle Lab (v0.12.0). The library
    /// has exactly one writer: if the pane has ever been built, its
    /// in-memory library is the copy on disk, so the prompt goes through it
    /// (and the list is refreshed); if it has never been built there is no
    /// second copy to fight with, so the store is opened, written and left.
    /// The prompt text is never logged — only what happened.
    /// </summary>
    private PadKeepResult PadKeepPrompt(string text)
    {
        PadKeepResult result;
        if (_battleLab is { } lab)
        {
            result = PadHandoff.Keep(lab.Library, text);
            if (result.Outcome == PadKeepOutcome.Kept)
                lab.RefreshFromLibrary();
        }
        else
        {
            result = PadHandoff.Keep(BattleLabLibrary.Open(AppPaths.BattleLabPath), text);
        }
        _log.Info($"Prompt pad: keep in Battle Lab → {result.Outcome}");
        SetStatus(result.Status);
        return result;
    }

    /// <summary>
    /// The pad put a prompt on the clipboard: bring the page it picked
    /// forward, put the keyboard in the page so the paste is one Ctrl+V
    /// away, and say exactly what happened. Nothing is typed into Arena —
    /// the pad copies, the user pastes, the same rule as Battle Lab.
    /// </summary>
    private void OnPromptPadCopied(ArenaMode mode, string text)
    {
        ShowFromTray();
        NavigateArenaMode(mode.Id);
        try
        {
            Browser.Focus();
        }
        catch (Exception ex)
        {
            // The page can be mid-init on a cold start; the status line
            // below still tells the user what to do.
            _log.Warn($"Prompt pad focus failed: {ex.Message}");
        }
        SetStatus(PromptPad.CopyStatus(text, mode));
        _session.RecordPromptCopied();
        ArmPadClipboardClear(text);
    }

    /// <summary>
    /// Arm the opt-in clipboard clear for a pad copy (v0.9.0). The rules
    /// are Core's, not a timer's: nothing runs when the setting is off,
    /// and only text this app put there is ever cleared.
    /// </summary>
    private void ArmPadClipboardClear(string copiedText)
    {
        _padClipboardCopiedText = null;
        _padClipboardClearAtUtc = null;
        _padClipboardTimer?.Stop();
        var minutes = ClipboardLifetime.Sanitize(_settings.ClipboardClearMinutes);
        if (!ClipboardLifetime.ShouldArm(minutes))
            return;
        _padClipboardCopiedText = copiedText;
        _padClipboardClearAtUtc = ClipboardLifetime.ClearAt(DateTimeOffset.UtcNow, minutes);
        _padClipboardTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _padClipboardTimer.Tick -= OnPadClipboardTimerTick;
        _padClipboardTimer.Tick += OnPadClipboardTimerTick;
        _padClipboardTimer.Start();
    }

    /// <summary>Clear a pad-copied prompt once the delay is up, and only while the clipboard still holds exactly that text.</summary>
    private void OnPadClipboardTimerTick(object? sender, EventArgs e)
    {
        if (_padClipboardClearAtUtc is not { } clearAt)
        {
            _padClipboardTimer?.Stop();
            return;
        }
        string? current = null;
        try
        {
            current = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null;
        }
        catch
        {
            // The clipboard can be held by another app for a moment: try
            // again on the next tick rather than guessing.
            return;
        }
        if (!ClipboardLifetime.ShouldClear(DateTimeOffset.UtcNow, clearAt, _padClipboardCopiedText, current))
        {
            // The deadline passed but the clipboard holds something else:
            // the user's own copy wins, and this is over.
            if (DateTimeOffset.UtcNow >= clearAt)
                _padClipboardClearAtUtc = null;
            return;
        }
        // The setting promises never to clear behind a lock screen.
        if (_isLocked)
            return;
        try
        {
            System.Windows.Clipboard.Clear();
            SetStatus("Copied prompt cleared from the clipboard.");
            _log.Info("Prompt pad: copied prompt cleared from the clipboard on schedule");
        }
        catch (Exception ex)
        {
            _log.Warn($"Prompt pad: clipboard clear failed: {ex.Message}");
        }
        _padClipboardCopiedText = null;
        _padClipboardClearAtUtc = null;
        _padClipboardTimer?.Stop();
    }

    /// <summary>
    /// Battle Lab copied a prompt: the page the Lab picked (Battle,
    /// Direct Chat or Side by Side) comes forward ready for the paste.
    /// Unknown ids fall back to Battle. Since v0.8.0 the Lab is a pane
    /// rather than a window, so this only navigates — the pane is
    /// already beside the page, and moving keyboard focus into the page
    /// puts the paste one Ctrl+V away.
    /// </summary>
    private void OpenBattleWithCopiedPrompt(string modeId)
    {
        if (!ArenaModes.TryGet(modeId, out var mode))
            mode = ArenaModes.All[0];
        NavigateArenaMode(mode.Id);
        Browser.Focus();
        // v0.9.0: the session window has always offered "prompts copied",
        // and nothing ever incremented it. Every copy that hands a prompt
        // to Arena now counts itself here and in OnPromptPadCopied.
        _session.RecordPromptCopied();
        SetStatus($"Battle Lab prompt copied — click the prompt box on {mode.Label} and paste (Ctrl+V).");
    }

    /// <summary>Open Settings on a visible window (tray menu and the --settings launch flag, S4 #32/#33).</summary>
    public void OpenSettingsWindow()
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        ShowFromTray();
        OnSettings(this, new RoutedEventArgs());
    }

    /// <summary>Open a finished download from the tray's recent list — the Downloads window's own open behavior.</summary>
    private void OpenRecentDownload(string fullPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Warn($"Tray open-download failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The tray's Downloads submenu (hardening pack). The history records
    /// what was downloaded, not what still exists: a file deleted from
    /// Explorer, moved, or on a drive that has since gone leaves a menu
    /// entry whose click fails with nothing to show for it. Filtering on
    /// File.Exists here means the menu only offers files that will open,
    /// and the "No downloads yet" line covers the case where history has
    /// entries but none of their files survive.
    /// </summary>
    private IReadOnlyList<DownloadRecord> RecentDownloadsForTray()
    {
        try
        {
            var history = DownloadHistoryStore.Load(AppPaths.DownloadsHistoryPath, 5);
            return RecentDownloads.Pick(history, File.Exists, 5);
        }
        catch (Exception ex)
        {
            _log.Warn($"Tray recent-downloads load failed: {ex.Message}");
            return Array.Empty<DownloadRecord>();
        }
    }

    /// <summary>
    /// The quiet-hours gate (S4 #38): Windows' Do Not Disturb state
    /// (best-effort registry read) plus the in-app schedule, decided in
    /// Core. Every ArenaDesktop-owned notification surface — balloons
    /// via the tray, the attention flash here — consults this.
    /// </summary>
    private NotificationSuppression CurrentNotificationSuppression() =>
        NotificationPolicy.Evaluate(
            SystemNotificationState.DoNotDisturbActive(),
            _settings.QuietHoursEnabled,
            _settings.QuietHoursStartMinutes,
            _settings.QuietHoursEndMinutes,
            DateTimeOffset.Now);

    // ── tray suspend delegates (v0.2.0; the timer lives in TrayController) ──

    private async Task<bool> TrySuspendWebViewAsync()
    {
        if (_env is null)
            return false;
        try
        {
            // S8 #74: the "before" half of the suspend memory pair,
            // captured while the renderers are still fully resident.
            _memBeforeSuspend = MemoryCollector.Collect(_env);
            // Multi-view tabs: EVERY live view is offered suspension
            // (the window is hidden — no tab is visible). WebView2
            // declines per view for active media/calls, and that
            // view simply stays resident; background tabs are never
            // suspended at any other time, so an Agent task is only
            // ever frozen by this tray path, and only when WebView2
            // itself judges the page idle enough to allow it.
            var suspended = 0;
            var declined = 0;
            foreach (var view in _views.Values)
            {
                if (view.Core is null) continue;
                var ok = await view.Core.TrySuspendAsync();
                view.Suspended = ok;
                if (ok) suspended++; else declined++;
            }
            _log.Info($"WebView2 suspend (window hidden in tray): {suspended} view(s) suspended"
                + (declined > 0 ? $", {declined} declined by the page (active media/call?)" : ""));
            return _activeView?.Suspended ?? suspended > 0;
        }
        catch (Exception ex)
        {
            _log.Warn($"WebView2 suspend failed: {ex.Message}");
            return false;
        }
    }

    private bool ResumeWebView()
    {
        if (_env is null)
            return false;
        try
        {
            var resumed = false;
            foreach (var view in _views.Values)
            {
                if (view.Core is null || !view.Suspended) continue;
                view.Core.Resume();
                view.Suspended = false;
                resumed = true;
            }
            if (resumed)
                _log.Info("WebView2 resumed");
            // S8 #74: the "after" half of the pair (the Diagnostics
            // window shows what suspend actually saved).
            _memAfterResume = MemoryCollector.Collect(_env);
            return resumed || _webReady;
        }
        catch (Exception ex)
        {
            _log.Warn($"WebView2 resume failed: {ex.Message}");
            return false;
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _idleLockTimer?.Stop();
        _watchdogTimer?.Stop();
        _saveTimer?.Stop();
        // Force: this is the last moment the state can be written.
        FlushSettings();
        if (!_reallyExit && _settings.CloseToTray)
        {
            e.Cancel = true;
            HideToTray(showBalloon: true);
            return;
        }
        _tray.Dispose();
        System.Windows.Application.Current.Shutdown();
    }

    private void ExitApp()
    {
        _reallyExit = true;
        Close();
    }

    /// <summary>The active profile object (never null after Sanitized).</summary>
    private AccountProfile? ActiveProfile() =>
        _settings.Profiles.FirstOrDefault(p => p.Id == _settings.ActiveProfileId);

    /// <summary>The zoom this launch runs at (S3 #26): the active profile's override, else the shared zoom. S6 #57: clamped to the extended range when that setting is on.</summary>
    private double EffectiveZoom() =>
        Profiles.EffectiveZoom(ActiveProfile(), _settings.ZoomFactor, _settings.ExtendedZoomRange);

    /// <summary>
    /// Where a zoom value belongs (S3 #26): when the active profile has a
    /// zoom override, zoom changes update the OVERRIDE and the shared
    /// zoom is left alone; without an override they update the shared
    /// zoom, as they always have.
    /// </summary>
    private void PersistZoom(double zoom)
    {
        var active = ActiveProfile();
        if (active?.ZoomFactor is not null)
            active.ZoomFactor = ZoomMath.Clamp(zoom, _settings.ExtendedZoomRange);
        else
            _settings.ZoomFactor = ZoomMath.Clamp(zoom, _settings.ExtendedZoomRange);
    }

    // ───────────────────────── placement / settings ─────────────────────────

    private void ApplySavedPlacement()
    {
        // Per-profile placement (v0.5.0, S1 #8): the active profile's entry,
        // migrated from the legacy global fields by Sanitized().
        var placement = _settings.ActivePlacement;
        Width = placement.Width;
        Height = placement.Height;
        if (placement.Left is { } left && placement.Top is { } top)
        {
            // Multi-monitor clamp (S6 #60): the saved spot is checked
            // against the monitors connected NOW (each converted to
            // DIPs at its own scale). A monitor that has gone away
            // since the placement was saved pulls the window onto the
            // primary instead of restoring it into the void; the
            // 80x40 minimum-visible rule matches the old virtual-screen
            // check this replaces.
            var saved = new ScreenRect(left, top, placement.Width, placement.Height);
            var clamped = PlacementClamp.Clamp(saved, MonitorRects.AllInDip());
            Left = clamped.Left;
            Top = clamped.Top;
            if (clamped != saved)
                _log.Info("Saved window placement was off the connected monitors; clamped onto the primary monitor");
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (placement.Maximized)
            WindowState = WindowState.Maximized;
        ZoomLabel.Text = ZoomMath.FormatPercent(EffectiveZoom());
    }

    /// <summary>
    /// An ordinary save request: remember the state, then write it — at
    /// once when nothing has been written recently, otherwise on a short
    /// timer (hardening pack). Nothing is ever dropped: a deferred write
    /// is retried by <see cref="OnSaveTimerTick"/> and forced out by
    /// <see cref="FlushSettings"/> on the paths that cannot wait.
    /// </summary>
    private void SaveSettings()
    {
        if (!_saveCoalescer.Request(DateTimeOffset.UtcNow))
        {
            _saveStats.NoteDeferred();
            if (_saveTimer is null)
            {
                _saveTimer = new DispatcherTimer { Interval = SaveCoalescer.MinInterval };
                _saveTimer.Tick += OnSaveTimerTick;
            }
            if (!_saveTimer.IsEnabled)
                _saveTimer.Start();
            return;
        }
        WriteSettingsNow();
    }

    private void OnSaveTimerTick(object? sender, EventArgs e)
    {
        if (!_saveCoalescer.IsDue(DateTimeOffset.UtcNow))
            return;
        _saveTimer?.Stop();
        WriteSettingsNow();
    }

    /// <summary>
    /// Write the settings immediately, whatever the coalescer thinks —
    /// for closing, profile switches, and anything the user just
    /// confirmed. Safe to call when nothing is pending.
    /// </summary>
    private void FlushSettings()
    {
        // Unconditional on purpose: every caller is a moment where losing
        // the state would be visible (closing, switching profile, locking
        // the app). TakePending exists so a pending flag never outlives
        // the write that satisfies it.
        _saveCoalescer.TakePending();
        _saveTimer?.Stop();
        WriteSettingsNow();
    }

    private void WriteSettingsNow()
    {
        try
        {
            var bounds = RestoreBounds;
            if (!bounds.IsEmpty)
            {
                _settings.SetActivePlacement(new WindowPlacement
                {
                    Left = bounds.Left,
                    Top = bounds.Top,
                    Width = bounds.Width,
                    Height = bounds.Height,
                    Maximized = WindowState == WindowState.Maximized,
                });
            }
            if (_webReady)
            {
                PersistZoom(Browser.ZoomFactor);
                var source = Browser.Source?.ToString();
                if (source is not null
                    && UrlPolicy.ClassifyNavigation(source) == LinkDisposition.InApp
                    && Uri.TryCreate(source, UriKind.Absolute, out var u)
                    && UrlPolicy.IsInAppHost(u.Host))
                {
                    // Per-profile restore (v0.3.1): never record one
                    // profile's page as another profile's start page.
                    _settings.LastUrlByProfile[_settings.ActiveProfileId] = source;
                }
            }
            SettingsStore.Save(AppPaths.SettingsPath, _settings);
            _saveCoalescer.MarkWritten(DateTimeOffset.UtcNow);
            _saveStats.NoteWrite();
            // S8 #79: saves are frequent (every navigation), so the
            // backup service applies its once-a-day throttle itself.
            BackupService.MaybeAutoBackup(_log);
        }
        catch (Exception ex)
        {
            _saveStats.NoteFailure();
            _log.Warn($"Settings save failed: {ex.Message}");
        }
    }

    // ───────────────────────── WebView2 ─────────────────────────

    /// <summary>
    /// Build (or, for S8 #71 recovery, rebuild) the web view.
    /// <paramref name="restoreUrl"/> is the recovery path's last page —
    /// when given, it wins over the start-page resolution.
    /// </summary>
    private async Task InitWebViewAsync(string? restoreUrl = null)
    {
        _webInitFailed = false;
        try
        {
            // Multi-view tabs: the environment is created ONCE per
            // profile and shared by every tab view (and the retry
            // view), so sign-in is shared. Only the browser-process
            // recovery path clears _env (the old environment died
            // with its process) before calling this again.
            if (_env is null)
            {
                Directory.CreateDirectory(_profileDir);
                _env = await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: _profileDir);
            }
            var tab = Tabs.Active ?? Tabs.Tabs.FirstOrDefault();
            if (tab is null)
            {
                EnsureInitialTab();
                tab = Tabs.Active!;
            }
            var view = ViewForTab(tab.Id) ?? CreateTabView(tab);
            _activeView = view;
            Browser = view.Control;
            if (!ReferenceEquals(WebFocusRing.Child, view.Control))
                WebFocusRing.Child = view.Control;
            await EnsureTabViewCoreAsync(view);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            _webInitFailed = true;
            _log.Error("WebView2 Runtime not found");
            ShowOverlay(
                "The WebView2 Runtime is missing",
                "ArenaDesktop displays Arena with Microsoft's WebView2 Runtime. " +
                "It ships with Windows 11 and most Windows 10 PCs, but this PC does not have it yet. " +
                "Download the small Evergreen installer from Microsoft, run it, then retry.",
                "Download WebView2 Runtime",
                () => OpenExternal(WebView2BootstrapperUrl));
            SetStatus("WebView2 Runtime missing — see the message above");
            return;
        }
        catch (Exception ex)
        {
            _webInitFailed = true;
            _log.Error($"WebView2 init failed: {ex.GetType().Name}: {ex.Message}");
            ShowOverlay(
                "Arena could not start",
                $"Something went wrong starting the web view ({ex.Message}). " +
                $"The log at {AppPaths.LogPath} has the details.",
                "Retry", null);
            return;
        }

        var core = Browser.CoreWebView2;
        _webReady = true;
        // S8 #73: the second startup milestone.
        _startupClock?.MarkWebViewReady();
        // S8 #78: runtime health — version + channel facts, a warning
        // when the runtime is missing/ancient, and the fixed-version
        // folder note. Evergreen is what CreateAsync resolves with
        // browserExecutableFolder: null above.
        _runtimeHealth = RuntimeHealthCheck.EvaluateCurrent();
        if (_runtimeHealth.Status == RuntimeHealthStatus.Ok)
            _log.Info($"Runtime health: {_runtimeHealth.Message}");
        else
            _log.Warn($"Runtime health: {_runtimeHealth.Message}");
        _log.Info($"WebView2 {envVersion()} ready; profile {_profileDir}");
        // Enhancement pack (v0.4.0): session facts start here — the
        // clock the reading time is measured against, the pinned mode's
        // menu/label state, and the window's own visibility events.
        _visibleSince = IsVisible ? DateTimeOffset.UtcNow : null;
        RefreshPinnedModeChrome();
        RefreshMenuGestures();
        RefreshBattleLabItem();
        StartSessionClock();
        RefreshToolbarOpacity();
        // Start page (S5 #47): an invalid custom page falls back to
        // Home and says so — the stored value is logged redacted only.
        var (startupUrl, customFellBack) = _settings.ResolveStartupUrl();
        if (customFellBack)
        {
            var active = ActiveProfile();
            _log.Warn($"Profile {_settings.ActiveProfileId} has an unusable custom start page " +
                      $"({UrlPolicy.RedactForLog(active?.CustomStartUrl)}); starting at the Arena home page");
        }
        // S8 #72: safe mode ignores the start-page resolution entirely
        // and lands on Home; #71 recovery restores the crashed page.
        var navigateTo = restoreUrl ?? SafeModePolicy.StartupUrl(_safeMode, startupUrl);
        // Enhancement pack: a remembered page that no longer parses as an
        // Arena address (a hand-edited or long-dead URL) falls back to the
        // resolved start page instead of showing a failure screen — the
        // stored value is left alone until the next successful navigation.
        if (!_safeMode && restoreUrl is not null && !StartupRestore.IsUsableLastPage(restoreUrl))
        {
            _log.Warn($"Remembered last page is not usable ({UrlPolicy.RedactForLog(restoreUrl)}); using the start page instead");
            navigateTo = SafeModePolicy.StartupUrl(_safeMode, startupUrl);
            restoreUrl = null;
        }
        // Modes pack (v0.3.0): when the launch would land on the Arena
        // home page anyway — no crash restore, no safe mode, no
        // custom-page fallback — the startup-mode choice picks the
        // mode page that stands in for Battle. A restored last page or
        // a valid custom start page (S5 #47) is a page the user named,
        // and it still wins.
        if (restoreUrl is null && !_safeMode && !customFellBack
            && navigateTo == UrlPolicy.HomeUrl
            && StartupModes.ResolveStartupMode(_settings.StartupMode, _settings.ActiveLastModeId)
                is { } startupMode
            && startupMode.Id != ArenaModes.BattleId)
        {
            navigateTo = startupMode.Url;
            _log.Info($"Startup mode: '{_settings.StartupMode}' opened {startupMode.Id} -> {UrlPolicy.RedactForLog(startupMode.Url)}");
        }
        if (_safeMode && restoreUrl is null)
            _log.Info("Safe mode: starting at the Arena home page (no last-page restore, update check skipped)");
        core.Navigate(navigateTo);
        SetStatus(_safeMode ? "Safe mode — Loading Arena…" : "Loading Arena…");
        StartWatchdog();

        string envVersion()
        {
            try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
            catch { return "(unknown version)"; }
        }
    }

    /// <summary>
    /// Apply the settings and wire the policy handlers on ONE tab
    /// view's core (multi-view tabs). This is the only wiring path —
    /// initial view, lazily created tab views and recovery views all
    /// come through here — so every tab carries identical settings
    /// (DevTools off in Release, no status bar, no built-in error
    /// page) and identical UrlPolicy / permission / download /
    /// certificate behaviour by construction. Handlers resolve their
    /// owning view from the sender; chrome effects are gated on the
    /// view being the active one inside each handler.
    /// </summary>
    private void WireView(TabView view)
    {
        var core = view.Core!;
#if DEBUG
        core.Settings.AreDevToolsEnabled = true;
#else
        // Release builds: DevTools would let anyone script the live,
        // signed-in Arena session from the app's own window.
        core.Settings.AreDevToolsEnabled = false;
#endif
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsBuiltInErrorPageEnabled = false;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.AreBrowserAcceleratorKeysEnabled = true;
        // S7 #68: password autosave / general autofill are the user's
        // choice now (both default to WebView2's defaults — on). The
        // value is shared per profile, so this one application covers
        // every web view this profile ever creates.
        core.Settings.IsGeneralAutofillEnabled = _settings.GeneralAutofillEnabled;
        core.Settings.IsPasswordAutosaveEnabled = _settings.PasswordAutosaveEnabled;

        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += OnNewWindowRequested;
        core.PermissionRequested += OnPermissionRequested;
        // S7 #69: certificate errors get the app's plain-language
        // dialog (ask every time; "continue" is per-host, session-only).
        core.ServerCertificateErrorDetected += OnServerCertificateErrorDetected;
        core.DownloadStarting += OnDownloadStarting;
        core.ContextMenuRequested += OnContextMenuRequested;
        core.DocumentTitleChanged += OnTitleChanged;
        core.SourceChanged += OnSourceChanged;
        core.HistoryChanged += (_, _) => UpdateNavButtons();
        try
        {
            // Find in page (v0.5.0, S1 #1): CoreWebView2.Find exists in the
            // pinned SDK 1.0.4258.31 (StartAsync/FindNext/FindPrevious/Stop,
            // MatchCount / ActiveMatchIndex + change events). The find
            // bar belongs to the visible page: background views' match
            // counts never reach the label.
            core.Find.MatchCountChanged += (_, _) => { if (IsActiveView(view)) UpdateFindCount(); };
            core.Find.ActiveMatchIndexChanged += (_, _) => { if (IsActiveView(view)) UpdateFindCount(); };
        }
        catch (Exception ex) { _log.Warn($"Find wiring failed: {ex.Message}"); }
        core.ContainsFullScreenElementChanged += OnFullScreenElementChanged;
        core.ProcessFailed += OnProcessFailed;
        // Shared-folder bridge: same per-view treatment as every
        // other wiring here — the host subscribes its handler once
        // and registers the injection script only while the user has
        // sharing on (see SharedFolderBridgeHost).
        _ = BridgeHost.ApplyAsync(view);
    }

    /// <summary>Re-apply the shared-folder bridge to every live view after a Settings change (script added/removed; the handler re-reads settings per message regardless).</summary>
    private void RefreshSharedFolderBridge()
    {
        foreach (var view in _views.Values)
            _ = BridgeHost.ApplyAsync(view);
    }

    /// <summary>
    /// For the --smoke-test mode: build the Battle Lab pane and reflow it
    /// through all three arrangements, so the control's XAML and its
    /// re-parenting are exercised on a real Windows image — the Core
    /// tests can only read the markup, they cannot construct it. Returns
    /// a short description of what was built, for the log.
    /// </summary>
    public string SmokeTestBattleLabPane()
    {
        var view = new BattleLabView(_log, OpenBattleWithCopiedPrompt, _settings);
        SidePaneHost.Children.Add(view);
        // Both sides of every threshold, in the order a resize would hit
        // them, so each arrangement's placements are applied at least once.
        foreach (var width in new[] { 1200.0, 700.0, 320.0, 700.0, 1200.0 })
            view.ApplyArrangement(width);
        var result = $"Battle Lab pane constructed; arrangements applied; ended {view.Arrangement}";
        SidePaneHost.Children.Remove(view);
        return result;
    }

    /// <summary>
    /// For the --smoke-test mode: waits until WebView2 initialization has
    /// succeeded (the Loaded handler runs it) or failed, up to a timeout.
    /// Navigation success is deliberately not required — CI networks vary;
    /// what the smoke test proves is that the window constructs AND the
    /// WebView2 environment/controller come up on a real machine image.
    /// </summary>
    public async Task<bool> WaitForWebViewReadyAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (_webReady && Browser.CoreWebView2 is not null)
                return true;
            if (_webInitFailed)
                return false;
            await Task.Delay(250);
        }
        return false;
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        switch (UrlPolicy.ClassifyNavigation(e.Uri))
        {
            case LinkDisposition.Block:
                e.Cancel = true;
                _log.Warn($"Blocked navigation: {UrlPolicy.RedactForLog(e.Uri)}");
                RecordPrivacy(PrivacyEventCategory.BlockedNavigation, SchemeOf(e.Uri), HostOf(e.Uri));
                if (SenderIsActive(sender))
                    SetStatus("That link can't open inside ArenaDesktop");
                break;
            case LinkDisposition.ExternalBrowser:
                // A same-tab link or redirect to a site that isn't Arena
                // (or a sign-in host) must not take the WebView away from
                // Arena: cancel it and hand the destination to the user's
                // default browser, the same routing new-window links get.
                e.Cancel = true;
                _log.Info($"Navigation diverted to browser: {UrlPolicy.RedactForLog(e.Uri)}");
                OpenExternal(e.Uri);
                if (SenderIsActive(sender))
                    SetStatus("That link isn't part of Arena — opened it in your browser instead");
                break;
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        // Multi-view tabs: this fires for EVERY live view. Durable
        // per-view facts (last good URL, the tab's own record, the
        // session history) update for the sender's view; the chrome
        // effects (overlay, status, arrival notice, recovery state)
        // belong to the page the user is looking at, so they run
        // only for the active view — a background tab finishing (or
        // failing) a load must not repaint the visible page's state.
        var core = sender as CoreWebView2;
        var view = ViewForCore(core);
        var active = IsActiveView(view);
        var src = core?.Source;
        if (active)
            RecordFirstNavigation();
        if (e.IsSuccess)
        {
            if (view is not null && src is not null)
                view.LastGoodUrl = src;
            if (active)
            {
                Overlay.Visibility = Visibility.Collapsed;
                SetStatus("Ready");
                // S8 #71/#76: a successful load closes the recovery
                // incident and refills both automatic budgets.
                _recovery.OnPageLoaded();
                if (src is not null)
                    _lastGoodUrl = src;
                // Enhancement pack: count the page and name where we landed.
                // The mode comes from the URL through the registry — the app
                // still never reads page content.
                var landedMode = ArenaModes.ForUrl(src);
                _session.RecordPage(landedMode?.Id);
                if (landedMode is not null)
                    ShowArrivalNotice(landedMode);
            }
            // S4 #35: a new document ends whatever media capture the
            // old one held, so the microphone-grant heuristic resets —
            // for the navigating view, and for the active mirror when
            // that is the view that navigated.
            if (view is not null)
                view.MicGrantedThisSession = false;
            if (active)
                _micGrantedThisSession = false;
            if (src is not null)
                _history.Record(src, core?.DocumentTitle ?? "");
            SyncTabFromView(view);
            if (active)
                SaveSettings();
        }
        else
        {
            _log.Warn($"Navigation failed: {e.WebErrorStatus} for {UrlPolicy.RedactForLog(src)}");
            _history.NoteClosedPage(src);
            if (active)
            {
                // S8 #76: the coordinator now owns the failed state the
                // connectivity retry keys on (S1 #10 used a local flag).
                _recovery.OnLoadFailed();
                // Smarter load-failure overlay (v0.5.0, S1 #10): Core classifies
                // the WebErrorStatus into a plain-language category.
                // Enhancement pack: the overlay also names the raw error
                // status and what it means, in plain words.
                ShowOverlay(
                    "Arena couldn't be reached",
                    LoadFailureClassifier.MessageFor(e.WebErrorStatus.ToString()),
                    "Retry", null,
                    errorStatus: e.WebErrorStatus.ToString());
                SetStatus($"Load failed: {e.WebErrorStatus}");
            }
        }
        if (active)
            UpdateNavButtons();
    }

    /// <summary>S8 #73: the first navigation of the launch completes the startup timings — record, persist, and log them once.</summary>
    private void RecordFirstNavigation()
    {
        if (_firstNavigationRecorded)
            return;
        _firstNavigationRecorded = true;
        if (_startupClock is null)
            return;
        _startupClock.MarkFirstNavigation();
        try
        {
            var runs = StartupTimingsStore.Load(AppPaths.StartupTimingsPath);
            StartupTimingsStore.Add(runs, _startupClock.Snapshot());
            StartupTimingsStore.Save(AppPaths.StartupTimingsPath, runs);
            _log.Info($"Startup timings: {_startupClock.Snapshot().Describe()}");
        }
        catch (Exception ex)
        {
            _log.Warn($"Saving startup timings failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Connectivity is back (S1 #10, unified in S8 #76): network
    /// address/availability changes and resume-from-sleep all land
    /// here, and the recovery coordinator decides whether the failed
    /// page gets its one automatic reload — so a flapping network
    /// cannot cause a retry loop, and no second mechanism can reload
    /// behind the coordinator's back.
    /// </summary>
    private void OnNetworkChanged(object? sender, EventArgs e) =>
        OnConnectivitySignal("Network changed");

    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            OnConnectivitySignal("PC resumed from sleep");
    }

    private void OnConnectivitySignal(string source)
    {
        Dispatcher.Invoke(() =>
        {
            if (!_webReady)
                return;
            if (!NetworkInterface.GetIsNetworkAvailable())
                return;
            if (_recovery.OnConnectivityRestored(DateTimeOffset.UtcNow) != RecoveryDecision.ReloadPage)
                return;
            _log.Info($"{source} while a load failure was showing; auto-retrying once");
            OnReload(this, new RoutedEventArgs());
        });
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Audit (v0.5.0, S1 #11): middle-click and Ctrl+click on a link surface
        // here exactly like target=_blank / window.open — WebView2 exposes no
        // separate gesture path — so they inherit this same UrlPolicy routing.
        // Core tests (S1Tests.NewWindowPolicy_CoversMiddleAndCtrlClickHosts)
        // pin the classification for every host class. No gap found.
        e.Handled = true;
        switch (UrlPolicy.ClassifyNewWindow(e.Uri))
        {
            case LinkDisposition.InApp:
                // Multi-view tabs: the REQUESTING view navigates, not
                // whichever tab happens to be visible — a background
                // tab's window.open lands in its own tab.
                (sender as CoreWebView2)?.Navigate(e.Uri);
                break;
            case LinkDisposition.ExternalBrowser:
                OpenExternal(e.Uri);
                if (SenderIsActive(sender))
                    SetStatus("Opened link in your browser");
                break;
            default:
                _log.Warn($"Blocked new-window request: {UrlPolicy.RedactForLog(e.Uri)}");
                RecordPrivacy(PrivacyEventCategory.BlockedNewWindow, SchemeOf(e.Uri), HostOf(e.Uri));
                if (SenderIsActive(sender))
                    SetStatus("That link was blocked");
                break;
        }
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        var kind = e.PermissionKind switch
        {
            CoreWebView2PermissionKind.Notifications => "notifications",
            CoreWebView2PermissionKind.Microphone => "microphone",
            _ => "other",
        };
        if (UrlPolicy.IsAutoGrantedPermission(e.Uri, kind))
        {
            e.State = CoreWebView2PermissionState.Allow;
            e.Handled = true;
            _log.Info($"Granted {kind} to {UrlPolicy.RedactForLog(e.Uri)}");
            // S4 #35: remember the grant for the session — the
            // pinned SDK has no capture-state signal, so tray
            // suspend treats this as "voice may be live" until the
            // page navigates (which ends any capture it held).
            // Multi-view tabs: the memory is per view — a grant on a
            // background tab must not mark the visible page as a
            // voice session, nor the reverse.
            var grantingView = ViewForCore(sender as CoreWebView2);
            if (e.PermissionKind == CoreWebView2PermissionKind.Microphone
                && grantingView is not null && !grantingView.MicGrantedThisSession)
            {
                grantingView.MicGrantedThisSession = true;
                if (IsActiveView(grantingView))
                    _micGrantedThisSession = true;
                _log.Info("Microphone granted this session; tray suspend will stay out of the way until the page navigates");
            }
        }
        else
        {
            e.State = CoreWebView2PermissionState.Deny;
            e.Handled = true;
            _log.Info($"Denied {e.PermissionKind} for {UrlPolicy.RedactForLog(e.Uri)}");
            RecordPrivacy(PrivacyEventCategory.DeniedPermission, e.PermissionKind.ToString(), HostOf(e.Uri));
        }
    }

    /// <summary>Show the Save-As dialog for one download; null means the user cancelled.</summary>
    private string? ShowSaveDownloadDialog(string suggestedName, string initialDirectory)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = suggestedName,
            InitialDirectory = initialDirectory,
            Title = "Save download",
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        // We report progress in the status bar, so suppress WebView2's own
        // download flyout and follow the operation ourselves. This handler
        // serves BOTH the main web view and the hidden retry view (S2 #15):
        // a retried download gets exactly the same destination policy.
        var suggestedName = Path.GetFileName(e.ResultFilePath);

        // S2 #20: the effective folder is the active profile's override,
        // else the shared downloads folder, else WebView2's default (the
        // system Downloads folder — e.ResultFilePath already points there).
        var effectiveFolder = _settings.EffectiveDownloadsFolder();

        if (_settings.AskWhereToSave)
        {
            // v0.2.0: ask where to save every download.
            var chosen = ShowSaveDownloadDialog(suggestedName, effectiveFolder ?? AppPaths.DownloadsHint);
            if (chosen is not null)
            {
                e.ResultFilePath = chosen;
            }
            else
            {
                e.Cancel = true;
                _log.Info($"Download cancelled at save prompt: {suggestedName}");
                SetStatus("Download cancelled");
                return;
            }
        }
        else
        {
            var candidate = e.ResultFilePath;
            if (!string.IsNullOrWhiteSpace(effectiveFolder))
            {
                try
                {
                    Directory.CreateDirectory(effectiveFolder);
                    candidate = Path.Combine(effectiveFolder, suggestedName);
                }
                catch (Exception ex)
                {
                    _log.Warn($"Downloads folder unusable, keeping default: {ex.Message}");
                }
            }

            // S2 #21: filename-collision policy when the target exists.
            try
            {
                if (File.Exists(candidate))
                {
                    if (_settings.CollisionPolicy == DownloadCollisionPolicy.AskWhereToSave)
                    {
                        var dir = Path.GetDirectoryName(candidate) ?? AppPaths.DownloadsHint;
                        var chosen = ShowSaveDownloadDialog(suggestedName, dir);
                        if (chosen is null)
                        {
                            e.Cancel = true;
                            _log.Info($"Download cancelled at collision save prompt: {suggestedName}");
                            SetStatus("Download cancelled");
                            return;
                        }
                        candidate = chosen;
                    }
                    else
                    {
                        candidate = UniqueFileName.ForPath(candidate);
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"Collision handling failed, keeping the original target: {ex.Message}");
            }
            e.ResultFilePath = candidate;
        }

        e.Handled = true;
        // Multi-view tabs: a download from a background tab takes the
        // same destination policy and tracker; the notification
        // centre records which tab it came from, since the status
        // bar belongs to the visible page.
        if (ViewForCore(sender as CoreWebView2) is { } dlView && !IsActiveView(dlView))
        {
            var dlTab = Tabs.Tabs.FirstOrDefault(t => t.Id == dlView.TabId);
            RecordNotification(NotificationCategory.Download, "Download started",
                $"{suggestedName} — from the tab “{dlTab?.DisplayTitle ?? "Arena"}”");
            _log.Info($"Download started from a background tab: {suggestedName}");
        }
        // Destination decided above; the tracker follows the operation
        // (progress, cancel, pause/resume, completion, history) from here.
        _downloads.Attach(e.DownloadOperation);
    }

    /// <summary>
    /// Retry a download that failed in this session (S2 #15): navigate a
    /// hidden WebView2 — created from the SAME environment/profile, so the
    /// sign-in applies — to the failed URI held in memory by the tracker.
    /// Its DownloadStarting is this class's own handler, which takes the
    /// operation over and applies the normal destination policy; the
    /// hidden view itself is never shown, and if the server answers with
    /// a page instead of a file that page loads invisibly and is dropped
    /// when the next retry (or app exit) disposes of it.
    /// </summary>
    private async Task RetryFailedDownloadAsync(string sessionFailedId)
    {
        var failed = _downloads.TakeSessionFailed(sessionFailedId);
        if (failed is null)
        {
            SetStatus("That download can't be retried anymore (retries last for this session only)");
            return;
        }
        if (!_webReady || _env is null)
        {
            SetStatus("Wait for Arena to load, then retry the download");
            return;
        }
        try
        {
            if (!_retryWebReady)
            {
                await RetryBrowser.EnsureCoreWebView2Async(_env);
                RetryBrowser.CoreWebView2.DownloadStarting += OnDownloadStarting;
                _retryWebReady = true;
            }
            // Log host+path only — the full URI may carry a signed token.
            _log.Info($"Retrying download: {failed.FileName} from {UrlPolicy.RedactForLog(failed.Uri)}");
            SetStatus($"Retrying download: {failed.FileName}…");
            RetryBrowser.CoreWebView2.Navigate(failed.Uri);
        }
        catch (Exception ex)
        {
            _log.Warn($"Retry download failed to start: {ex.Message}");
            SetStatus($"Couldn't retry {failed.FileName}");
        }
    }

    /// <summary>S2 #18: opt-in completion balloon, only while the window is hidden in the tray.</summary>
    private void NotifyDownloadComplete(string fileName)
    {
        // Enhancement pack: the session counts every finished download,
        // visible or not — the count is a fact, the balloon is a policy.
        _session.RecordDownloadCompleted();
        RecordNotification(NotificationCategory.Download, "Download finished",
            _isLocked ? "A download finished." : fileName);
        Audit(AuditLog.DownloadCompleted, _isLocked ? "a download" : fileName);
        // S7 #64: while locked, no balloon naming the file — the
        // download itself finishes normally behind the lock.
        if (_isLocked)
            return;
        if (!_settings.NotifyWhenDownloadCompletes || IsVisible)
            return;
        // Enhancement pack: the balloon names the file AND says how big
        // it is and where it landed, so a glance answers the question.
        var newest = TryNewestDownloadRecord(fileName);
        _tray.ShowDownloadComplete(
            DownloadNotificationText.Title(fileName, 1),
            DownloadNotificationText.Body(newest?.SizeBytes, DownloadsFolderForNotice(), 1));
    }

    /// <summary>The history record for the file that just finished, when the history save has already landed; null when it hasn't (the balloon then omits the size rather than inventing one).</summary>
    private DownloadRecord? TryNewestDownloadRecord(string fileName)
    {
        try
        {
            return DownloadHistoryStore.Load(AppPaths.DownloadsHistoryPath, _settings.DownloadHistoryCap)
                .FirstOrDefault(r => string.Equals(r.FileName, fileName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The folder downloads land in, for the balloon: the profile's override, the shared setting, or the Windows Downloads folder.</summary>
    private string DownloadsFolderForNotice() =>
        _settings.EffectiveDownloadsFolder() ?? AppPaths.DownloadsHint;

    /// <summary>Mirror the aggregate download state onto the taskbar button (S2 #19).</summary>
    private void UpdateTaskbarProgress()
    {
        if (_taskbar is null)
            return;
        if (_downloadError && !_downloads.IsTransferring)
        {
            _taskbar.SetError();
            return;
        }
        if (_downloads.IsTransferring)
        {
            if (_downloads.OverallFraction is { } fraction)
                _taskbar.Set(fraction);
            else
                _taskbar.SetIndeterminate();
        }
        else if (_downloads.AnyPaused)
        {
            _taskbar.SetPaused(_downloads.OverallFraction);
        }
        else
        {
            _taskbar.Clear();
        }
    }

    private void OnCancelDownload(object sender, RoutedEventArgs e) => _downloads.Cancel();

    private void OnStatusTextClick(object sender, MouseButtonEventArgs e)
    {
        // While downloads are running, the status text opens the manager
        // (S2 #13); once one has completed, it keeps its click-to-open.
        if (_downloads.IsActive)
            OnDownloads(this, new RoutedEventArgs());
        else
            _downloads.TryOpenCompleted();
    }

    private void OnTitleChanged(object? sender, object e)
    {
        // Multi-view tabs: every view's title feeds its tab-strip
        // entry; the window title, the title text and the attention
        // signal follow the VISIBLE page only, as they always have.
        var view = ViewForCore(sender as CoreWebView2);
        SyncTabFromView(view);
        if (!IsActiveView(view)) return;
        _pageTitle = (sender as CoreWebView2)?.DocumentTitle ?? "";
        TitleText.Text = string.IsNullOrWhiteSpace(_pageTitle) ? "Arena" : _pageTitle;
        ApplyWindowTitle();
        OnAttentionSignal(AttentionSignal.Parse(_pageTitle));
    }

    /// <summary>
    /// Attention (S4 #31/#39): the title's leading "(N)" count is the
    /// only signal trusted. It paints the tray badge + taskbar overlay,
    /// and — on the rising edge only, while the user isn't looking at
    /// the window — optionally flashes the taskbar button when the
    /// (default-off) setting allows and quiet hours permit.
    /// </summary>
    private void OnAttentionSignal(AttentionSignal signal)
    {
        _tray.SetAttention(signal);
        UpdateTaskbarOverlay(signal);
        var risingEdge = signal.HasAttention && !_lastAttention.HasAttention;
        _lastAttention = signal;
        if (!risingEdge)
            return;
        if (IsVisible && IsActive && WindowState != WindowState.Minimized)
            return; // the user is already looking at Arena
        if (!_settings.FlashTaskbarOnAttention)
            return;
        // Reduce motion (S6 #55): the flash is the one attention effect
        // the shell produces, and it is exactly the kind of effect the
        // setting exists to quiet.
        if (MotionPolicy.IsReduced(_settings.ReduceMotion, SystemMotion.AnimationsEnabled()))
        {
            _log.Info("Taskbar attention flash not shown: reduce motion is on");
            return;
        }
        var suppression = CurrentNotificationSuppression();
        if (suppression != NotificationSuppression.None)
        {
            _log.Info($"Taskbar attention flash not shown: {NotificationPolicy.ReasonText(suppression)}");
            return;
        }
        FlashTaskbarButton();
    }

    /// <summary>Mirror the attention badge onto the taskbar button (S4 #31) via WPF's TaskbarItemInfo overlay.</summary>
    private void UpdateTaskbarOverlay(AttentionSignal signal)
    {
        try
        {
            TaskbarItemInfo ??= new System.Windows.Shell.TaskbarItemInfo();
            if (signal.HasAttention)
            {
                TaskbarItemInfo.Overlay = TrayIconRenderer.BadgeOverlay(
                    TrayIconPlanner.Plan(false, signal).BadgeText);
                TaskbarItemInfo.Description = signal.Kind == AttentionKind.Count
                    ? TrayIconPlanner.TooltipSuffix(signal).TrimStart(' ', '·')
                    : "ArenaDesktop — attention";
            }
            else
            {
                TaskbarItemInfo.Overlay = null;
                TaskbarItemInfo.Description = "ArenaDesktop";
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Taskbar attention overlay failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Gentle taskbar flash (S4 #39): three flashes of the taskbar
    /// button at the default rate. FLASHW_* never steals focus or
    /// raises the window; a window hidden in the tray has no taskbar
    /// button, so this only ever fires for a minimized/background one.
    /// </summary>
    private void FlashTaskbarButton()
    {
        try
        {
            if (!IsVisible)
                return;
            var info = new FlashWindowInfo
            {
                Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FlashWindowInfo>(),
                Hwnd = new WindowInteropHelper(this).Handle,
                Flags = FlashwTray,
                Count = 3,
                Timeout = 0,
            };
            FlashWindowEx(ref info);
        }
        catch (Exception ex)
        {
            _log.Warn($"Taskbar flash failed: {ex.Message}");
        }
    }

    private const uint FlashwTray = 0x0002; // FLASHW_TRAY: flash the taskbar button only

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashWindowInfo
    {
        public uint Size;
        public IntPtr Hwnd;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashWindowInfo info);

    /// <summary>OS window title (v0.5.0, S1 #12): composed in Core so the
    /// profile-name rule (only when more than one profile exists) is tested.</summary>
    private void ApplyWindowTitle()
    {
        var active = _settings.Profiles.FirstOrDefault(p => p.Id == _settings.ActiveProfileId);
        Title = WindowTitle.Compose(_pageTitle, active?.Name, _settings.Profiles.Count > 1);
    }

    private void OnSourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        // Multi-view tabs: the sender's view records its own freshest
        // page (S8 #71: what crash recovery restores for that tab);
        // the address bar and nav buttons follow the active view.
        var core = sender as CoreWebView2;
        var view = ViewForCore(core);
        var src = core?.Source ?? "";
        var inApp = src.Length > 0 && UrlPolicy.ClassifyNavigation(src) == LinkDisposition.InApp;
        if (inApp && view is not null)
            view.LastGoodUrl = src;
        SyncTabFromView(view);
        if (!IsActiveView(view)) return;
        AddressText.Text = Uri.TryCreate(src, UriKind.Absolute, out var u) ? u.Host : src;
        if (inApp)
            _lastGoodUrl = src;
        UpdateNavButtons();
    }

    private void OnFullScreenElementChanged(object? sender, object e)
    {
        // Page content (e.g. a video) asked for full screen. Only the
        // visible page may drive the window's full-screen state.
        if (!SenderIsActive(sender)) return;
        if (sender is CoreWebView2 core)
            SetFullScreen(core.ContainsFullScreenElement);
    }

    /// <summary>
    /// Process failures (S8 #71): the recovery coordinator decides —
    /// one automatic recovery per incident (reload the page for a
    /// renderer exit, recreate the web view for a browser exit), then
    /// the overlay. Non-fatal kinds (GPU, utility…) are WebView2's own
    /// to restart and only get logged; RenderProcessUnresponsive is
    /// the watchdog's (#80) case, not an automatic reload's.
    /// </summary>
    private async void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        var kind = Enum.TryParse<ProcessFailureKind>(e.ProcessFailedKind.ToString(), out var mapped)
            ? mapped
            : ProcessFailureKind.Other;
        // Multi-view tabs: the coordinator still decides (one
        // incident budget for the window), but the ACTION lands on
        // the view that failed — a background tab's dead renderer
        // reloads its own page, never the visible one.
        var view = ViewForCore(sender as CoreWebView2);
        var active = IsActiveView(view);
        _log.Error($"WebView2 process failed: {e.ProcessFailedKind} ({e.Reason})"
            + (view is null ? "" : active ? " [active tab]" : " [background tab]"));
        var decision = _recovery.OnProcessFailed(kind, DateTimeOffset.UtcNow);
        switch (decision)
        {
            case RecoveryDecision.ReloadPage:
                _log.Info("Recovery: reloading the page automatically (one automatic recovery per incident)");
                if (active)
                    SetStatus("The page stopped responding — reloading it");
                try
                {
                    var target = view?.LastGoodUrl
                        ?? Tabs.Tabs.FirstOrDefault(t => view is not null && t.Id == view.TabId)?.Url
                        ?? _lastGoodUrl ?? UrlPolicy.HomeUrl;
                    (sender as CoreWebView2)?.Navigate(target);
                }
                catch (Exception ex)
                {
                    _log.Warn($"Recovery reload failed: {ex.Message}");
                    if (active)
                        ShowCrashOverlay(e.ProcessFailedKind.ToString());
                    else if (view is not null)
                        DisposeTabView(view);
                }
                break;
            case RecoveryDecision.RecreateWebView:
                _log.Info("Recovery: recreating the web view automatically (one automatic recovery per incident)");
                if (active)
                    SetStatus("The web view stopped — rebuilding it");
                await RecreateWebViewAsync();
                break;
            case RecoveryDecision.ShowFailureOverlay:
                if (active)
                {
                    _log.Warn("Recovery: automatic recovery already used for this incident — showing the failure overlay");
                    ShowCrashOverlay(e.ProcessFailedKind.ToString());
                }
                else if (view is not null)
                {
                    // A background view beyond automatic recovery:
                    // drop the dead view — its tab rebuilds at its
                    // persisted URL when next shown.
                    _log.Warn("Recovery: a background tab's view failed beyond automatic recovery — it will rebuild when next shown");
                    DisposeTabView(view);
                }
                break;
            default:
                if (active)
                    SetStatus($"Web view problem: {e.ProcessFailedKind}");
                break;
        }
    }

    private void ShowCrashOverlay(string kindName)
    {
        _history.NoteClosedPage(_lastGoodUrl);
        ShowOverlay(
            "The page stopped responding",
            "Arena's web view closed unexpectedly, and the automatic recovery didn't fix it. Reloading usually does, and your work is saved in the cloud.",
            "Reload Arena", null);
        SetStatus($"Web view problem: {kindName}");
    }

    /// <summary>
    /// Recreate the web views after a browser-process exit (S8 #71):
    /// the process took the profile's shared environment with it, so
    /// EVERY tab view bound to it is dead. All views are disposed,
    /// the hidden retry view (same environment) is replaced, a fresh
    /// environment is built by the normal init, and the ACTIVE tab's
    /// view is recreated at its last page. Background tabs keep their
    /// persisted URLs and rebuild lazily when next shown — their
    /// in-page state is the honest cost of a browser-process crash,
    /// recorded in KNOWN_LIMITATIONS.
    /// </summary>
    private async Task RecreateWebViewAsync()
    {
        var restoreUrl = _activeView?.LastGoodUrl ?? _lastGoodUrl ?? UrlPolicy.HomeUrl;
        try
        {
            _watchdogTimer?.Stop();
            foreach (var view in _views.Values.ToList())
                DisposeTabView(view);
            Tabs.ClearLiveViews();
            _activeView = null;

            var oldRetry = RetryBrowser;
            ContentGrid.Children.Remove(oldRetry);
            try { oldRetry.Dispose(); } catch { /* same dead environment */ }
            var freshRetry = new Microsoft.Web.WebView2.Wpf.WebView2
            {
                Width = 1,
                Height = 1,
                Visibility = Visibility.Hidden,
                IsHitTestVisible = false,
                DefaultBackgroundColor = ThemeManager.BrowserBackground,
            };
            RetryBrowser = freshRetry;
            ContentGrid.Children.Add(freshRetry);

            _env = null;
            _webReady = false;
            _retryWebReady = false;
            await InitWebViewAsync(restoreUrl);
            _log.Info($"Web views recreated; restored {UrlPolicy.RedactForLog(restoreUrl)}");
        }
        catch (Exception ex)
        {
            _log.Error($"Web view recreation failed: {ex}");
            ShowCrashOverlay("BrowserProcessExited");
        }
    }

    // ───────────────────── hung-page watchdog (S8 #80) ─────────────────────

    /// <summary>
    /// The watchdog timer (S8 #80): every 15 s a trivial script ping
    /// with a 5 s timeout, decided by Core's WatchdogPolicy. It never
    /// runs while the web view is suspended (a sleeping renderer
    /// can't answer — that's not a hang), while locked, or after the
    /// mic was granted this session / while the page plays audio — a
    /// busy voice page must not be misjudged. Two consecutive misses
    /// show the Reload/Wait banner; nothing is ever auto-reloaded.
    /// </summary>
    private void StartWatchdog()
    {
        _watchdogTimer?.Stop();
        _watchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _watchdogTimer.Tick += OnWatchdogTick;
        _watchdogTimer.Start();
    }

    private async void OnWatchdogTick(object? sender, EventArgs e)
    {
        if (!_webReady || _isLocked || _tray.IsSuspended)
            return;
        if (_micGrantedThisSession)
            return; // S4 #35's heuristic: a voice session may be live
        bool alive;
        try
        {
            if (Browser.CoreWebView2.IsDocumentPlayingAudio)
                return; // streaming/voice playback — not evidence of a hang
            var ping = Browser.CoreWebView2.ExecuteScriptAsync("1");
            var finished = await Task.WhenAny(ping, Task.Delay(TimeSpan.FromSeconds(5)));
            alive = finished == ping && ping.IsCompletedSuccessfully;
        }
        catch
        {
            alive = false;
        }
        var decision = alive
            ? _watchdog.OnPingSucceeded(DateTimeOffset.UtcNow)
            : _watchdog.OnPingMissed(DateTimeOffset.UtcNow);
        if (decision == WatchdogDecision.ShowHungPrompt)
        {
            _log.Warn("Watchdog: the page hasn't answered two checks in a row — offering Reload / Wait (nothing is reloaded automatically)");
            WatchdogBanner.Visibility = Visibility.Visible;
        }
        else if (decision == WatchdogDecision.HideHungPrompt)
        {
            _log.Info("Watchdog: the page is answering again — banner hidden");
            WatchdogBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void OnWatchdogReload(object sender, RoutedEventArgs e)
    {
        _watchdog.OnReloadChosen();
        WatchdogBanner.Visibility = Visibility.Collapsed;
        _log.Info("Watchdog: user chose Reload");
        OnReload(this, new RoutedEventArgs());
    }

    private void OnWatchdogWait(object sender, RoutedEventArgs e)
    {
        _watchdog.Snooze(DateTimeOffset.UtcNow);
        WatchdogBanner.Visibility = Visibility.Collapsed;
        _log.Info("Watchdog: user chose Wait — quiet for 2 minutes");
        SetStatus("Page left as-is — the responsiveness check is paused for 2 minutes");
    }

    // ───────────────────────── UI actions ─────────────────────────

    private void UpdateNavButtons()
    {
        if (!_webReady) return;
        BackButton.IsEnabled = Browser.CanGoBack;
        ForwardButton.IsEnabled = Browser.CanGoForward;
        // The Left Rail's pair mirrors the toolbar's (same handlers,
        // same state) in the layout where the toolbar pair is hidden.
        RailBackButton.IsEnabled = BackButton.IsEnabled;
        RailForwardButton.IsEnabled = ForwardButton.IsEnabled;
    }

    /// <summary>
    /// The last line written into the status bar, for the duplicate check
    /// <see cref="SpeakableStatus"/> does (hardening pack) — a repeated
    /// line is one event, not two.
    /// </summary>
    private string? _lastStatusSpoken;

    // Hardening pack: ordinary saves are coalesced (a navigation every
    // few seconds must not rewrite settings.json each time), forced saves
    // are not, and the tally is a Diagnostics fact.
    private readonly SaveCoalescer _saveCoalescer = new();
    private readonly SettingsWriteStats _saveStats = new();
    private DispatcherTimer? _saveTimer;

    private void SetStatus(string text, string? right = null)
    {
        StatusText.Text = text;
        // Hardening pack: a screen-reader user now hears the ordinary
        // outcomes a sighted user reads off the bar (a failed copy, a
        // refused link, "Settings saved"). Core decides WHICH lines are
        // worth saying — progress chatter stays silent — and the setting
        // keeps it off for everyone who never asked for it.
        if (_settings.SpeakStatusMessages && SpeakableStatus.ShouldSpeak(text, _lastStatusSpoken))
        {
            var spoken = SpeakableStatus.Spoken(text);
            if (spoken.Length > 0)
                Announcer.Polite(spoken);
            _lastStatusSpoken = text;
        }
        // Enhancement pack: an empty right-hand segment falls back to the
        // pinned-mode label, so pinning stays visible through ordinary
        // status messages; a running download's detail and any explicit
        // right-hand segment always win.
        var effectiveRight = right;
        if (string.IsNullOrEmpty(effectiveRight) && !_downloads.IsActive)
            effectiveRight = PinnedMode.StatusLabel(_settings.PinnedModeId);
        StatusRight.Text = effectiveRight ?? "";
        // Shell layout (v0.2.0): in Compact Focus the pill IS the
        // status bar — it carries the same line (plus the right-hand
        // segment the bar would show), and its tooltip keeps the
        // full untruncated text one hover away.
        var pill = string.IsNullOrEmpty(effectiveRight) ? text : $"{text}  \u2022  {effectiveRight}";
        StatusPillText.Text = pill;
        StatusPill.ToolTip = pill;
    }

    private void ShowOverlay(string title, string body, string buttonText, Action? buttonOverride,
        string? errorStatus = null)
    {
        OverlayTitle.Text = title;
        OverlayBody.Text = body;
        // Enhancement pack: the raw WebView2 status, its plain cause and
        // the next step — shown only when a status was passed, so every
        // other overlay looks exactly as it always has.
        if (string.IsNullOrWhiteSpace(errorStatus))
        {
            OverlayCodeText.Visibility = Visibility.Collapsed;
            OverlayCodeText.Text = "";
        }
        else
        {
            OverlayCodeText.Text = $"{PackText.ErrorLookupHeader}: {ErrorCodeLookup.LineFor(errorStatus)}";
            OverlayCodeText.Visibility = Visibility.Visible;
        }
        OverlayButton.Content = buttonText;
        OverlayButton.Visibility = Visibility.Visible;
        Overlay.Visibility = Visibility.Visible;
        _overlayAction = buttonOverride;
        OverlayButton.Tag = buttonOverride is null ? "reload" : "custom";
    }

    private Action? _overlayAction;

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_suppressNavClick) { _suppressNavClick = false; return; }
        if (_webReady && Browser.CanGoBack) Browser.GoBack();
    }

    private void OnForward(object sender, RoutedEventArgs e)
    {
        if (_suppressNavClick) { _suppressNavClick = false; return; }
        if (_webReady && Browser.CanGoForward) Browser.GoForward();
    }

    private void OnReload(object sender, RoutedEventArgs e)
    {
        if (sender == OverlayButton && OverlayButton.Tag as string == "custom" && _overlayAction is not null)
        {
            _overlayAction();
            return;
        }
        Overlay.Visibility = Visibility.Collapsed;
        if (_webReady) Browser.Reload();
        else _ = InitWebViewAsync();
    }

    private void OnHome(object sender, RoutedEventArgs e)
    {
        if (_webReady) Browser.CoreWebView2.Navigate(UrlPolicy.HomeUrl);
    }

    private void OnZoomIn(object sender, RoutedEventArgs e) => StepZoom(up: true);

    /// <summary>
    /// Step the zoom and say what happened (enhancement pack 10). Both the
    /// toolbar buttons and Ctrl+= / Ctrl+- come through here, so the report
    /// cannot be present on one route and missing on the other. At a limit
    /// the line says so instead of naming a level that did not change.
    /// </summary>
    private void StepZoom(bool up)
    {
        if (!_webReady)
            return;
        var before = Browser.ZoomFactor;
        Browser.ZoomFactor = up
            ? ZoomMath.StepUp(before, _settings.ExtendedZoomRange)
            : ZoomMath.StepDown(before, _settings.ExtendedZoomRange);
        var after = Browser.ZoomFactor;
        var atLimit = Math.Abs(after - before) < 0.0001;
        SetStatus(ZoomMath.Report(after, atLimit, _settings.ExtendedZoomRange));
    }

    /// <summary>Reset to 100% and report it — the same line the steps produce.</summary>
    private void ResetZoom()
    {
        if (!_webReady)
            return;
        Browser.ZoomFactor = 1.0;
        SetStatus(ZoomMath.Report(1.0, atLimit: false, _settings.ExtendedZoomRange));
    }

    private void OnZoomOut(object sender, RoutedEventArgs e) => StepZoom(up: false);

    /// <summary>Enhancement pack: a named zoom preset from the View menu — offered only when the active range can hold it.</summary>
    private void OnZoomPreset(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem { Tag: string id } || ZoomPresets.Find(id) is not { } preset)
            return;
        ApplyZoomPreset(preset);
    }

    /// <summary>
    /// Set the zoom to a named level (v0.11.0: the View menu's presets and
    /// the palette's, one implementation). A level the active range cannot
    /// hold says so — the palette hides those, but a menu item and a stale
    /// id can still ask.
    /// </summary>
    private void ApplyZoomPreset(ZoomPreset preset)
    {
        if (!ZoomPresets.IsAvailable(preset, _settings.ExtendedZoomRange) || !_webReady)
        {
            SetStatus($"{preset.Display} isn't in the current zoom range — turn on the extended range in Settings");
            return;
        }
        Browser.ZoomFactor = preset.Factor;
        SetStatus($"Zoom {preset.Display}");
        _log.Info($"Zoom preset: {preset.Id} ({preset.Display})");
    }

    /// <summary>Enhancement pack: the session facts window — in memory, saved nowhere, nothing from the Arena page.</summary>
    private void OnSessionWindow(object sender, RoutedEventArgs e)
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        var invoker = FocusReturn.Capture();
        var window = new SessionWindow(_session, SessionAnnotation()) { Owner = this };
        ThemeManager.ApplyTitleBar(window);
        ShellTextScaling.Apply(window, _settings.ShellFontScale);
        window.ShowDialog();
        FocusReturn.Restore(invoker);
    }

    /// <summary>The extra line the Session window shows about the pinned mode (or an empty string when nothing is pinned).</summary>
    private string SessionAnnotation() =>
        PinnedMode.Resolve(_settings.PinnedModeId) is { } mode
            ? $"Pinned mode: {mode.Label} — click the status bar to jump back to it."
            : "";

    // ── Enhancement pack: pinned mode ──

    /// <summary>Pin the mode the page is on right now (⋯ → Pin this mode); the status bar gains one clickable label.</summary>
    private void OnPinCurrentMode(object sender, RoutedEventArgs e)
    {
        var mode = ArenaModes.ForUrl(Browser.Source?.ToString());
        if (mode is null)
        {
            SetStatus("This page isn't an Arena mode — open a mode, then pin it");
            return;
        }
        _settings.PinnedModeId = mode.Id;
        // A user-confirmed action saves at once (no coalescing).
        WriteSettingsNow();
        RefreshPinnedModeChrome();
        SetStatus($"Pinned {mode.Label} — click the status bar to come back to it");
        _log.Info($"Pinned mode: {mode.Id}");
    }

    private void OnUnpinMode(object sender, RoutedEventArgs e)
    {
        _settings.PinnedModeId = null;
        WriteSettingsNow();
        RefreshPinnedModeChrome();
        SetStatus("Mode unpinned");
        _log.Info("Pinned mode cleared");
    }

    private void OnGoPinnedMode(object sender, RoutedEventArgs e)
    {
        if (PinnedMode.Resolve(_settings.PinnedModeId) is { } mode)
            NavigateArenaMode(mode.Id);
    }

    private void OnStatusRightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (PinnedMode.Resolve(_settings.PinnedModeId) is { } mode)
            NavigateArenaMode(mode.Id);
    }

    /// <summary>Keep the pinned-mode menu items and the status label in step with the setting (every path that changes it calls this).</summary>
    private void RefreshPinnedModeChrome()
    {
        var mode = PinnedMode.Resolve(_settings.PinnedModeId);
        PinModeItem.Header = mode is null ? "Pin this mode" : $"Pin this mode (now: {mode.Label})";
        UnpinModeItem.Visibility = mode is null ? Visibility.Collapsed : Visibility.Visible;
        GoPinnedModeItem.Visibility = mode is null ? Visibility.Collapsed : Visibility.Visible;
        GoPinnedModeItem.Header = mode is null ? "Go to pinned mode" : $"Go to pinned mode ({mode.Label})";
        StatusRight.ToolTip = mode is null ? null : PinnedMode.Tooltip(mode);
        // The label is a button only when there is something to jump to:
        // a hand cursor and the brighter ink say so, the plain status
        // text stays plain when nothing is pinned.
        StatusRight.Cursor = mode is null
            ? System.Windows.Input.Cursors.Arrow
            : System.Windows.Input.Cursors.Hand;
        StatusRight.Foreground = (System.Windows.Media.Brush)FindResource(
            mode is null ? "FaintBrush" : "MutedBrush");
        RefreshPinnedStatus();
    }

    /// <summary>
    /// Keep the ⋯ menu's key hints in step with the user's remappings
    /// (v0.7.0). Settings and Home are remappable, so a hardcoded
    /// "Ctrl+," or "Alt+Home" in the markup would quietly become a lie
    /// the moment someone rebinds them; the fixed keys (Back, Forward,
    /// Reload) never move and are left alone. Called wherever shortcuts
    /// can change — startup and Settings OK.
    /// </summary>
    private void RefreshMenuGestures()
    {
        SettingsItem.InputGestureText =
            ShortcutBindings.EffectiveGesture(ShortcutCatalog.SettingsId, _settings.ShortcutOverrides).DisplayText();
        HomeItem.InputGestureText =
            ShortcutBindings.EffectiveGesture(ShortcutCatalog.HomeId, _settings.ShortcutOverrides).DisplayText();
    }

    /// <summary>The pinned label shares the status bar's right-hand segment with download detail; the download detail wins while a transfer is running.</summary>
    private void RefreshPinnedStatus()
    {
        if (_downloads.IsActive)
            return;
        var label = PinnedMode.StatusLabel(_settings.PinnedModeId);
        StatusRight.Text = label ?? "";
    }

    private void OnOpenInBrowser(object sender, RoutedEventArgs e)
    {
        var src = Browser.Source?.ToString();
        if (!string.IsNullOrEmpty(src)) OpenExternal(src);
    }

    private void OnMenu(object sender, RoutedEventArgs e) => OpenMoreMenu(MenuButton);

    /// <summary>The Left Rail's ⋯ button: the same More menu, anchored to the rail button — in that layout the toolbar's own ⋯ button is hidden.</summary>
    private void OnRailMenu(object sender, RoutedEventArgs e) => OpenMoreMenu(RailMenuButton);

    private void OpenMoreMenu(FrameworkElement target)
    {
        // Pop-up menus live outside the window's tree, so S5 #46 scales
        // this one explicitly each time it opens.
        ShellTextScaling.Apply(MoreMenu, _settings.ShellFontScale);
        // S7 #64: "Lock now" exists only while a lock is set (and this
        // menu can't be open while locked — the window is hidden then).
        LockNowItem.Visibility = AppLock.IsLockActive(_settings) && !_isLocked
            ? Visibility.Visible
            : Visibility.Collapsed;
        MoreMenu.PlacementTarget = target;
        MoreMenu.IsOpen = true;
    }

    /// <summary>The Left Rail's mode buttons: the same ArenaModes dispatch as Ctrl+1…Ctrl+9 and the ⋯ menu's Arena modes submenu — the button's Tag carries the mode id.</summary>
    private void OnRailArenaMode(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button && button.Tag is string modeId)
            NavigateArenaMode(modeId);
    }

    /// <summary>
    /// The Left Rail's profile button: a switch-profile menu built
    /// exactly like the ⋯ menu's submenu (active checked + disabled,
    /// accent dot), anchored to the rail button. Switching restarts
    /// the app, like every other profile surface.
    /// </summary>
    private void OnRailProfiles(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = RailProfilesButton };
        foreach (var p in _settings.Profiles)
        {
            var id = p.Id;
            var item = new MenuItem
            {
                Header = Profiles.MenuLabel(p),
                IsChecked = id == _settings.ActiveProfileId,
                IsEnabled = id != _settings.ActiveProfileId,
            };
            if (ProfileColors.HexFor(p.DisplayColor) is { } hex)
            {
                item.Icon = new System.Windows.Shapes.Ellipse
                {
                    Width = 10,
                    Height = 10,
                    Fill = new System.Windows.Media.SolidColorBrush(
                        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)),
                };
            }
            item.Click += (_, _) => SwitchToProfileFromMenu(id);
            menu.Items.Add(item);
        }
        ShellTextScaling.Apply(menu, _settings.ShellFontScale);
        menu.IsOpen = true;
    }

    // ───────────────────────── settings (v0.2.0) ─────────────────────────

    /// <summary>
    /// The Settings window's test-notification button (S10 #92): the
    /// tray shows the balloon (sent even under quiet hours/DND because
    /// the user asked) and the Core line reports the outcome — naming
    /// the suppression automatic notifications are under, if any.
    /// </summary>
    private string RunTestNotification()
    {
        var (suppression, shown) = _tray.ShowTestNotification();
        return GuidedSelfTests.NotificationLine(suppression, shown);
    }

    private void OnSettings(object sender, RoutedEventArgs e) => OpenSettings();

    /// <summary>
    /// Open Settings, optionally landing on a section (S10 #91: the
    /// Help pages point at the section their fix lives in — the clone
    /// carries the section id into the window's own restore-scroll, and
    /// Cancel discards it like every other clone edit).
    /// </summary>
    private void OpenSettings(string? sectionId = null)
    {
        var clone = _settings.Clone();
        if (sectionId is not null && SettingsSearch.IsKnownSection(sectionId))
            clone.SettingsLastSection = sectionId;
        SettingsWindow dialog;
        try
        {
            dialog = new SettingsWindow(clone, _log, _privacyGateway, SwitchToProfile,
                audit: Audit,
                notificationTest: RunTestNotification,
                globalHotkeyStatus: () => _hotkeyManager?.StatusText ?? "") { Owner = this };
        }
        catch (Exception ex)
        {
            // v0.13.0: Settings failing to construct used to surface as a bare
            // "unexpected error" box with no clue which window or why. Say what
            // could not open, and hand over the report.
            _log.Error($"Settings window creation failed: {ex}");
            CrashPresenter.ShowText(this, _log,
                "Settings could not open.",
                $"The Settings window failed while it was being built: {CrashReport.Summary(ex)}");
            return;
        }
        // S6 #56: closing Settings returns focus to whatever invoked it
        // (usually the page itself).
        if (FocusReturn.ShowDialog(dialog) != true)
            return;

        var removedProfileIds = _settings.Profiles
            .Select(p => p.Id)
            .Where(id => clone.Profiles.All(p => p.Id != id))
            .ToList();

        _settings.CloseToTray = clone.CloseToTray;
        _settings.StartWithWindows = clone.StartWithWindows;
        _settings.StartMinimizedToTray = clone.StartMinimizedToTray;
        _settings.SuspendWhenInTray = clone.SuspendWhenInTray;
        _settings.TraySuspendTimeout = clone.TraySuspendTimeout;
        _settings.TraySingleClickRestore = clone.TraySingleClickRestore;
        _settings.FlashTaskbarOnAttention = clone.FlashTaskbarOnAttention;
        _settings.QuietHoursEnabled = clone.QuietHoursEnabled;
        _settings.QuietHoursStartMinutes = clone.QuietHoursStartMinutes;
        _settings.QuietHoursEndMinutes = clone.QuietHoursEndMinutes;
        _settings.CheckForUpdates = clone.CheckForUpdates;
        // S9: update channel/frequency/snooze + What's New opt-out.
        // (State records — last check, last seen, kept installers —
        // are NOT adopted: they live outside the Settings dialog.)
        _settings.UpdateChannel = clone.UpdateChannel;
        _settings.UpdateCheckFrequency = clone.UpdateCheckFrequency;
        _settings.UpdateSnoozedUntilUtc = clone.UpdateSnoozedUntilUtc;
        _settings.ShowWhatsNew = clone.ShowWhatsNew;
        _settings.AskWhereToSave = clone.AskWhereToSave;
        _settings.NotifyWhenDownloadCompletes = clone.NotifyWhenDownloadCompletes;
        _settings.DownloadHistoryCap = clone.DownloadHistoryCap;
        _settings.CollisionPolicy = clone.CollisionPolicy;
        _settings.DownloadsFolder = clone.DownloadsFolder;
        _settings.ZoomFactor = clone.ZoomFactor;
        _settings.Profiles = clone.Profiles;
        _settings.ActiveProfileId = clone.ActiveProfileId;
        _settings.LastUrlByProfile = clone.LastUrlByProfile;
        _settings.PendingProfileFolderDeletions = clone.PendingProfileFolderDeletions;
        _settings.AlwaysOnTop = clone.AlwaysOnTop;
        // S5: appearance + Settings-window memory ride the same adoption.
        _settings.Theme = clone.Theme;
        _settings.AccentColor = clone.AccentColor;
        _settings.ShellFontScale = clone.ShellFontScale;
        _settings.ShellLayout = clone.ShellLayout;
        _settings.ToolbarOrder = clone.ToolbarOrder;
        _settings.ToolbarHidden = clone.ToolbarHidden;
        // Enhancement pack: the pinned mode and the toolbar-dimming
        // preference ride the same adoption; both take effect at once.
        _settings.PinnedModeId = clone.PinnedModeId;
        _settings.DimToolbarWhenReading = clone.DimToolbarWhenReading;
        _settings.SettingsLastSection = clone.SettingsLastSection;
        _settings.SettingsWindowWidth = clone.SettingsWindowWidth;
        _settings.SettingsWindowHeight = clone.SettingsWindowHeight;
        _settings.FirstRunCompleted = clone.FirstRunCompleted;
        // S6: shortcut remaps, reduce motion, extended zoom range.
        _settings.ShortcutOverrides = clone.ShortcutOverrides;
        _settings.ReduceMotion = clone.ReduceMotion;
        _settings.ExtendedZoomRange = clone.ExtendedZoomRange;
        // S7: the autofill toggles (#68, applied live just below) and
        // the app-lock record + switches (#64 — write-through from the
        // Privacy section's own dialogs, adopted here like everything
        // else so Cancel in Settings discards a removal too).
        _settings.PasswordAutosaveEnabled = clone.PasswordAutosaveEnabled;
        _settings.GeneralAutofillEnabled = clone.GeneralAutofillEnabled;
        _settings.AppLockEnabled = clone.AppLockEnabled;
        _settings.AppLockSalt = clone.AppLockSalt;
        _settings.AppLockHash = clone.AppLockHash;
        _settings.AppLockIterations = clone.AppLockIterations;
        _settings.AppLockOnTrayHide = clone.AppLockOnTrayHide;
        _settings.AppLockIdleMinutes = clone.AppLockIdleMinutes;
        // S11: the global hotkey (#96) and the arenadesktop:// links
        // toggle (#99) — both take effect on OK below, not at the
        // next launch: the hotkey re-registers (freeing the old
        // combination) and the registration syncs to the toggle.
        _settings.GlobalHotkeyEnabled = clone.GlobalHotkeyEnabled;
        _settings.GlobalHotkeyGesture = clone.GlobalHotkeyGesture;
        _settings.RegisterProtocolLinks = clone.RegisterProtocolLinks;
        _settings.SimpleMode = clone.SimpleMode;
        // Shared folder (2026-12-01): the bridge toggle + picked
        // folder; live-applied below with the other OK effects.
        _settings.SharedFolderEnabled = clone.SharedFolderEnabled;
        _settings.SharedFolderPath = clone.SharedFolderPath;
        _settings.Sanitized();
        if (_webReady)
        {
            // #68 live apply: the value is shared per WebView2
            // profile, so setting it on the running view covers the
            // profile (see DECISIONS).
            Browser.CoreWebView2.Settings.IsPasswordAutosaveEnabled = _settings.PasswordAutosaveEnabled;
            Browser.CoreWebView2.Settings.IsGeneralAutofillEnabled = _settings.GeneralAutofillEnabled;
        }
        Topmost = _settings.AlwaysOnTop;
        PinItem.IsChecked = _settings.AlwaysOnTop;
        Autostart.Sync(_settings.StartWithWindows);
        // S5 #43/#44/#45/#46 take effect immediately on OK.
        ThemeManager.Apply(_settings);
        ApplyToolbarLayout();
        ApplyShellLayout();
        ApplySimpleMode();
        ShellTextScaling.Apply(this, _settings.ShellFontScale);
        // Enhancement pack: the pinned mode and toolbar dimming apply
        // immediately on OK, like the rest of Appearance.
        RefreshPinnedModeChrome();
        RefreshMenuGestures();
        RefreshToolbarOpacity();
        if (_webReady)
            Browser.ZoomFactor = EffectiveZoom();
        if (!_settings.SuspendWhenInTray)
            _tray.CancelPendingSuspend();
        // Settings OK is a user-confirmed moment: write now, not later.
        WriteSettingsNow();
        RefreshProfileIndicator();
        // Shared folder live apply: every live view adds/removes the
        // bridge script to match the new toggle (handler checks are
        // per-message, so an off takes effect immediately).
        RefreshSharedFolderBridge();
        // S11 #96/#99 live apply (see the adoption above).
        _hotkeyManager?.Apply(_settings);
        ProtocolRegistration.Sync(_settings, _log);
        // Enhancement pack 10: the idle watchdog follows the setting the
        // moment OK is pressed — switched on it starts, switched off it
        // stops rather than firing one last time.
        SyncIdleLockTimer();

        // Delete the data folders of profiles removed in the dialog. When
        // a folder can't be deleted now — it's the one this process is
        // running (WebView2 holds it open), or the delete fails — the id
        // is queued and the NEXT launch deletes it before any WebView2
        // environment exists (S3 #28).
        var queuedAny = false;
        foreach (var id in removedProfileIds)
        {
            if (AppPaths.ProfileDir(id) == _profileDir)
            {
                _log.Info($"Profile {id} removed while running; folder deletion deferred to next launch");
                Profiles.QueuePendingDeletion(_settings, id);
                queuedAny = true;
                continue;
            }
            try
            {
                var dir = AppPaths.ProfileDir(id);
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
                _log.Info($"Removed profile {id}; deleted its data folder");
            }
            catch (Exception ex)
            {
                _log.Warn($"Removing profile {id} folder failed (deferred to next launch): {ex.Message}");
                Profiles.QueuePendingDeletion(_settings, id);
                queuedAny = true;
            }
        }
        if (queuedAny)
        {
            try { SettingsStore.Save(AppPaths.SettingsPath, _settings); }
            catch (Exception ex) { _log.Warn($"Saving deferred-deletion queue failed: {ex.Message}"); }
        }
        _log.Info("Settings updated");
    }

    /// <summary>
    /// Profile switching restarts the app: a WebView2 environment is bound to
    /// its data folder for the process lifetime. Persists the dialog's
    /// profile state, relaunches detached after a short delay (the single-
    /// instance mutex frees as this process exits), and exits.
    /// </summary>
    private void SwitchToProfile(AppSettings workingClone, string targetProfileId)
    {
        _settings.Profiles = workingClone.Profiles;
        _settings.ActiveProfileId = targetProfileId;
        _settings.Sanitized();
        // Force: the app is about to restart, so a deferred write would
        // simply never happen.
        FlushSettings();
        Audit(AuditLog.ProfileSwitch, $"to profile {targetProfileId}");
        _log.Info($"Switching to profile {targetProfileId}; restarting");
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                Process.Start(new ProcessStartInfo(
                    "cmd.exe",
                    $"/c timeout /t 2 /nobreak > NUL & start \"\" \"{exe}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Profile-switch relaunch failed (start the app manually): {ex.Message}");
        }
        ExitApp();
    }

    /// <summary>
    /// The ⋯ menu / tray "Switch profile" action (S3 #25): confirms, then
    /// runs the exact same persist-and-restart flow as the Settings
    /// switch. The clone argument SwitchToProfile expects is the live
    /// settings here — it only reads the profile list from it.
    /// </summary>
    private void SwitchToProfileFromMenu(string targetProfileId)
    {
        var target = _settings.Profiles.FirstOrDefault(p => p.Id == targetProfileId);
        if (target is null || targetProfileId == _settings.ActiveProfileId)
            return;
        var invoker = FocusReturn.Capture();
        var confirm = System.Windows.MessageBox.Show(this,
            $"Switch to profile \"{target.Name}\"?\n\n" +
            "ArenaDesktop restarts now with that profile's sign-in.",
            "Switch profile", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
        {
            FocusReturn.Restore(invoker);
            return;
        }
        SwitchToProfile(_settings, targetProfileId);
    }

    /// <summary>Rebuild the ⋯ menu's Switch-profile submenu (S3 #25): active checked + disabled, accent dot as a real colored ellipse.</summary>
    private void RebuildSwitchProfileMenu()
    {
        SwitchProfileItem.Items.Clear();
        SwitchProfileItem.IsEnabled = _settings.Profiles.Count > 1;
        foreach (var p in _settings.Profiles)
        {
            var id = p.Id;
            var item = new MenuItem
            {
                Header = Profiles.MenuLabel(p),
                IsChecked = id == _settings.ActiveProfileId,
                IsEnabled = id != _settings.ActiveProfileId,
            };
            if (ProfileColors.HexFor(p.DisplayColor) is { } hex)
            {
                item.Icon = new System.Windows.Shapes.Ellipse
                {
                    Width = 10,
                    Height = 10,
                    Fill = new System.Windows.Media.SolidColorBrush(
                        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)),
                };
            }
            item.Click += (_, _) => SwitchToProfileFromMenu(id);
            SwitchProfileItem.Items.Add(item);
        }
    }

    /// <summary>Shows the active profile name in the ⋯ menu and tray tooltip when more than one profile exists.</summary>
    private void RefreshProfileIndicator()
    {
        var active = _settings.Profiles.FirstOrDefault(p => p.Id == _settings.ActiveProfileId);
        var multi = _settings.Profiles.Count > 1;
        RailProfilesButton.IsEnabled = multi;
        ProfileItem.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        ProfileSeparator.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        if (multi && active is not null)
            ProfileItem.Header = $"Profile: {Profiles.MenuLabel(active)}";
        _tray.SetText(multi && active is not null ? $"ArenaDesktop — {Profiles.MenuLabel(active)}" : "ArenaDesktop");
        // S4 #37: the tray icon carries the active profile's tint.
        _tray.SetProfileColor(active?.DisplayColor);
        RebuildSwitchProfileMenu();
        ApplyWindowTitle();
        // S4 #33: the Jump List mirrors the profile list.
        JumpListBuilder.Apply(_settings, _log);
    }

    // ───────────────────────── context menu (v0.3.0) ─────────────────────────

    /// <summary>
    /// Adds link actions to WebView2's own context menu (which stays
    /// enabled): right-clicking a link gains "Open link in browser" —
    /// the same external-browser route the link policy uses — and
    /// "Copy link address".
    /// </summary>
    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        try
        {
            var target = e.ContextMenuTarget;
            if (!target.HasLinkUri || string.IsNullOrWhiteSpace(target.LinkUri))
                return;
            var linkUri = target.LinkUri;
            // The requesting view's environment (the one shared
            // environment, whichever tab asked).
            var env = (sender as CoreWebView2)?.Environment ?? _env!;

            var openItem = env.CreateContextMenuItem(
                "Open link in browser", null, CoreWebView2ContextMenuItemKind.Command);
            openItem.CustomItemSelected += (_, _) => OpenExternal(linkUri);

            var copyItem = env.CreateContextMenuItem(
                "Copy link address", null, CoreWebView2ContextMenuItemKind.Command);
            copyItem.CustomItemSelected += (_, _) =>
            {
                try { System.Windows.Clipboard.SetText(linkUri); }
                catch { /* clipboard busy — nothing sensible to do */ }
            };

            e.MenuItems.Insert(0, openItem);
            e.MenuItems.Insert(1, copyItem);
        }
        catch (Exception ex)
        {
            _log.Warn($"Context menu extension failed: {ex.Message}");
        }
    }

    // ─────────────────── v0.11.0 Slice 7 (privacy & security) ───────────────────

    /// <summary>The host of a URL for the privacy counters ("" when unparsable — the counter then reads as scheme-only).</summary>
    private static string? HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null;

    /// <summary>The scheme of a URL for the privacy counters ("unknown" when unparsable).</summary>
    private static string SchemeOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Scheme : "unknown";

    /// <summary>
    /// Count one blocked thing for the privacy report (#67) and persist
    /// immediately — the file is tiny and blocks are rare, so durability
    /// beats batching. Counts + host only, by construction of the model.
    /// </summary>
    /// <summary>Write one user-facing audit-log entry (slice E). Never throws.</summary>
    internal void Audit(string kind, string detail) =>
        AuditLog.Record(AppPaths.AuditLogPath, kind, detail);

    private void RecordPrivacy(PrivacyEventCategory category, string kind, string? host)
    {
        if (category == PrivacyEventCategory.DeniedPermission)
            Audit(AuditLog.PermissionDenied, $"{kind} for {host ?? "unknown host"}");
        try
        {
            _privacyStats.Record(category, kind, host, DateTimeOffset.UtcNow);
            PrivacyStatsStore.Save(AppPaths.PrivacyStatsPath, _privacyStats);
        }
        catch (Exception ex)
        {
            _log.Warn($"Privacy report save failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The gateway's callback after the RUNNING profile was cleared
    /// (#61): a cookies/all clear signed this profile out, so land on
    /// the home page like the old all-or-nothing clear did; a cache
    /// clear needs no navigation.
    /// </summary>
    private void OnActiveProfileCleared(ClearDataChoice choice)
    {
        if (choice == ClearDataChoice.Cache || !_webReady)
            return;
        Browser.CoreWebView2.Navigate(UrlPolicy.HomeUrl);
        SetStatus("Browsing data cleared — sign in to Arena to continue");
    }

    /// <summary>
    /// Certificate errors (#69): ask, every time, in plain language.
    /// "Continue anyway" is remembered per host for THIS session only
    /// (WebView2 also caches an AlwaysAllow for the session; the app's
    /// own cache mirrors it so repeat errors don't re-ask) — nothing
    /// is persisted, so a restart forgets it. The default is Go back.
    /// </summary>
    private void OnServerCertificateErrorDetected(
        object? sender, CoreWebView2ServerCertificateErrorDetectedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var host = HostOf(e.RequestUri) ?? "(unknown host)";
            if (_certDecisions.TryGetValue(host, out var remembered))
            {
                e.Action = remembered
                    ? CoreWebView2ServerCertificateErrorAction.AlwaysAllow
                    : CoreWebView2ServerCertificateErrorAction.Cancel;
                return;
            }
            _log.Warn($"Certificate error for {host}: {e.ErrorStatus}");
            var details = "";
            try
            {
                var cert = e.ServerCertificate;
                details = $"\n\nCertificate: {cert.Subject}\nIssued by: {cert.Issuer}\n" +
                          $"Valid: {cert.ValidFrom:yyyy-MM-dd} to {cert.ValidTo:yyyy-MM-dd}";
            }
            catch { /* the explainer + error name still carry the dialog */ }
            var invoker = FocusReturn.Capture();
            var answer = System.Windows.MessageBox.Show(this,
                $"A certificate problem was found for {host}.\n\n" +
                $"{ConnectionInfo.CertificateErrorExplainer}\n\n" +
                $"{ConnectionInfo.DescribeCertificateError(e.ErrorStatus.ToString())}{details}\n\n" +
                "Go back (recommended), or continue anyway? Continuing applies to this site " +
                "for the rest of this session only — restarting ArenaDesktop forgets it.",
                "Certificate warning", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No);
            FocusReturn.Restore(invoker);
            var proceed = answer == MessageBoxResult.Yes;
            _certDecisions[host] = proceed;
            _log.Info(proceed
                ? $"User continued past a certificate error for {host} (this session only)"
                : $"User went back at a certificate error for {host}");
            e.Action = proceed
                ? CoreWebView2ServerCertificateErrorAction.AlwaysAllow
                : CoreWebView2ServerCertificateErrorAction.Cancel;
        }
        catch (Exception ex)
        {
            _log.Warn($"Certificate dialog failed; blocking the page: {ex.Message}");
            e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>The padlock dialog (#69): the current connection's facts, from the ⋯ menu.</summary>
    private async void OnConnectionSecurity(object sender, RoutedEventArgs e)
    {
        var url = _webReady ? Browser.Source?.ToString() : null;
        var lines = ConnectionInfo.SecurityLine(url);
        var version = _privacyGateway.RuntimeVersion;
        lines += $"\n\nWebView2 runtime: {version ?? "(unknown)"}";
        var continuedHosts = _certDecisions.Where(kv => kv.Value).Select(kv => kv.Key).ToList();
        if (continuedHosts.Count > 0)
        {
            lines += $"\n\nThis session, you chose to continue past certificate warnings for: " +
                     $"{string.Join(", ", continuedHosts)}. Restarting ArenaDesktop forgets those choices.";
        }
        var canForget = continuedHosts.Count > 0 && _webReady;
        var invoker = FocusReturn.Capture();
        var answer = System.Windows.MessageBox.Show(this, lines, "Connection security",
            canForget ? MessageBoxButton.YesNo : MessageBoxButton.OK,
            MessageBoxImage.Information);
        FocusReturn.Restore(invoker);
        if (canForget && answer == MessageBoxResult.Yes)
        {
            try
            {
                await Browser.CoreWebView2.ClearServerCertificateErrorActionsAsync();
                _certDecisions.Clear();
                _log.Info("Session certificate-error choices forgotten from the connection dialog");
                SetStatus("Certificate choices forgotten — you'll be asked again");
            }
            catch (Exception ex)
            {
                _log.Warn($"Forgetting certificate choices failed: {ex.Message}");
            }
        }
    }

    /// <summary>The log viewer (#66): the log itself plus its redaction audit.</summary>
    private void OnViewLog(object sender, RoutedEventArgs e)
    {
        var dialog = new LogViewerWindow { Owner = this };
        dialog.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(dialog);
        ShellTextScaling.Apply(dialog, _settings.ShellFontScale);
        FocusReturn.ShowDialog(dialog);
    }

    // ─────────────────── #64 app lock ───────────────────
    //
    // The lock gates SURFACES, not the engine: the window hides, every
    // other window closes, the tray goes plain, and downloads in
    // flight keep running behind the lock. WebView2 is never touched
    // by a mid-session lock; at startup it isn't even created until
    // unlock (App's gate for visible launches; the deferred-init path
    // below for tray launches).

    /// <summary>"Lock now" (⋯ menu + tray menu): engage the lock and show the lock screen.</summary>
    private void LockNow()
    {
        if (_isLocked || !AppLock.IsLockActive(_settings))
            return;
        EngageLock(presentUi: true);
    }

    private void OnLockNow(object sender, RoutedEventArgs e) => LockNow();

    /// <summary>
    /// Engage the lock: hide the window (through the tray path, so the
    /// suspend timer arms as usual), close every other window (a
    /// secondary window or the Downloads window must not stay readable
    /// behind the lock), and flip the tray to its locked presentation.
    /// </summary>
    private void EngageLock(bool presentUi)
    {
        if (_isLocked)
            return;
        _isLocked = true;
        // Every other lock path clears the idle reason: only the watchdog
        // sets it again below, so an unlock after "Lock now" or the
        // tray-hide lock can never claim the app locked itself.
        _lockedAfterIdleMinutes = null;
        // No idle observation can matter while locked, and a stopped timer
        // is one less thing asking the OS a question every 30 seconds.
        _idleLockTimer?.Stop();
        _log.Info("App locked");
        foreach (var other in System.Windows.Application.Current.Windows.OfType<Window>().ToList())
        {
            if (other == this || other is LockWindow)
                continue;
            try { other.Close(); }
            catch (Exception ex) { _log.Warn($"Closing a window for the app lock failed: {ex.Message}"); }
        }
        _tray.SetLocked(true);
        if (IsVisible)
        {
            Hide();
            _tray.OnHidden(showBalloon: false);
        }
        if (presentUi)
            PresentLockWindow();
    }

    // ───────────────────── idle lock (enhancement pack 10) ─────────────────────

    /// <summary>
    /// Start or stop the idle watchdog to match the setting. Called when
    /// settings are applied and after an unlock, so turning the delay off
    /// stops the timer immediately instead of letting one last tick fire.
    /// </summary>
    private void SyncIdleLockTimer()
    {
        var enabled = IdleLock.IsEnabled(_settings.AppLockIdleMinutes)
                      && AppLock.IsLockActive(_settings);
        if (!enabled)
        {
            _idleLockTimer?.Stop();
            return;
        }
        if (_idleLockTimer is null)
        {
            _idleLockTimer = new DispatcherTimer { Interval = IdleCheckInterval };
            _idleLockTimer.Tick += OnIdleLockTick;
        }
        _idleLockTimer.Start();
    }

    /// <summary>
    /// One idle observation. The decision itself lives in Core
    /// (<see cref="IdleLock.Decide"/>) so the four reasons it can decline
    /// are pinned by tests; this method only asks the OS and acts.
    ///
    /// <c>_isLocked</c> is passed in rather than checked here because the
    /// decision has to consider it — an idle tick while already locked
    /// must do nothing at all, or the handler would keep re-locking a
    /// locked app every 30 seconds.
    /// </summary>
    private void OnIdleLockTick(object? sender, EventArgs e)
    {
        var decision = IdleLock.Decide(
            _settings.AppLockIdleMinutes,
            IdleTime.SinceLastInput(),
            AppLock.IsLockActive(_settings),
            _isLocked);
        if (!decision.ShouldLock)
        {
            // Logged once per reason-change would be ideal, but the reasons
            // that matter are the unusual ones; "not idle enough" is the
            // normal case and stays silent.
            if (decision.Why is IdleLock.Reason.UnknownIdle or IdleLock.Reason.NotConfigured)
                _log.Warn($"Idle lock declined: {decision.Why}");
            return;
        }
        _log.Info($"Idle lock: no input for {IdleLock.Threshold(_settings.AppLockIdleMinutes).TotalMinutes:0} minutes — locking");
        // Not "LockNow": that requires the user to have asked for it, and a
        // background lock should not steal focus with a lock screen the way
        // an explicit Lock now does. Hiding to the tray is the same end
        // state the tray-hide lock produces, and the tray icon reopens the
        // lock screen.
        EngageLock(presentUi: false);
        // Set after EngageLock, which clears it: this is the only path
        // allowed to claim the app locked itself. Remembered rather than
        // announced because the window is gone a moment later — see
        // _lockedAfterIdleMinutes.
        _lockedAfterIdleMinutes = IdleLock.Sanitize(_settings.AppLockIdleMinutes);
    }

    /// <summary>Show (or re-focus) the lock screen. Closing it without unlocking leaves the app locked in the tray.</summary>
    private void PresentLockWindow()
    {
        if (_lockWindow is not null)
        {
            _lockWindow.Activate();
            return;
        }
        if (!AppLock.TryGetRecord(_settings, out var record) || record is null)
        {
            // The record vanished under us (settings edited while
            // running): fail open rather than strand the user.
            _log.Warn("App lock record missing while locked — unlocking (fail-open)");
            _isLocked = false;
            _tray.SetLocked(false);
            ShowFromTray();
            return;
        }
        // v0.9.0: the prompt pad is a window of its own and can hold text
        // the user would not want on screen behind a lock. Hide it on the
        // way in rather than closing it, so unlocking brings the box back
        // exactly as it was.
        if (_promptPadWindow is { IsVisible: true })
        {
            _promptPadWindow.Hide();
            _promptPadHiddenForLock = true;
        }
        var window = new LockWindow(record, _lockThrottle, exitOnClose: false) { Owner = this };
        ShellTextScaling.Apply(window, _settings.ShellFontScale);
        _lockWindow = window;
        window.Closed += (_, _) =>
        {
            _lockWindow = null;
            if (window.Unlocked)
                OnAppUnlocked();
            // Not unlocked: the app stays in the tray, locked — the
            // tray icon reopens this screen (ShowFromTray routes here).
        };
        window.Show();
        window.Activate();
    }

    /// <summary>Unlock: restore the tray presentation, run the deferred startup init if this was a locked launch, and show the window.</summary>
    private async void OnAppUnlocked()
    {
        _isLocked = false;
        _tray.SetLocked(false);
        _log.Info("App unlocked");
        // The idle clock restarts from the unlock: the user is demonstrably
        // present, and the watchdog stopped itself while locked.
        SyncIdleLockTimer();
        if (_initDeferred)
        {
            _initDeferred = false;
            await InitWebViewAsync();
            MaybeAutoCheckForUpdates();
        }
        // v0.9.0: a pad that was open when the app locked comes back with
        // the text it was holding. Shown before the main window so the
        // unlock ends with the window in front, not the pad.
        if (_promptPadHiddenForLock)
        {
            _promptPadHiddenForLock = false;
            if (_promptPadWindow is not null && !_promptPadWindow.IsVisible)
                _promptPadWindow.Show();
        }
        // ShowFromTray drains whatever queued behind the lock (S11
        // #99/#100) — one intent, the newest: the queue is last-wins
        // by design, so an unlock never replays a backlog.
        ShowFromTray();
        // Say why the lock was up, now that there is a window to say it
        // in. A queued intent may already have written its own status, so
        // this is only the fallback — it must not overwrite real news.
        if (_lockedAfterIdleMinutes is { } idleMinutes)
        {
            _lockedAfterIdleMinutes = null;
            SetStatus($"Locked itself after {idleMinutes} minutes with no input.");
        }
    }

    // ─────────────────── S11: hotkey, intents, dictate, drop ───────────────────

    /// <summary>
    /// One press of the global hotkey (S11 #96). Core's DecideToggle
    /// owns the matrix (lock > modal > foreground toggle); this only
    /// reads the live state and runs the outcome. "Bring forward" and
    /// "show" are both ShowFromTray — it activates without ever
    /// hiding, which is exactly what the modal case requires.
    /// </summary>
    private void OnGlobalHotkeyPressed()
    {
        var modalOpen = System.Windows.Application.Current.Windows.OfType<Window>()
            .Any(w => w != this && w is not LockWindow && w.IsVisible);
        var foreground = _hotkeyManager?.IsWindowForeground ?? false;
        switch (GlobalHotkey.DecideToggle(_isLocked, modalOpen, IsVisible, foreground))
        {
            case HotkeyToggleAction.ShowLockScreen:
                PresentLockWindow();
                break;
            case HotkeyToggleAction.HideToTray:
                _log.Info("Global hotkey: hiding ArenaDesktop to the tray");
                HideToTray(showBalloon: false);
                break;
            case HotkeyToggleAction.BringForwardOnly:
            case HotkeyToggleAction.ShowWindow:
                ShowFromTray();
                break;
        }
    }

    /// <summary>
    /// Apply a launch intent (S11 #99/#100) — the one entry every
    /// outside ask funnels through: a second launch's CLI or link
    /// (via App's wake handler) and this launch's own leftover intent.
    /// While locked, Core's rule queues it (last wins) and the lock
    /// screen is the only answer; OnAppUnlocked applies what queued.
    /// The one exception is exit-for-update (seamless update), which
    /// Core's rule applies immediately even while locked — see
    /// ApplyLaunchIntentNow.
    /// </summary>
    public void ApplyLaunchIntent(LaunchIntent intent)
    {
        if (LaunchIntentRouting.Decide(intent, _isLocked) == IntentDisposition.QueueBehindLock)
        {
            _pendingIntents.Offer(intent);
            _log.Info($"Launch intent queued behind the app lock: {DescribeIntent(intent)}");
            PresentLockWindow();
            return;
        }
        ApplyLaunchIntentNow(intent);
    }

    private static string DescribeIntent(LaunchIntent intent) =>
        intent.Kind == LaunchIntentKind.SwitchProfile
            ? $"switch profile '{intent.ProfileId}'"
            : intent.Kind == LaunchIntentKind.GoArenaMode
                ? $"go to Arena mode '{intent.ModeId}'"
                : intent.Kind.ToString();

    /// <summary>
    /// Go to an Arena mode (ArenaDesktop v0.1.0): every surface —
    /// the ⋯ menu's Arena modes, Ctrl+1…4, the tray, the Jump List,
    /// the command line and arenadesktop:// links — lands here.
    /// Navigation is all the app does: Battle, Direct Chat and Side
    /// by Side share Arena's home address (Arena picks the mode
    /// in-page), the Leaderboard is its own page, and the status
    /// line always says where you are and what to pick in the page.
    /// </summary>
    public void NavigateArenaMode(string? modeId)
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        ShowFromTray();
        if (!ArenaModes.TryGet(modeId, out var mode))
            mode = ArenaModes.All[0];
        // Modes pack (v0.3.0): record the mode for the ACTIVE profile —
        // the "Last mode I used" startup choice resolves from this.
        // Every surface funnels through here, so one recording point
        // covers them all; the save rides along only when it changed.
        if (_settings.ActiveLastModeId != mode.Id)
        {
            _settings.LastModeIdByProfile[_settings.ActiveProfileId] = mode.Id;
            SaveSettings();
        }
        if (_webReady)
            Browser.CoreWebView2.Navigate(mode.Url);
        // Enhancement pack: the session counts the jump, and the status
        // line says where you are rather than only what the mode is.
        _session.RecordModeJump();
        ShowArrivalNotice(mode);
        _log.Info($"Arena mode: {mode.Id} -> {UrlPolicy.RedactForLog(mode.Url)}");
    }

    private void OnArenaMode(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.MenuItem item && item.Tag is string modeId)
            NavigateArenaMode(modeId);
    }

    private void ApplyLaunchIntentNow(LaunchIntent intent)
    {
        switch (intent.Kind)
        {
            case LaunchIntentKind.ExitForUpdate:
                // Seamless update: the installer is waiting to replace
                // this build and will reopen the app when it finishes.
                // Close cleanly through the ordinary exit path — no
                // window is shown for this (the app may be hidden in
                // the tray; the wake reaches here either way), no
                // prompt: the user already accepted this update.
                // Routing (Core) applies this intent immediately, even
                // behind the app lock — exiting reveals nothing, and
                // the lock re-engages at the next launch as after any
                // exit.
                _log.Info("Closing for update — the installer will reopen ArenaDesktop");
                ExitApp();
                break;
            case LaunchIntentKind.ShowWindow:
                ShowFromTray();
                break;
            case LaunchIntentKind.GoHome:
                ShowFromTray();
                OnHome(this, new RoutedEventArgs());
                break;
            case LaunchIntentKind.OpenSettings:
                OpenSettingsWindow();
                break;
            case LaunchIntentKind.OpenDownloads:
                OpenDownloadsFromTray();
                break;
            case LaunchIntentKind.OpenBattleLab:
                OpenBattleLabFromTray();
                break;
            case LaunchIntentKind.OpenFieldPass:
                OpenFieldPassFromLaunch();
                break;
            case LaunchIntentKind.OpenPromptPad:
                OpenPromptPadWindow();
                break;
            case LaunchIntentKind.OpenCommandPalette:
                OpenCommandPaletteWindow();
                break;
            case LaunchIntentKind.ShowHelp:
                ShowFromTray();
                OnHelp(this, new RoutedEventArgs());
                break;
            case LaunchIntentKind.QuickDictate:
                QuickDictate();
                break;
            case LaunchIntentKind.GoArenaMode:
                NavigateArenaMode(intent.ModeId);
                break;
            case LaunchIntentKind.SwitchProfile:
                if (intent.ProfileId is null || intent.ProfileId == _settings.ActiveProfileId)
                {
                    ShowFromTray();
                }
                else if (_settings.Profiles.All(p => p.Id != intent.ProfileId))
                {
                    // Validated upstream (cold start / link parse), but
                    // a profile can be removed between the two — never
                    // crash on a stale id, just show the window.
                    _log.Warn($"Launch intent named unknown profile '{intent.ProfileId}' — showing the window instead");
                    ShowFromTray();
                }
                else
                {
                    ShowFromTray();
                    SwitchToProfileFromMenu(intent.ProfileId);
                }
                break;
        }
    }

    /// <summary>
    /// Quick ask (S11 #97): the tray item, the Jump List task, the
    /// --dictate flag, and the dictate intent all land here. Show the
    /// window, give the Arena PAGE the focus, and state the honest
    /// next step in the status bar. The boundary is deliberate:
    /// ArenaDesktop never injects script into arena.ai, so it cannot
    /// press Arena's voice button or move the page's own focus onto
    /// the composer — focus enters the page here (WebView2's Focus),
    /// and Arena's own UI takes it from there.
    /// </summary>
    public void QuickDictate()
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        ShowFromTray();
        if (!_webReady)
        {
            SetStatus("Arena isn't ready yet — Quick ask will work once the page has loaded");
            return;
        }
        try { Browser.Focus(); }
        catch (Exception ex) { _log.Warn($"Quick ask focus failed: {ex.Message}"); }
        if (_micGrantedThisSession)
        {
            SetStatus(QuickDictateText.ReadyNote);
            return;
        }
        // Not granted yet this session — but Arena's saved choice (the
        // S7 permission record) may already say Allow, in which case
        // nothing needs granting. Check before sending the user off to
        // grant anything; the provisional line shows meanwhile.
        SetStatus(QuickDictateText.MicGrantNeededNote);
        _ = RefreshQuickDictateNoteAsync();
    }

    private async Task RefreshQuickDictateNoteAsync()
    {
        try
        {
            var rows = await _privacyGateway.GetPermissionsAsync();
            var saved = rows.FirstOrDefault(r =>
                r.Kind.Equals("Microphone", StringComparison.OrdinalIgnoreCase)
                && r.Host.Equals("arena.ai", StringComparison.OrdinalIgnoreCase));
            if (saved?.State == "Allow")
                SetStatus(QuickDictateText.ReadyNote);
        }
        catch (Exception ex) { _log.Warn($"Quick ask permission check failed: {ex.Message}"); }
    }

    // ── #98 drag & drop ──
    // Verified against the pinned SDK (1.0.4258.31): the windowed
    // WebView2 controller registers its own OLE drop target on its
    // child window and exposes NO drop events or settings to the host
    // (the SDK's only drag member is on the composition controller,
    // which this app doesn't use). Dropping a file on the Arena page
    // therefore already works end-to-end — the page's own upload UI
    // receives it — and nothing in the shell ever blocked it. What the
    // shell adds is guidance: while a file drag is over the app's own
    // chrome (the part WPF can see), the frame ring lights and the
    // status bar points at the page. The shell never reads, accepts,
    // or forwards dropped files.

    // (Media types fully qualified throughout: the WinForms global
    // usings make DragEventArgs/DataFormats ambiguous — the codebase's
    // standing pattern for this collision.)
    private void OnDragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            SetDropHint(true);
    }

    private void OnDragOver(object sender, System.Windows.DragEventArgs e)
    {
        // Over the shell chrome a drop has nowhere honest to go (the
        // files belong to the page), so the cursor says no while the
        // hint points at the page. Over the page itself WebView2 owns
        // the cursor — WPF never sees that part of the drag.
        e.Effects = System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, System.Windows.DragEventArgs e) => SetDropHint(false);

    private void OnDrop(object sender, System.Windows.DragEventArgs e)
    {
        SetDropHint(false);
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Handled = true;
            SetStatus("Files attach on the Arena page — drop them onto the conversation, not the toolbar");
        }
    }

    private void SetDropHint(bool on)
    {
        if (_dropHintOn == on)
            return;
        _dropHintOn = on;
        RefreshWebFocusRing();
        if (on)
            SetStatus("Drop on the Arena page to attach the file to your conversation");
        else if (_webReady && !_downloads.IsTransferring)
            SetStatus("Ready");
    }

    // ───────────────────────── update check (v0.2.0) ─────────────────────────

    private void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        // S9 #81: once an update is known, the ⋯ item opens the in-app
        // update window (download + verify + install, or snooze). The
        // release page remains a button inside that window.
        if (_updateRelease is not null)
        {
            var invoker = FocusReturn.Capture();
            var window = new UpdateWindow(_updateRelease, _settings, _log, SaveSettings)
            { Owner = this };
            ShellTextScaling.Apply(window, _settings.ShellFontScale);
            window.ShowDialog();
            FocusReturn.Restore(invoker);
            return;
        }
        _ = CheckForUpdatesAsync(manual: true);
    }

    /// <summary>
    /// The automatic check's gate (v0.13.0, S9 #83): safe mode and the
    /// master switch first (unchanged), then Core's schedule — the
    /// frequency since the last check plus any active snooze. Manual
    /// checks never pass through here: the user asked, so they run.
    /// </summary>
    private void MaybeAutoCheckForUpdates()
    {
        if (!SafeModePolicy.ShouldCheckForUpdates(_safeMode, _settings.CheckForUpdates))
            return;
        if (!UpdateSchedule.ShouldAutoCheck(
                DateTimeOffset.UtcNow, updatesEnabled: true, _settings.UpdateCheckFrequency,
                _settings.LastUpdateCheckUtc, _settings.UpdateSnoozedUntilUtc))
            return;
        _ = CheckForUpdatesAsync(manual: false);
    }

    /// <summary>
    /// Runs the update check (UpdateService) and applies the outcome to
    /// the menu and status bar. Manual checks report every outcome;
    /// the automatic launch check only speaks up when an update exists.
    /// Every run stamps LastUpdateCheckUtc (the frequency gate's input).
    /// </summary>
    private async Task CheckForUpdatesAsync(bool manual)
    {
        // Hardening pack: one RAII guard. A second check while the first is
        // still awaiting is refused (Scope.Entered is false), and disposing
        // the scope is what releases the guard — so no return or throw path
        // can leave the update check permanently refused.
        using var scope = _updateCheckGuard.TryEnter();
        if (!scope.Entered)
            return;
        if (manual)
            SetStatus("Checking for updates…");
        _settings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
        var version = typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0);
        var outcome = await UpdateService.CheckAsync(version, _settings.UpdateChannel, _log);
        switch (outcome.Kind)
        {
            case UpdateOutcomeKind.Available:
                _updateTag = outcome.Tag;
                _updateUrl = outcome.Url;
                _updateRelease = outcome.Release;
                UpdateItem.Header = $"⬆ Update available: {outcome.Tag}";
                UpdateItem.ToolTip = "Download and install the update inside ArenaDesktop";
                SetStatus($"ArenaDesktop {outcome.Tag} is available — see the ⋯ menu");
                // S6 #54: screen readers hear the update notice too.
                Announcer.Polite(AnnouncementText.UpdateAvailable(outcome.Tag ?? "new version"));
                break;
            case UpdateOutcomeKind.UpToDate:
                if (manual) SetStatus($"You're up to date (v{version.ToString(3)})");
                break;
            // Enhancement pack: the failure copy names the cause and
            // the next step in one line, instead of a shrug.
            case UpdateOutcomeKind.Unreachable:
                if (manual)
                {
                    SetStatus(UpdateFailureText.StatusLine(outcome.Kind));
                    _log.Warn($"Update check unreachable: {UpdateFailureText.NextStep(outcome.Kind)}");
                }
                break;
            case UpdateOutcomeKind.BadData:
                if (manual) SetStatus(UpdateFailureText.StatusLine(outcome.Kind));
                break;
            default:
                // The catch-all names the same cause and step as the
                // two specific kinds, so a failure the service
                // couldn't classify still says what to do.
                if (manual) SetStatus(UpdateFailureText.StatusLine(UpdateOutcomeKind.Failed));
                break;
        }
        // Persist the check stamp (and anything the update window
        // changed) — SaveSettings is the window's ordinary path.
        SaveSettings();
    }

    // ─────────────────── v0.5.0 Slice 1 (items 1–12) ───────────────────

    // #1 Find in page — CoreWebView2.Find (pinned SDK 1.0.4258.31).
    /// <summary>
    /// Run a remappable action (S6 #53): if the pressed gesture matches
    /// an action's effective gesture (the user's override or the
    /// default), run it and report handled. Settings writes overrides
    /// in Core's canonical text and effective gestures are parsed back,
    /// so this is a plain equality check per action.
    /// </summary>
    private bool TryRemappedShortcut(Key key, ModifierKeys modifiers)
    {
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
            return false;
        var gesture = new ShortcutGesture(ToGestureModifiers(modifiers), key.ToString());
        foreach (var action in ShortcutCatalog.Remappable)
        {
            if (!ShortcutBindings.EffectiveGesture(action.Id, _settings.ShortcutOverrides).Equals(gesture))
                continue;
            switch (action.Id)
            {
                case ShortcutCatalog.SettingsId: OnSettings(this, new RoutedEventArgs()); break;
                case ShortcutCatalog.DownloadsId: OnDownloads(this, new RoutedEventArgs()); break;
                case ShortcutCatalog.HomeId: OnHome(this, new RoutedEventArgs()); break;
                default: break;
            }
            return true;
        }
        return false;
    }

    private static GestureModifiers ToGestureModifiers(ModifierKeys modifiers)
    {
        var result = GestureModifiers.None;
        if (modifiers.HasFlag(ModifierKeys.Control)) result |= GestureModifiers.Control;
        if (modifiers.HasFlag(ModifierKeys.Alt)) result |= GestureModifiers.Alt;
        if (modifiers.HasFlag(ModifierKeys.Shift)) result |= GestureModifiers.Shift;
        return result;
    }

    private void OnFind(object sender, RoutedEventArgs e) => ShowFindBar();

    private void ShowFindBar()
    {
        FindBar.Visibility = Visibility.Visible;
        FindTextBox.Focus();
        FindTextBox.SelectAll();
        if (!string.IsNullOrEmpty(FindTextBox.Text))
            _ = StartFindAsync();
    }

    private async Task StartFindAsync()
    {
        if (!_webReady) return;
        try
        {
            var find = Browser.CoreWebView2.Find;
            var term = FindTextBox.Text;
            if (string.IsNullOrEmpty(term))
            {
                find.Stop();
                FindCountText.Text = "";
                return;
            }
            // Enhancement pack: whole-word and match-case are handed
            // straight to WebView2's finder (ShouldMatchWord /
            // IsCaseSensitive — the pinned SDK's own flags). The app
            // still never looks at page content itself.
            if (!FindOptionsPolicy.IsUsableTerm(term, 200, out var termProblem))
            {
                FindCountText.Text = termProblem ?? "";
                find.Stop();
                return;
            }
            var options = Browser.CoreWebView2.Environment.CreateFindOptions();
            options.FindTerm = term.Trim();
            options.ShouldHighlightAllMatches = true;
            options.SuppressDefaultFindDialog = true;
            options.IsCaseSensitive = _findMatchCase;
            options.ShouldMatchWord = _findWholeWord;
            await find.StartAsync(options);
            UpdateFindCount();
        }
        catch (Exception ex) { _log.Warn($"Find failed: {ex.Message}"); }
    }

    private void UpdateFindCount()
    {
        if (!_webReady || Browser.CoreWebView2 is null) return;
        var find = Browser.CoreWebView2.Find;
        if (string.IsNullOrEmpty(FindTextBox.Text)) { FindCountText.Text = ""; return; }
        // Enhancement pack: one shared formatter (Core) so the bar's
        // wording is pinned by tests and never invents a position.
        FindCountText.Text = FindOptionsPolicy.ProgressText(find.MatchCount, find.ActiveMatchIndex);
        NextMatchButton.ToolTip = FindBarKeys.NextTooltip(find.MatchCount);
    }

    /// <summary>Enhancement pack: the find bar's options popup, anchored to its button.</summary>
    private void OnFindOptionsPopup(object sender, RoutedEventArgs e)
    {
        FindWholeWordItem.IsChecked = _findWholeWord;
        FindMatchCaseItem.IsChecked = _findMatchCase;
        FindOptionsMenu.PlacementTarget = FindOptionsButton;
        FindOptionsMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        FindOptionsMenu.IsOpen = true;
    }

    /// <summary>Enhancement pack: re-run the find with the new option — the count on screen would otherwise describe the old rules.</summary>
    private void OnFindOptionChanged(object sender, RoutedEventArgs e)
    {
        _findWholeWord = FindWholeWordItem.IsChecked;
        _findMatchCase = FindMatchCaseItem.IsChecked;
        FindOptionsButton.ToolTip = FindOptionsPolicy.OptionsSummary(_findWholeWord, _findMatchCase) is { Length: > 0 } summary
            ? $"Find options — {summary}"
            : "Find options: whole word and match case";
        _log.Info($"Find options: whole word {(_findWholeWord ? "on" : "off")}, match case {(_findMatchCase ? "on" : "off")}");
        _ = StartFindAsync();
    }

    private void OnFindTextChanged(object sender, TextChangedEventArgs e) => _ = StartFindAsync();

    private void OnFindTextKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) OnFindPrevious(this, e);
            else OnFindNext(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFindBar();
            e.Handled = true;
        }
    }

    private void OnFindNext(object sender, RoutedEventArgs e)
    { if (_webReady) Browser.CoreWebView2.Find.FindNext(); }

    private void OnFindPrevious(object sender, RoutedEventArgs e)
    { if (_webReady) Browser.CoreWebView2.Find.FindPrevious(); }

    private void OnFindClose(object sender, RoutedEventArgs e) => CloseFindBar();

    private void CloseFindBar()
    {
        try { if (_webReady) Browser.CoreWebView2.Find.Stop(); } catch { /* cosmetic */ }
        FindBar.Visibility = Visibility.Collapsed;
        Browser.Focus();
    }

    // #2 Print / Save as PDF.
    private void OnPrint(object sender, RoutedEventArgs e)
    {
        if (!_webReady) return;
        try { Browser.CoreWebView2.ShowPrintUI(); }
        catch (Exception ex) { _log.Warn($"Print failed: {ex.Message}"); SetStatus("Printing isn't available right now"); }
    }

    private async void OnSaveAsPdf(object sender, RoutedEventArgs e)
    {
        if (!_webReady) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PDF file (*.pdf)|*.pdf",
            FileName = "arena-page.pdf",
            Title = "Save page as PDF",
        };
        // S6 #56: even a common dialog returns focus to the invoker.
        var invoker = FocusReturn.Capture();
        var chosen = dialog.ShowDialog(this) == true;
        FocusReturn.Restore(invoker);
        if (!chosen) return;
        try
        {
            var printSettings = Browser.CoreWebView2.Environment.CreatePrintSettings();
            var ok = await Browser.CoreWebView2.PrintToPdfAsync(dialog.FileName, printSettings);
            SetStatus(ok ? $"Saved PDF to {Path.GetFileName(dialog.FileName)}" : "Saving the PDF failed");
            if (!ok) _log.Warn("PrintToPdfAsync reported failure");
        }
        catch (Exception ex)
        {
            _log.Warn($"Save as PDF failed: {ex.Message}");
            SetStatus("Saving the PDF failed");
        }
    }

    // #4 Copy page address (Open in browser already exists as OnOpenInBrowser).
    private void OnCopyPageAddress(object sender, RoutedEventArgs e)
    {
        var src = Browser.Source?.ToString();
        if (string.IsNullOrEmpty(src)) return;
        try { System.Windows.Clipboard.SetText(src); SetStatus("Page address copied"); }
        catch { SetStatus("Couldn't copy the page address"); }
    }

    // #7 Open in new window — a secondary window on the SAME environment.
    private void OnOpenInNewWindow(object sender, RoutedEventArgs e)
    {
        if (!_webReady) return;
        var src = Browser.Source?.ToString();
        if (string.IsNullOrEmpty(src)
            || UrlPolicy.ClassifyNavigation(src) != LinkDisposition.InApp)
        {
            SetStatus("There's no in-app page to open in a new window");
            return;
        }
        try
        {
            new SecondaryWindow(Browser.CoreWebView2.Environment, _log, src) { Owner = this }.Show();
        }
        catch (Exception ex)
        {
            _log.Warn($"Open in new window failed: {ex.Message}");
            SetStatus("Couldn't open a second window");
        }
    }

    // #5 Always-on-top pin.
    private void OnTogglePin(object sender, RoutedEventArgs e)
    {
        _settings.AlwaysOnTop = sender is MenuItem ? PinItem.IsChecked : !_settings.AlwaysOnTop;
        PinItem.IsChecked = _settings.AlwaysOnTop;
        Topmost = _settings.AlwaysOnTop;
        SetStatus(_settings.AlwaysOnTop ? "Window will stay on top" : "Window no longer stays on top");
        WriteSettingsNow();
    }

    /// <summary>Shell layout choice (v0.2.0 — the ⋯-menu twin of the Settings Appearance picker), persisted at once like the pin toggle. The Compact Focus item keeps toggle behaviour: unticking it returns to Standard. The other two items select their layout outright.</summary>
    private void OnToggleCompactFocusLayout(object sender, RoutedEventArgs e) =>
        SetShellLayout(CompactFocusItem.IsChecked ? ShellLayout.CompactFocus : ShellLayout.Standard);

    private void OnSelectStandardLayout(object sender, RoutedEventArgs e) => SetShellLayout(ShellLayout.Standard);

    /// <summary>
    /// v0.10.0: the cycle that never had a key — Ctrl+Shift+K and the
    /// palette's "Cycle the window layout" both land here. The order and
    /// the repair for an undefined value are Core's (<see
    /// cref="ShellLayoutCycle.Next"/>); the status line is the same one
    /// the three layout items print, because SetShellLayout owns it.
    /// </summary>
    private void CycleShellLayout() => SetShellLayout(ShellLayoutCycle.Next(_settings.ShellLayout));

    private void OnCycleLayout(object sender, RoutedEventArgs e) => CycleShellLayout();

    private void OnSelectLeftRailLayout(object sender, RoutedEventArgs e) => SetShellLayout(ShellLayout.LeftRail);

    private void SetShellLayout(ShellLayout layout)
    {
        _settings.ShellLayout = layout;
        ApplyShellLayout();
        WriteSettingsNow();
        SetStatus(layout switch
        {
            ShellLayout.CompactFocus => "Compact Focus layout — slim toolbar, status pill in the corner",
            ShellLayout.LeftRail => "Left Rail layout — navigation rail on the left, status bar along the bottom",
            _ => "Standard layout — toolbar and status bar",
        });
    }

    // #6 Focus / compact mode (F8). Session-only, never persisted.
    private void OnToggleFocusMode(object sender, RoutedEventArgs e) =>
        SetFocusMode(sender is MenuItem ? FocusItem.IsChecked : !_focusMode);

    private void SetFocusMode(bool on)
    {
        _focusMode = on;
        FocusItem.IsChecked = on;
        Toolbar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        // Leaving focus mode restores the chrome the LAYOUT wants:
        // the status bar in Standard and Left Rail, the pill in
        // Compact Focus.
        var layoutMetrics = ShellLayoutMetrics.For(_settings.ShellLayout);
        StatusBar.Visibility = !on && layoutMetrics.StatusBarVisible
            ? Visibility.Visible : Visibility.Collapsed;
        StatusPill.Visibility = !on && layoutMetrics.StatusPillVisible
            ? Visibility.Visible : Visibility.Collapsed;
        // The rail is chrome too: focus mode hides it, and exiting
        // restores it when the layout is Left Rail.
        ApplyRailChrome(layoutMetrics);
        if (on) SetStatus("Focus mode — press F8 or Esc to exit");
    }

    // #3 Back/Forward history dropdowns (right-click or long-press).
    private void OnBackHistoryMenu(object sender, MouseButtonEventArgs e)
    { ShowHistoryMenu(back: true, sender as FrameworkElement ?? BackButton); e.Handled = true; }

    private void OnForwardHistoryMenu(object sender, MouseButtonEventArgs e)
    { ShowHistoryMenu(back: false, sender as FrameworkElement ?? ForwardButton); e.Handled = true; }

    private void OnNavButtonPress(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        // The toolbar pair and the Left Rail pair share this press
        // logic; the menu anchors to whichever button was pressed.
        var back = sender == BackButton || sender == RailBackButton;
        _navPressTimer?.Stop();
        _navPressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _navPressTimer.Tick += (_, _) =>
        {
            _navPressTimer?.Stop();
            _suppressNavClick = true;
            ShowHistoryMenu(back, (FrameworkElement)sender);
        };
        _navPressTimer.Start();
    }

    private void OnNavButtonRelease(object sender, MouseButtonEventArgs e) => _navPressTimer?.Stop();

    private void ShowHistoryMenu(bool back, System.Windows.FrameworkElement target)
    {
        var entries = back ? _history.BackEntries() : _history.ForwardEntries();
        if (entries.Count == 0)
        {
            SetStatus(back ? "No earlier pages in this session" : "No forward pages in this session");
            return;
        }
        var menu = new ContextMenu { PlacementTarget = target, IsOpen = true };
        foreach (var entry in entries)
        {
            var captured = entry;
            var header = !string.IsNullOrWhiteSpace(captured.Title)
                ? captured.Title
                : UrlPolicy.RedactForLog(captured.Url);
            var item = new MenuItem { Header = header, ToolTip = UrlPolicy.RedactForLog(captured.Url) };
            item.Click += (_, _) =>
            {
                _history.JumpTo(captured);
                if (_webReady) Browser.CoreWebView2.Navigate(captured.Url);
            };
            menu.Items.Add(item);
        }
    }

    // #9 Restore the last closed page (Ctrl+Shift+T).
    private void OnRestoreClosedPage(object sender, RoutedEventArgs e)
    {
        var url = _history.LastClosedPageUrl;
        if (!_webReady || string.IsNullOrEmpty(url)
            || UrlPolicy.ClassifyNavigation(url) != LinkDisposition.InApp)
        {
            SetStatus("No closed page to restore");
            return;
        }
        Browser.CoreWebView2.Navigate(url);
        SetStatus("Restored the last closed page");
    }

    private void OnDownloads(object sender, RoutedEventArgs e)
    {
        var dialog = new DownloadsWindow(_log, _downloads, RetryFailedDownloadAsync, _settings.DownloadHistoryCap)
            { Owner = this };
        // S5: transient shell windows follow the theme + text scale too
        // (their brushes resolve at parse; title bar and fonts are ours).
        dialog.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(dialog);
        ShellTextScaling.Apply(dialog, _settings.ShellFontScale);
        // S6 #56: focus returns to the invoker when the manager closes.
        FocusReturn.ShowDialog(dialog);
    }

    /// <summary>The shortcuts window (S6 #52): the Core catalog, rendered with the user's remaps applied.</summary>
    private void OnShortcuts(object sender, RoutedEventArgs e)
    {
        var dialog = new ShortcutsWindow(_settings) { Owner = this };
        FocusReturn.ShowDialog(dialog);
    }

    private void OnOpenLogFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.LogDir) { UseShellExecute = true });
        }
        catch (Exception ex) { _log.Warn($"Open log folder failed: {ex.Message}"); }
    }

    /// <summary>
    /// About (S10 #94): the full panel — version, channel, arch,
    /// Windows/.NET/WebView2 versions, data paths, Check for updates
    /// (routes into the S9 flow), and the licenses view. Replaces the
    /// pre-S10 MessageBox, whose text nobody could copy.
    /// </summary>
    private void OnAbout(object sender, RoutedEventArgs e)
    {
        string webViewVersion;
        try { webViewVersion = CoreWebView2Environment.GetAvailableBrowserVersionString() ?? "not found"; }
        catch { webViewVersion = "couldn't be read"; }
        var facts = new AboutFacts(
            Version: $"{typeof(App).Assembly.GetName().Version}",
            ChannelLabel: UpdateChannelText.Label(_settings.UpdateChannel),
            Architecture: $"{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}",
            WindowsVersion: System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            DotNetVersion: System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            WebViewVersion: webViewVersion,
            SettingsPath: AppPaths.SettingsPath,
            LogPath: AppPaths.LogPath,
            ProfileDir: _profileDir);
        var invoker = FocusReturn.Capture();
        var dialog = new AboutWindow(facts,
            () => OnCheckForUpdates(this, new RoutedEventArgs())) { Owner = this };
        ThemeManager.ApplyTitleBar(dialog);
        ShellTextScaling.Apply(dialog, _settings.ShellFontScale);
        FocusReturn.ShowDialog(dialog);
        FocusReturn.Restore(invoker);
    }

    /// <summary>
    /// Help &amp; troubleshooting (S10 #91): the offline pages shipped
    /// as Help.md beside the exe. A page's action routes back here —
    /// open Settings at the section the fix lives in, open
    /// Diagnostics, or open the log viewer — and the Help window
    /// stays open behind the target so the steps remain readable
    /// afterwards where focus allows. The one exception is the field
    /// pass (v0.2.0): it is modeless, so Help closes first.
    /// </summary>
    private void OnHelp(object sender, RoutedEventArgs e)
    {
        string markdown;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Help.md");
            markdown = File.Exists(path) ? File.ReadAllText(path) : "";
        }
        catch (Exception ex)
        {
            _log.Warn($"Help file couldn't be read: {ex.Message}");
            markdown = "";
        }
        var invoker = FocusReturn.Capture();
        HelpWindow dialog = null!;
        dialog = new HelpWindow(markdown, page => HandleHelpAction(page, dialog)) { Owner = this };
        ThemeManager.ApplyTitleBar(dialog);
        ShellTextScaling.Apply(dialog, _settings.ShellFontScale);
        dialog.ShowDialog();
        FocusReturn.Restore(invoker);
    }

    private void HandleHelpAction(HelpPage page, HelpWindow dialog)
    {
        switch (page.Action)
        {
            case HelpAction.OpenSettings:
                OpenSettings(page.SettingsSectionId);
                break;
            case HelpAction.OpenDiagnostics:
                OnDiagnostics(this, new RoutedEventArgs());
                break;
            case HelpAction.OpenLogViewer:
                OnViewLog(this, new RoutedEventArgs());
                break;
            case HelpAction.OpenFieldPass:
                // The field pass is modeless, so Help (modal) closes
                // first and the pass opens once it has unwound.
                dialog.Close();
                Dispatcher.BeginInvoke(() => OpenFieldPassWindow());
                break;
        }
    }

    /// <summary>The current log file's text ("" when missing/unreadable) — the one read every support surface shares (S10 #89/#90/#93).</summary>
    private string ReadLogText()
    {
        try { return File.Exists(AppPaths.LogPath) ? File.ReadAllText(AppPaths.LogPath) : ""; }
        catch (Exception ex)
        {
            _log.Warn($"Log read failed: {ex.Message}");
            return "";
        }
    }

    /// <summary>Open the log file itself in the default text editor (S10 #93) — the Diagnostics window's "Open today's log".</summary>
    private void OpenTodaysLog()
    {
        try
        {
            if (!File.Exists(AppPaths.LogPath))
            {
                SetStatus("There's no log file yet");
                return;
            }
            Process.Start(new ProcessStartInfo(AppPaths.LogPath) { UseShellExecute = true });
        }
        catch (Exception ex) { _log.Warn($"Open today's log failed: {ex.Message}"); }
    }

    /// <summary>
    /// Diagnostics (S8): the lite readout surface — runtime health
    /// (#78), Windows proxy (#77), memory (#74 incl. the suspend
    /// pair), and startup timings (#73) — composed from the Core
    /// models each time it opens or refreshes, so S10's fuller
    /// diagnostics can reuse the same pieces.
    /// </summary>
    private void OnDiagnostics(object sender, RoutedEventArgs e)
    {
        var invoker = FocusReturn.Capture();
        // S9 #84: the rollback offer rides along when the updater has
        // a usable previous installer (kept, on-disk, this arch).
        var rollbackPath = RollbackOffer.UsableInstallerPath(
            _settings.PreviousInstaller, AppPaths.UpdatesDir, UpdateService.ArchToken, File.Exists);
        var rollbackLabel = rollbackPath is not null && _settings.PreviousInstaller is not null
            ? RollbackOffer.Describe(_settings.PreviousInstaller)
            : null;
        DiagnosticsWindow window = null!;
        // The field pass is modeless and Diagnostics is modal, so the
        // launch button sets a flag and closes; the pass opens below,
        // once this dialog has unwound.
        var openFieldPassAfter = false;
        window = new DiagnosticsWindow(
            () => DiagnosticsReport.Compose(BuildDiagnosticsData()),
            rollbackLabel,
            rollbackPath is not null
                ? () => ReinstallPreviousVersion(rollbackPath, _settings.PreviousInstaller!.Version)
                : null,
            // S10 #90/#93: the support actions.
            onExportBundle: () => StartSupportBundleExport(window),
            onOpenLog: OpenTodaysLog,
            lastErrorProvider: () => LogReading.LastError(ReadLogText()),
            onRepairData: RepairDataFiles,
            onFieldPass: () =>
            {
                openFieldPassAfter = true;
                window.Close();
            },
            // Modes pack (v0.3.0): the route-reachability probe.
            onCheckModeRoutes: CheckModeRoutesAsync)
        { Owner = this };
        ThemeManager.ApplyTitleBar(window);
        ShellTextScaling.Apply(window, _settings.ShellFontScale);
        window.ShowDialog();
        FocusReturn.Restore(invoker);
        if (openFieldPassAfter)
            OpenFieldPassWindow();
    }

    // ───────────────────── mode route check (v0.3.0) ─────────────────────

    /// <summary>Per-route probe timeout: long enough for a slow network, short enough that nine routes at once stay snappy.</summary>
    private static readonly TimeSpan RouteProbeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The route probe's one client (desktop user-agent; the per-request timeout rides on each call's cancellation token).</summary>
    private static readonly HttpClient RouteProbeHttp = CreateRouteProbeHttp();

    private static HttpClient CreateRouteProbeHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Safari/537.36 ArenaDesktop");
        return http;
    }

    /// <summary>
    /// The Diagnostics "Check mode routes" action (v0.3.0): probe
    /// every registered mode's route CONCURRENTLY and return Core's
    /// formatted verdict section for the report. Reachability only —
    /// response bodies are discarded unread (headers-only reads), and
    /// the log gets host + path and the verdict class, never a full
    /// URL with its query.
    /// </summary>
    private async Task<string> CheckModeRoutesAsync()
    {
        var entries = await Task.WhenAll(ArenaModes.All.Select(ProbeModeRouteAsync));
        return RouteHealth.FormatSection(entries);
    }

    private async Task<RouteHealthEntry> ProbeModeRouteAsync(ArenaMode mode)
    {
        var (status, failure) = await ProbeRouteAsync(mode.Url);
        var verdict = RouteHealth.Classify(status, failure);
        _log.Info($"Route check: {UrlPolicy.RedactForLog(mode.Url)} -> {verdict}"
            + (status is { } code ? $" (HTTP {code})" : $" ({failure})"));
        return new RouteHealthEntry(mode, verdict, status);
    }

    /// <summary>
    /// One route probe: HEAD first; a 405 (the server refuses HEAD)
    /// falls back to GET — still headers-only, so no body is ever
    /// read. Any exception becomes a <see cref="RouteProbeFailure"/>
    /// for Core's classification; this method never throws.
    /// </summary>
    private static async Task<(int? Status, RouteProbeFailure Failure)> ProbeRouteAsync(string url)
    {
        var head = await SendRouteProbeAsync(HttpMethod.Head, url);
        if (head.Failure == RouteProbeFailure.None && head.Status == 405)
            return await SendRouteProbeAsync(HttpMethod.Get, url);
        return head;
    }

    private static async Task<(int? Status, RouteProbeFailure Failure)> SendRouteProbeAsync(
        HttpMethod method, string url)
    {
        try
        {
            using var timeout = new CancellationTokenSource(RouteProbeTimeout);
            using var request = new HttpRequestMessage(method, url);
            using var response = await RouteProbeHttp.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return ((int)response.StatusCode, RouteProbeFailure.None);
        }
        catch (OperationCanceledException)
        {
            return (null, RouteProbeFailure.Timeout);
        }
        catch (HttpRequestException)
        {
            return (null, RouteProbeFailure.NetworkError);
        }
        catch (Exception)
        {
            return (null, RouteProbeFailure.Other);
        }
    }

    /// <summary>
    /// Roll back (S9 #84): run the kept previous installer after a
    /// plain confirm — it reinstalls that version in place (sign-in
    /// and settings carry over, as with any in-place install), then
    /// the app exits so setup can take over. The kept-installer
    /// records are NOT rotated by a rollback: the newer installer
    /// stays in the current slot.
    /// </summary>
    private void ReinstallPreviousVersion(string installerPath, string version)
    {
        var answer = System.Windows.MessageBox.Show(this,
            $"Reinstall ArenaDesktop {version}?\n\n" +
            "The installer for the previous version will run and replace this version in place. " +
            "Your sign-in, profiles, and settings are kept (the same as any in-place install). " +
            "ArenaDesktop will close while it installs.",
            "Reinstall previous version", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
            _log.Info($"Rollback: previous-version installer launched ({version}) — exiting so setup can take over");
        }
        catch (Exception ex)
        {
            _log.Warn($"Rollback installer launch failed: {ex.Message}");
            System.Windows.MessageBox.Show(this,
                "The previous version's installer couldn't be started. It is kept in the updates folder:\n" +
                installerPath,
                "Reinstall previous version", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ExitApp();
    }

    /// <summary>
    /// Repair the app's own unreadable files (v0.14.0), from Diagnostics. The
    /// confirmation names the count and the promise: every file is copied
    /// beside itself before it is reset, so nothing is lost by pressing it.
    /// </summary>
    private string RepairDataFiles()
    {
        var reports = DataHealth.Check(AppPaths.RootDir);
        var bad = reports.Where(r => r.NeedsRepair).ToList();
        if (bad.Count == 0)
            return "Every data file that exists parses — nothing to repair.";
        var answer = System.Windows.MessageBox.Show(this,
            $"{bad.Count} data file(s) cannot be read:\n\n" +
            string.Join("\n", bad.Select(r => "  " + r.Line)) +
            "\n\nRepair copies each one beside itself first, then lets the app start that file fresh. " +
            "Restart ArenaDesktop afterwards to pick the defaults up.\n\nRepair now?",
            "Repair data files", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
            return "Nothing changed.";
        var backups = DataHealth.RepairAll(reports, DateTimeOffset.Now);
        foreach (var backup in backups)
            _log.Info($"Data repair: backed up and reset {backup}");
        _log.Info($"Data repair: {backups.Count} of {bad.Count} file(s) repaired");
        if (backups.Count == 0)
            return "Nothing could be repaired — no file was changed (the log has the reason).";
        return $"{backups.Count} file(s) backed up and reset. Restart ArenaDesktop to start from defaults.";
    }

    private DiagnosticsData BuildDiagnosticsData()
    {
        MemorySnapshot? currentMemory = null;
        if (_webReady)
        {
            try { currentMemory = MemoryCollector.Collect(Browser.CoreWebView2.Environment); }
            catch (Exception ex) { _log.Warn($"Diagnostics memory collection failed: {ex.Message}"); }
        }
        List<StartupTimings> runs = new();
        try { runs = StartupTimingsStore.Load(AppPaths.StartupTimingsPath); }
        catch (Exception ex) { _log.Warn($"Diagnostics startup-timings read failed: {ex.Message}"); }
        // Hardening pack: the report only ever reads the newest error
        // lines, so read the file's tail rather than all 1 MB of it on
        // every Diagnostics open / support-bundle export.
        var logText = TextFileSlice.ReadTailLines(AppPaths.LogPath, 400);
        return new DiagnosticsData
        {
            AppVersion = $"{typeof(App).Assembly.GetName().Version}",
            SafeMode = _safeMode,
            SettingsPath = AppPaths.SettingsPath,
            LogPath = AppPaths.LogPath,
            ProfileDir = _profileDir,
            Runtime = _runtimeHealth ?? RuntimeHealthCheck.EvaluateCurrent(),
            Proxy = ProxyReader.Read(),
            Memory = currentMemory,
            MemoryBeforeSuspend = _memBeforeSuspend,
            MemoryAfterResume = _memAfterResume,
            StartupRuns = runs,
            // S10 #89: the full-panel facts.
            Architecture = $"{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}",
            WindowsVersion = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            DotNetVersion = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            ActiveProfileName = _settings.Profiles.FirstOrDefault(p => p.Id == _settings.ActiveProfileId)?.Name
                                ?? _settings.ActiveProfileId,
            UpdateChannelLabel = UpdateChannelText.Label(_settings.UpdateChannel),
            AppLockOn = AppLock.IsLockActive(_settings),
            // v0.14.0: the data-file inventory and the last run's ending —
            // both read from this PC, both named so a report is actionable.
            DataFileLines = DataHealth.Summary(DataHealth.Check(AppPaths.RootDir))
                .Split('\n'),
            LastRunLine = CrashHistory.LastCrashLine(
                CrashHistoryStore.Load(AppPaths.CrashHistoryPath)),
            DataSizes = new (string, long?)[]
            {
                ("Active profile data", ProfileDataInfo.MeasureFolderBytes(_profileDir)),
                ("Settings & app data", ProfileDataInfo.MeasureFolderBytes(AppPaths.RootDir)),
            },
            RecentErrors = LogReading.RecentErrors(logText, 5),
            // Enhancement pack: the startup trend and the session facts —
            // session state only, nothing read from the Arena page.
            StartupTrendLine = StartupTrend.Summary(runs),
            SessionLines = SessionReport.Lines(_session, DateTimeOffset.UtcNow, PinnedMode.Resolve(_settings.PinnedModeId)?.Label),
            // Hardening pack: the readiness verdict, from pieces the app
            // already measures (the runtime probe and the settings
            // folder). Downloads readiness is the folder check's answer
            // when Settings has run it, otherwise "not checked".
            ReadinessLines = BuildReadiness().Render().Split('\n').ToList(),
            // Hardening pack: the coalescer's own tally, so the report
            // distinguishes "settings saved constantly" from "settings
            // actually written constantly".
            SettingsWriteLine = _saveStats.ReportLine,
        };
    }

    /// <summary>
    /// "Will this PC run me?", answered from what the app already knows
    /// (hardening pack). The settings folder is probed here because a
    /// read-only %APPDATA% is a real failure mode the app would otherwise
    /// only discover on the next save.
    /// </summary>
    private ReadinessReport BuildReadiness()
    {
        var writable = true;
        try
        {
            Directory.CreateDirectory(AppPaths.RootDir);
            var probe = Path.Combine(AppPaths.RootDir, $".write-probe-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            writable = false;
            _log.Warn($"Readiness: settings folder is not writable ({ex.GetType().Name})");
        }
        return ReadinessReport.Compose(_runtimeHealth, writable, downloadsOk: null);
    }

    // ───────────────────────── support bundle (S10 #90/#95) ─────────────────────────

    private void OnExportSupportBundle(object sender, RoutedEventArgs e) =>
        StartSupportBundleExport(this);

    /// <summary>
    /// Export the support bundle: preview first (exactly what's in
    /// it, plus the opt-in screenshot offer), then a save dialog,
    /// then the zip. The zip's contents are Core's
    /// <see cref="SupportBundle"/> set: manifest, diagnostics, the
    /// REDACTED log tail, bundle-sanitized settings (no lock record,
    /// no full URLs), and download history. Nothing is uploaded; the
    /// file lands where the user saves it.
    /// </summary>
    private void StartSupportBundleExport(Window owner)
    {
        // The screenshot renders THIS window's own visual tree, so it
        // needs the window visible and unlocked — a locked window's
        // content never enters a bundle, by construction.
        var screenshotAvailable = IsVisible && !_isLocked && ActualWidth > 0 && ActualHeight > 0;
        var unavailableReason = _isLocked
            ? "No screenshot while the app is locked — unlock first if you want one."
            : "The ArenaDesktop window isn't visible right now, so there's nothing to capture.";
        var preview = new SupportBundlePreviewWindow(
            screenshotAvailable,
            screenshotAvailable ? null : unavailableReason,
            CaptureMainWindowPng)
        { Owner = owner };
        ThemeManager.ApplyTitleBar(preview);
        ShellTextScaling.Apply(preview, _settings.ShellFontScale);
        if (preview.ShowDialog() != true || !preview.Confirmed)
            return;

        var save = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save support bundle",
            FileName = SupportBundle.DefaultFileName(DateTimeOffset.Now),
            Filter = "Zip archive (*.zip)|*.zip",
            InitialDirectory = AppPaths.DownloadsHint,
        };
        if (save.ShowDialog(owner) != true)
            return;

        var includeScreenshot = preview.IncludeScreenshot;
        try
        {
            var version = $"{typeof(App).Assembly.GetName().Version}";
            var downloadsJson = File.Exists(AppPaths.DownloadsHistoryPath)
                ? File.ReadAllText(AppPaths.DownloadsHistoryPath)
                : "[]";
            using (var stream = new FileStream(save.FileName, FileMode.Create, FileAccess.Write))
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
            {
                WriteBundleEntry(zip, SupportBundle.ManifestFile,
                    SupportBundle.ComposeManifest(version, DateTimeOffset.Now, includeScreenshot));
                WriteBundleEntry(zip, SupportBundle.DiagnosticsFile,
                    DiagnosticsReport.Compose(BuildDiagnosticsData()));
                WriteBundleEntry(zip, SupportBundle.LogFile,
                    SupportBundle.LogExcerpt(TextFileSlice.ReadTailLines(AppPaths.LogPath, 200)));
                WriteBundleEntry(zip, SupportBundle.SettingsFile,
                    SupportBundle.SettingsJson(_settings));
                WriteBundleEntry(zip, SupportBundle.DownloadsFile, downloadsJson);
                if (includeScreenshot && preview.ScreenshotPng is { } png)
                {
                    var entry = zip.CreateEntry(SupportBundle.ScreenshotFile);
                    using var entryStream = entry.Open();
                    entryStream.Write(png, 0, png.Length);
                }
            }
            var fileCount = SupportBundle.Contents(includeScreenshot).Count;
            _log.Info($"Support bundle exported: {Path.GetFileName(save.FileName)} ({fileCount} files, screenshot {(includeScreenshot ? "included" : "not included")})");
            SetStatus("Support bundle saved");
            Announcer.Polite("Support bundle saved.");
        }
        catch (Exception ex)
        {
            _log.Error($"Support bundle export failed: {ex.Message}");
            System.Windows.MessageBox.Show(owner,
                "The support bundle couldn't be written. The log has the details; the Diagnostics report's Copy button is the fallback.",
                "Export support bundle", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void WriteBundleEntry(System.IO.Compression.ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(text);
    }

    /// <summary>
    /// Render THIS window's own visual tree to a PNG (S10 #95).
    /// RenderTargetBitmap draws the tree itself, not the screen, so
    /// other windows and the desktop cannot appear — and the caller
    /// shows the result for review before it enters any bundle.
    /// </summary>
    private byte[]? CaptureMainWindowPng()
    {
        try
        {
            var width = (int)Math.Ceiling(ActualWidth);
            var height = (int)Math.Ceiling(ActualHeight);
            if (width <= 0 || height <= 0)
                return null;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(this);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch (Exception ex)
        {
            _log.Warn($"Window screenshot capture failed: {ex.Message}");
            return null;
        }
    }

    private static void OpenExternal(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { /* no default browser configured etc. — nothing sensible to do */ }
    }

    // ───────────────────────── keyboard & full screen ─────────────────────────

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && FindBar.Visibility == Visibility.Visible)
        {
            CloseFindBar();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F8)
        {
            SetFocusMode(!_focusMode);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _focusMode)
        {
            SetFocusMode(false);
            e.Handled = true;
            return;
        }
        // v0.8.0: the Battle Lab pane's own key. Ctrl+B alone is the
        // page's bold, so this is Ctrl+Shift+B — and it toggles, because
        // a pane you can only open one way needs a second gesture to
        // get your width back.
        if (e.Key == Key.B && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (SidePaneShowing)
                HideSidePane();
            else
                OpenBattleLabPane();
            e.Handled = true;
            return;
        }
        // v0.10.0: the command palette, and the layout cycle it gave a
        // home. Ctrl+K alone opens the palette (the browser key of that
        // name belongs to an address bar this app does not have);
        // Ctrl+Shift+K cycles the three layouts, which until now had no
        // key at all.
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenCommandPaletteWindow();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.K
            && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            CycleShellLayout();
            e.Handled = true;
            return;
        }
        // v0.9.0: the prompt pad's own key. Ctrl+P is the page's print,
        // so this is Ctrl+Shift+P — and it opens rather than toggles,
        // because the pad closes itself once it copied.
        if (e.Key == Key.P && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            OpenPromptPadWindow();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F11)
        {
            SetFullScreen(!_isFullScreen);
            e.Handled = true;
            return;
        }
        // Hardening pack: F6 moves the keyboard into the Arena page. A
        // user who tabbed into the shell had no gesture that came back to
        // the page — the browser-tab convention (F6 cycles panes) is the
        // one people already know, so it means that here too.
        if (e.Key == Key.F6)
        {
            FocusArenaPage();
            e.Handled = true;
            return;
        }
        // Hardening pack: Ctrl+Shift+S copies the status line. The bar is
        // a TextBlock, so it can't take keyboard focus — copying it is
        // the useful outcome for a keyboard-only user anyway (and for
        // anyone quoting an error into a bug report).
        if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            CopyStatusLine();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _isFullScreen)
        {
            SetFullScreen(false);
            e.Handled = true;
            return;
        }
        // S6 #52/#53: normalized key (Alt-held keys arrive as Key.System
        // with the real key in SystemKey) and the remappable actions.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        // "?" alone opens the shortcuts list too — but never while the
        // user is typing (in the page or in a shell text box).
        if (key == Key.OemQuestion && modifiers == ModifierKeys.Shift
            && !Browser.IsKeyboardFocusWithin
            && Keyboard.FocusedElement is not System.Windows.Controls.TextBox)
        {
            OnShortcuts(this, e);
            e.Handled = true;
            return;
        }
        // Remappable actions dispatch on their EFFECTIVE gesture before
        // the fixed bindings. Core guarantees an override can never
        // equal a fixed gesture, so this cannot shadow a built-in; and
        // every effective gesture carries Ctrl or Alt, so plain typing
        // in the find box can't trigger one.
        if (TryRemappedShortcut(key, modifiers))
        {
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            switch (e.Key)
            {
                case Key.R: OnReload(this, e); e.Handled = true; break;
                case Key.F: ShowFindBar(); e.Handled = true; break;
                case Key.P: OnPrint(this, e); e.Handled = true; break;
                case Key.T when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
                    if (!ReopenClosedTab()) OnRestoreClosedPage(this, e);
                    e.Handled = true; break;
                case Key.T:
                    OpenNewTab(); e.Handled = true; break;
                case Key.W:
                    CloseActiveTab(); e.Handled = true; break;
                case Key.OemQuestion: OnShortcuts(this, e); e.Handled = true; break;
                case Key.D1: NavigateArenaMode(ArenaModes.BattleId); e.Handled = true; break;
                case Key.D2: NavigateArenaMode(ArenaModes.DirectId); e.Handled = true; break;
                case Key.D3: NavigateArenaMode(ArenaModes.SideBySideId); e.Handled = true; break;
                case Key.D4: NavigateArenaMode(ArenaModes.LeaderboardId); e.Handled = true; break;
                case Key.D5: NavigateArenaMode(ArenaModes.AgentId); e.Handled = true; break;
                case Key.D6: NavigateArenaMode(ArenaModes.ImageId); e.Handled = true; break;
                case Key.D7: NavigateArenaMode(ArenaModes.CodeId); e.Handled = true; break;
                case Key.D8: NavigateArenaMode(ArenaModes.VideoId); e.Handled = true; break;
                case Key.D9: NavigateArenaMode(ArenaModes.SearchId); e.Handled = true; break;
                case Key.OemPlus or Key.Add: OnZoomIn(this, e); e.Handled = true; break;
                case Key.OemMinus or Key.Subtract: OnZoomOut(this, e); e.Handled = true; break;
                case Key.D0 or Key.NumPad0:
                    ResetZoom();
                    e.Handled = true; break;
            }
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            if (e.Key == Key.Left) { OnBack(this, e); e.Handled = true; }
            if (e.Key == Key.Right) { OnForward(this, e); e.Handled = true; }
        }
        if (e.Key == Key.F5) { OnReload(this, e); e.Handled = true; }
    }

    private void SetFullScreen(bool on)
    {
        if (on == _isFullScreen) return;
        if (on)
        {
            _preFullScreenState = WindowState;
            _preFullScreenStyle = WindowStyle;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            Toolbar.Visibility = Visibility.Collapsed;
        }
        else
        {
            WindowStyle = _preFullScreenStyle;
            WindowState = _preFullScreenState;
            Toolbar.Visibility = _focusMode ? Visibility.Collapsed : Visibility.Visible;
        }
        _isFullScreen = on;
        // Full screen hides the rail with the rest of the chrome;
        // leaving it restores the rail when the layout wants one.
        ApplyRailChrome(ShellLayoutMetrics.For(_settings.ShellLayout));
    }

    // ───────────────────────── title bar ─────────────────────────
    // Since S5 the title bar follows the shell theme (dark OR light);
    // the DWM call itself lives in ThemeManager with the other theming.

    private void ApplyDarkTitleBar() => ThemeManager.ApplyTitleBar(this);
}

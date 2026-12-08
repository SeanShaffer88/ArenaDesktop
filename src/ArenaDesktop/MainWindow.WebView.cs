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

/// <summary>
/// MainWindow, WebView2 core half, split out of MainWindow.xaml.cs:
/// environment creation and per-view wiring, navigation / download /
/// permission / process-failure handlers, suspend and resume, the
/// context menu and certificate-error surfaces, and the page title /
/// attention mirrors of the active view. Pure move from
/// MainWindow.xaml.cs — no logic changed.
/// </summary>
public partial class MainWindow
{
    // Microsoft's official Evergreen bootstrapper link (see DECISIONS.md).
    private const string WebView2BootstrapperUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    private readonly AppSettings _settings;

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
                Strings.Get("The_WebView2_Runtime_is_missing"),
                Strings.Get("ArenaDesktop_displays_Arena_with_Microsoft_s"),
                Strings.Get("Download_WebView2_Runtime"),
                () => OpenExternal(WebView2BootstrapperUrl));
            SetStatus(Strings.Get("WebView2_Runtime_missing_see_the_message"));
            return;
        }
        catch (Exception ex)
        {
            _webInitFailed = true;
            _log.Error($"WebView2 init failed: {ex.GetType().Name}: {ex.Message}");
            ShowOverlay(
                Strings.Get("Arena_could_not_start"),
                Strings.Format("Something_went_wrong_starting_the_web", ex.Message, AppPaths.LogPath),
                Strings.Get("Retry"), null);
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
        SetStatus(_safeMode ? Strings.Get("Safe_mode_Loading_Arena") : Strings.Get("Loading_Arena"));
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
                    SetStatus(Strings.Get("That_link_can_t_open_inside"));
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
                SetStatus(Strings.Get("Ready"));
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
                    Strings.Get("Arena_couldn_t_be_reached"),
                    LoadFailureClassifier.MessageFor(e.WebErrorStatus.ToString()),
                    "Retry", null,
                    errorStatus: e.WebErrorStatus.ToString());
                SetStatus(Strings.Format("Load_failed_arg0", e.WebErrorStatus));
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
        // Self-measurement: the same moment, one combined record —
        // the memory reading and the tab count beside the startup
        // time. One line goes to run.log (through the session log's
        // redactor, like every run.log line), and the record stays
        // in memory for the Diagnostics report. Once per launch:
        // this method's guard above is the only caller path.
        try
        {
            MemorySnapshot? memory = null;
            try { memory = MemoryCollector.Collect(Browser.CoreWebView2.Environment); }
            catch { /* the record just loses its memory half */ }
            _launchMeasurement = LaunchMeasurement.FromTimings(
                _startupClock.Snapshot(), memory, Tabs.Tabs.Count);
            SessionLog.Record(AppPaths.RunLogPath, "launch", _launchMeasurement.Describe());
        }
        catch (Exception ex)
        {
            _log.Warn($"Recording the launch measurement failed: {ex.Message}");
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
                    SetStatus(Strings.Get("Opened_link_in_your_browser"));
                break;
            default:
                _log.Warn($"Blocked new-window request: {UrlPolicy.RedactForLog(e.Uri)}");
                RecordPrivacy(PrivacyEventCategory.BlockedNewWindow, SchemeOf(e.Uri), HostOf(e.Uri));
                if (SenderIsActive(sender))
                    SetStatus(Strings.Get("That_link_was_blocked"));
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
            Title = Strings.Get("Save_download"),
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
                SetStatus(Strings.Get("Download_cancelled"));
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
                            SetStatus(Strings.Get("Download_cancelled"));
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
            SetStatus(Strings.Get("That_download_can_t_be_retried"));
            return;
        }
        if (!_webReady || _env is null)
        {
            SetStatus(Strings.Get("Wait_for_Arena_to_load_then"));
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
            SetStatus(Strings.Format("Retrying_download_arg0", failed.FileName));
            RetryBrowser.CoreWebView2.Navigate(failed.Uri);
        }
        catch (Exception ex)
        {
            _log.Warn($"Retry download failed to start: {ex.Message}");
            SetStatus(Strings.Format("Couldn_t_retry_arg0_42bb", failed.FileName));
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
                    : Strings.Get("ArenaDesktop_attention");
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
        // The FlashWindowEx interop itself lives in the TaskbarProgress
        // adapter (2026-12-01 architecture audit: raw platform interop
        // stays in the adapter files, not in windows).
        if (!IsVisible)
            return;
        TaskbarProgress.FlashTrayButton(new WindowInteropHelper(this).Handle, _log);
    }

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
                    SetStatus(Strings.Get("The_page_stopped_responding_reloading_it"));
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
                    SetStatus(Strings.Get("The_web_view_stopped_rebuilding_it"));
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
                    SetStatus(Strings.Format("Web_view_problem_arg0", e.ProcessFailedKind));
                break;
        }
    }

    private void ShowCrashOverlay(string kindName)
    {
        _history.NoteClosedPage(_lastGoodUrl);
        ShowOverlay(
            Strings.Get("The_page_stopped_responding"),
            Strings.Get("Arena_s_web_view_closed_unexpectedly"),
            Strings.Get("Reload_Arena"), null);
        SetStatus(Strings.Format("Web_view_problem_arg0", kindName));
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
                Strings.Get("Open_link_in_browser"), null, CoreWebView2ContextMenuItemKind.Command);
            openItem.CustomItemSelected += (_, _) => OpenExternal(linkUri);

            var copyItem = env.CreateContextMenuItem(
                Strings.Get("Copy_link_address"), null, CoreWebView2ContextMenuItemKind.Command);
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
            var host = HostOf(e.RequestUri) ?? Strings.Get("(unknown host)");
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
                details = "\n\n" + Strings.Format("Certificate_arg0", cert.Subject) + "\n" + Strings.Format("Issued_by_arg0", cert.Issuer) + "\n" +
                          Strings.Format("Valid_arg0_to_arg1", cert.ValidFrom.ToString("yyyy-MM-dd"), cert.ValidTo.ToString("yyyy-MM-dd"));
            }
            catch { /* the explainer + error name still carry the dialog */ }
            var invoker = FocusReturn.Capture();
            var answer = System.Windows.MessageBox.Show(this,
                Strings.Format("A_certificate_problem_was_found_for", host) + "\n\n" +
                Strings.Core("connection.cert.explainer") + "\n\n" +
                LocalizedCertError(e.ErrorStatus.ToString()) + details + "\n\n" +
                Strings.Get("Go_back_recommended_or_continue_anyway"),
                Strings.Get("Certificate_warning"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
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
        var lines = LocalizedSecurityLine(url);
        var version = _privacyGateway.RuntimeVersion;
        lines += "\n\n" + Strings.Format("WebView2_runtime_arg0", version ?? Strings.Get("(unknown)"));
        var continuedHosts = _certDecisions.Where(kv => kv.Value).Select(kv => kv.Key).ToList();
        if (continuedHosts.Count > 0)
        {
            lines += "\n\n" + Strings.Format("This_session_you_chose_to_continue", string.Join(", ", continuedHosts));
        }
        var canForget = continuedHosts.Count > 0 && _webReady;
        var invoker = FocusReturn.Capture();
        var answer = System.Windows.MessageBox.Show(this, lines, Strings.Get("Connection_security_9f26"),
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
                SetStatus(Strings.Get("Certificate_choices_forgotten_you_ll_be"));
            }
            catch (Exception ex)
            {
                _log.Warn($"Forgetting certificate choices failed: {ex.Message}");
            }
        }
    }
}

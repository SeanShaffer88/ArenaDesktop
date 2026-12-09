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
/// MainWindow, app lock half, split out of MainWindow.xaml.cs:
/// the lock state, the idle lock timer, the lock screen, and the
/// unlock path. Pure move from MainWindow.xaml.cs — no logic changed.
/// </summary>
public partial class MainWindow
{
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
}

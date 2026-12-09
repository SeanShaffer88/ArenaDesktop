using System.IO;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// App entry: single-instance enforcement, settings load, diagnostics,
/// then the main window. A second launch never opens a second window —
/// it signals the running instance to come to the front instead.
/// </summary>
public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\ArenaDesktop.SingleInstance";
    private const string ShowEventName = @"Local\ArenaDesktop.ShowWindow";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private MainWindow? _window;
    private bool _machineQuery;
    // Phase 5: the run.log auto-open. _guiSession turns true only on
    // the first-instance GUI path (smoke test, machine query and
    // second launches have all returned by then); _runLogOpened is
    // the once-guard.
    private bool _guiSession;
    private bool _runLogOpened;

    public AppSettings Settings { get; private set; } = new();
    public DiagnosticLog Log { get; private set; } = new(AppPaths.LogPath);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Answer script queries before loading settings, taking the instance
        // lock, logging, or creating any view.
        var versionText = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?";
        if (MachineQuery.Run(e.Args, versionText, Console.Out) is { } result)
        {
            _machineQuery = true;
            Shutdown(result);
            return;
        }

        // The command-line surface (S3 #23, S4 #33; completed by
        // S11 #100): --background, --smoke-test, --capture-screenshots,
        // --profile <id>,
        // --settings, --home, --downloads, --dictate, --safe-mode and
        // arenadesktop:// links; anything unknown is tolerated, never
        // fatal.
        var options = CommandLine.Parse(e.Args);

        // S11 #100: --help / --version are information, not actions —
        // answered by THIS process, before single-instance, so asking
        // never wakes (or waits behind the lock of) a running instance.
        if (options.ShowVersion)
        {
            var version = typeof(App).Assembly.GetName().Version;
            System.Windows.MessageBox.Show(
                Strings.Format("ArenaDesktop_arg0", version?.ToString(3) ?? "?") +
                "A native Windows desktop client for Arena (arena.ai).",
                "ArenaDesktop", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        if (options.ShowHelp)
        {
            var version = typeof(App).Assembly.GetName().Version;
            System.Windows.MessageBox.Show(
                CommandLineUsage.Text(version?.ToString(3) ?? "?"),
                "ArenaDesktop — command line", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // S8 #72/#73: safe mode is the --safe-mode flag, or Shift held
        // at launch (a rescue for a mouse-only recovery) — the flag is
        // the contract, Shift the convenience. The startup clock
        // starts here, before anything else can be measured.
        var startupClock = new StartupClock();
        var safeMode = options.SafeMode;
        try
        {
            if (System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift))
                safeMode = true;
        }
        catch { /* keyboard state unavailable — the flag carries it */ }

        // Smoke-test mode (used by CI): construct the real main window —
        // which runs its XAML — then exit. v0.1.0 compiled and passed every
        // test yet crashed on first launch because nothing ever built the
        // window; this mode makes CI prove the window constructs.
        if (options.SmokeTest)
        {
            RunSmokeTest();
            return;
        }

        // Screenshot capture mode (used by the Screenshot capture CI
        // workflow): the same construction route as the smoke test,
        // then the window photographs its own surfaces for the
        // README and exits. Like the smoke test it runs before the
        // single-instance mutex — a capture must never wake or hand
        // an intent to a user's running instance.
        if (options.CaptureScreenshotsFolder is { } captureFolder)
        {
            RunScreenshotCapture(captureFolder);
            return;
        }

        _mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirst);
        if (!isFirst)
        {
            // S11 #99/#100: hand the running instance this launch's
            // INTENT before waking it — the pending-intent file is the
            // message, the event below only the knock, and writing
            // first is the ordering that makes the hand-off reliable.
            // Without an actionable flag the intent is "show the
            // window", the behavior second launches have always had.
            try
            {
                PendingIntentStore.Save(AppPaths.PendingIntentPath, SecondLaunchIntent(options));
            }
            catch { /* the wake still applies — a plain show */ }
            // Wake the running instance and exit quietly.
            try
            {
                if (EventWaitHandle.TryOpenExisting(ShowEventName, out var existing))
                {
                    existing.Set();
                    existing.Dispose();
                }
            }
            catch { /* the running instance will simply keep its window */ }
            Shutdown();
            return;
        }

        // Seamless update: --exit-for-update with NO running instance
        // (the installer raced a quit, or a stray script): this
        // process IS the first instance, and there is nothing to
        // close — exit quietly rather than start the app the
        // installer is about to replace. The mutex above was created
        // by this process and is released in OnExit, so the
        // installer's wait for the process to disappear completes at
        // once.
        if (options.ExitForUpdate)
        {
            Log.Info("--exit-for-update: no running instance to close — exiting");
            Shutdown();
            return;
        }

        // The load runs the settings migration gate (SettingsMigrations):
        // a pre-v0.9.0 file (schema 1) upgrades in the store — its step
        // marks the first-run wizard completed for the existing user,
        // so an upgrade never nags like a first run — and a file from
        // a newer build is quarantined whole with defaults used. The
        // store reports what it did; the event goes to run.log through
        // the redacted session log.
        Settings = SettingsStore.Load(AppPaths.SettingsPath, out var settingsWarning);
        if (settingsWarning is not null)
            SessionLog.Record(AppPaths.RunLogPath, "settings-load", settingsWarning);
        // UI language (Phase 4 localization): resolve the saved setting
        // against the Windows UI culture in Core, then apply before any
        // window exists so every window is built in the chosen language.
        ApplyLanguage(Settings.Language);
        // Shell theme (v0.9.0, S5 #43): apply before any window exists,
        // and keep following Windows while the app runs when the mode
        // says so.
        ThemeManager.Apply(Settings);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        if (AppPaths.IsPortable)
            Log.Info($"Portable mode (S5 #49): settings live in {AppPaths.RootDir}");
        // First run (S5 #50): the setup wizard shows once — a first run
        // never starts hidden, the wizard needs a visible owner.
        var firstRun = !Settings.FirstRunCompleted;
        // Start-in-tray (S4 #40) is its own toggle, separate from
        // Start-with-Windows: it decides only what a background
        // (autostart-style) launch does. --settings wins over a hidden
        // start — a Settings window needs a visible owner.
        var startHidden = !options.OpenSettings && !firstRun
                          && LaunchVisibility.ShouldStartHidden(options.Background, Settings.StartMinimizedToTray);
        Log.Info($"ArenaDesktop {typeof(App).Assembly.GetName().Version} starting" +
                 (options.Background ? (startHidden ? " (background, in tray)" : " (background)") : "") +
                 (safeMode ? " [SAFE MODE]" : ""));

        // arenadesktop:// link (S11 #99): parsed against this launch's
        // real profile list, before the lock gate — a link gets no
        // shortcut past the lock. A profile route joins the --profile
        // flow below (persist-as-active, like a per-profile shortcut);
        // the other routes apply as an intent once the window is up. A
        // refusal is logged (scheme/host/path only) and the launch
        // proceeds as a plain one — a bad link never stops the app
        // from opening.
        LaunchIntent? protocolIntent = null;
        string? protocolProfileId = null;
        if (options.ProtocolUri is not null)
        {
            var parsed = LaunchIntent.ParseProtocolUri(
                options.ProtocolUri, Settings.Profiles.Select(p => p.Id).ToArray());
            if (parsed.Intent is not null)
            {
                protocolIntent = parsed.Intent;
                if (parsed.Note is not null)
                    Log.Info($"arenadesktop:// link: {parsed.Note}");
                if (parsed.Intent.Kind == LaunchIntentKind.SwitchProfile)
                    protocolProfileId = parsed.Intent.ProfileId;
            }
            else
            {
                Log.Warn($"arenadesktop:// link refused: {parsed.Refusal} " +
                         $"({LaunchIntent.DescribeForLog(options.ProtocolUri)})");
            }
        }
        // Protocol registration (S11 #99): the installer registered
        // the scheme at install time; this keeps the registration in
        // line with the Settings toggle (and is the only registration
        // a portable copy ever gets).
        ProtocolRegistration.Sync(Settings, Log);

        // App lock (S7 #64). A broken lock record was already repaired
        // by Sanitized on load (fail-open, never a lockout) — say so.
        if (Settings.AppLockWasRepaired)
            Log.Warn("App lock was turned off: its stored password record was missing or damaged. " +
                     "Set a new app password in Settings → Privacy & security to turn it back on.");
        // The startup gate: for a launch that will SHOW a window, the
        // lock screen runs before the main window exists — WebView2 is
        // never created, so no page can render or navigate before
        // unlock, and cancelling the gate exits the app (no locked
        // zombie). A hidden tray launch skips the modal — showing a
        // password prompt for an autostart launch would be a rude
        // surprise — and the main window starts locked instead: it
        // defers WebView2 entirely and its lock screen appears when
        // the window is first requested from the tray.
        var mainWindowStartsLocked = false;
        if (AppLock.IsLockActive(Settings) && !startHidden)
        {
            if (!AppLock.TryGetRecord(Settings, out var gateRecord) || gateRecord is null
                || !ShowStartupLockGate(gateRecord))
            {
                Log.Info("App lock: startup cancelled at the lock screen — exiting");
                Shutdown();
                return;
            }
            Log.Info("App lock: unlocked at startup");
        }
        else if (AppLock.IsLockActive(Settings))
        {
            mainWindowStartsLocked = true;
            Log.Info("App lock is on — starting locked in the tray (unlock on first show)");
        }

        // --profile <id> (S3 #23): a per-profile shortcut lands in that
        // profile's session. Like a Settings switch, the choice is
        // persisted as the active profile (that's what the existing
        // switch flow does — the last-used profile is what plain launches
        // reopen). An unknown id falls back to the saved active profile.
        // A arenadesktop://profile/<id> link (S11 #99) arrives here too,
        // already validated against the profile list above.
        var launchProfileId = options.ProfileId ?? protocolProfileId;
        if (launchProfileId is not null)
        {
            var (launchId, fellBack) = Profiles.ResolveLaunchProfile(Settings, launchProfileId);
            if (fellBack)
                Log.Info($"Launch profile '{launchProfileId}' names no profile; using '{launchId}'");
            Settings.ActiveProfileId = launchId;
        }

        // Stamp the launched profile as last used (S3 #27). Persisted by
        // the main window's settings saves; harmless if lost in a crash.
        var activeProfile = Settings.Profiles.FirstOrDefault(p => p.Id == Settings.ActiveProfileId);
        if (activeProfile is not null)
            activeProfile.LastUsedUtc = DateTimeOffset.UtcNow;

        RunPendingProfileFolderDeletions();
        // S8 #75: the startup cache-cap pass — capped profiles over
        // their cap get their allowlisted caches trimmed, and the
        // cleanup is stamped so Settings can show it happened (never
        // silent). Runs before any WebView2 environment exists.
        try
        {
            if (CacheCleanupRunner.RunAllProfiles(Settings, Log))
                SettingsStore.Save(AppPaths.SettingsPath, Settings);
        }
        catch (Exception ex) { Log.Warn($"Startup cache cleanup failed: {ex.Message}"); }
        // S8 #79: the once-a-day automatic backup also runs here, so
        // a launch-only session still leaves a fresh backup behind.
        BackupService.MaybeAutoBackup(Log);

        // v0.14.0: the crash ledger. Two jobs the dialog cannot do by itself:
        // remember that this run ended in an error (so the next launch says
        // so), and notice a loop — three crashes inside ten minutes is not
        // something a report fixes, so the dialog offers safe mode instead.
        _guiSession = true;
        SessionLog.Record(AppPaths.RunLogPath, "session-start");
        var crashLedger = AppPaths.CrashHistoryPath;
        DispatcherUnhandledException += (_, args) =>
        {
            // Full exception (type, inner exceptions, stack) — v0.1.0 logged
            // only Message and the inner cause of its startup crash was lost.
            Log.Error($"Unhandled: {args.Exception}");
            args.Handled = true;
            // v0.13.0: the dialog shows the exception and where it was thrown,
            // and puts a bounded report on the clipboard, instead of sending
            // the user to a log file with no idea what to look for. It falls
            // back to the old message box if it cannot build itself.
            var loop = RecordCrash(crashLedger, "Unhandled (UI thread)", args.Exception);
            CrashPresenter.Show(_window, Log, args.Exception, offerSafeMode: loop);
        };

        // v0.14.0: a crash off the UI thread has no dialog at all — WPF only
        // sees the dispatcher's. Both of these record it first, so the next
        // launch can say the last run died, and where.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception fatal)
            {
                Log.Error($"Unhandled (background thread): {fatal}");
                RecordCrash(crashLedger, "Unhandled (background thread)", fatal);
                // Phase 5: a terminating crash never reaches OnExit —
                // open run.log here, while the process is still alive
                // to do it. A non-terminating one is left to OnExit's
                // exit-code check, so a clean exit never opens it.
                if (args.IsTerminating)
                    TryOpenRunLog();
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            // A task nobody awaited failed after its finalizer ran.
            Log.Error($"Unobserved task exception: {args.Exception}");
            RecordCrash(crashLedger, "Unobserved task", args.Exception);
            args.SetObserved();
        };

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var listener = new Thread(WaitForShowSignal) { IsBackground = true, Name = "ShowSignal" };
        listener.Start();

        // v0.14.0: the ledger survives this run unless it ends cleanly (OnExit
        // clears the marker), so "the last run ended in an error" is a fact,
        // not a guess.
        if (CrashHistory.LastCrashLine(CrashHistoryStore.Load(crashLedger)) is { } lastRun)
            Log.Warn(lastRun);

        Autostart.Sync(Settings.StartWithWindows);

        try
        {
            _window = new MainWindow(Settings, Log, mainWindowStartsLocked, safeMode, startupClock);
        }
        catch (Exception ex)
        {
            Log.Error($"Main window creation failed: {ex}");
            // v0.13.0: same reasoning as Settings — a startup failure is the
            // one crash a user cannot work around, so it reports itself.
            CrashPresenter.Show(null, Log, ex, "ArenaDesktop could not create its main window.");
            Shutdown(1);
            return;
        }
        MainWindow = _window;
        if (startHidden)
            _window.StartHidden();
        else
            _window.Show();
        if (options.OpenSettings)
        {
            // Jump List Settings task (S4 #33): the window is up; open
            // Settings once the dispatcher settles.
            var window = _window;
            Dispatcher.BeginInvoke(new Action(() => window.OpenSettingsWindow()));
        }
        // S11 #99/#100: the rest of this launch's intent applies now
        // the window is up, through the same ApplyLaunchIntent a
        // second launch uses — including its lock rule. One
        // exception: a launch that started HIDDEN in the tray only
        // queues its intent — popping the lock screen or a window at
        // sign-in is exactly what a background launch promises not
        // to do (S7); the intent applies at the first real show.
        // --settings ran above and --profile before the window
        // existed, so neither re-applies here.
        var coldIntent = protocolIntent ?? LaunchIntent.FromCommandLine(options);
        if (coldIntent.Kind is LaunchIntentKind.GoHome or LaunchIntentKind.OpenDownloads
                or LaunchIntentKind.OpenBattleLab
                or LaunchIntentKind.OpenPromptPad
                or LaunchIntentKind.OpenCommandPalette
                or LaunchIntentKind.QuickDictate or LaunchIntentKind.ShowHelp
                or LaunchIntentKind.GoArenaMode
            || (coldIntent.Kind == LaunchIntentKind.OpenSettings && !options.OpenSettings))
        {
            var window = _window;
            if (startHidden)
                window.QueueLaunchIntent(coldIntent);
            else
                Dispatcher.BeginInvoke(new Action(() => window.ApplyLaunchIntent(coldIntent)));
        }
        if (firstRun)
        {
            var window = _window;
            Dispatcher.BeginInvoke(new Action(() => RunFirstRunWizard(window)));
        }
        else if (!mainWindowStartsLocked)
        {
            // S9 #82: What's New shows once on the first launch of a
            // new version. A locked window skips it this launch (the
            // version stays unrecorded, so it shows after unlock on a
            // later launch) — release notes never precede the password.
            var window = _window;
            Dispatcher.BeginInvoke(new Action(() => MaybeShowWhatsNew(window)));
        }
    }

    /// <summary>
    /// What's New (S9 #82): Core decides from the last-seen version;
    /// this shows the running version's CHANGELOG section from the
    /// WhatsNew.md content file shipped beside the exe, then records
    /// the version as seen — including when the notes are missing, so
    /// a packaging slip can't nag every launch.
    /// </summary>
    /// <summary>
    /// Apply the UI language for this process (Phase 4): Core resolves
    /// the setting + system culture; the result becomes the default for
    /// every thread, so windows, menus, the tray, and resource lookups
    /// all agree. Runs once at startup — language changes apply on the
    /// next launch, which the Settings UI states plainly.
    /// </summary>
    private static void ApplyLanguage(string? setting)
    {
        var language = UiCulture.ResolveLanguage(
            setting, System.Globalization.CultureInfo.CurrentUICulture.Name);
        var culture = new System.Globalization.CultureInfo(UiCulture.CultureNameFor(language));
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = culture;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
        System.Threading.Thread.CurrentThread.CurrentCulture = culture;
        System.Threading.Thread.CurrentThread.CurrentUICulture = culture;
    }

    private void MaybeShowWhatsNew(MainWindow owner)
    {
        try
        {
            var current = typeof(App).Assembly.GetName().Version?.ToString(3);
            if (current is null)
                return;
            var decision = WhatsNew.Decide(Settings.LastSeenVersion, current, Settings.ShowWhatsNew);
            if (decision == WhatsNewDecision.Skip)
                return;
            if (decision == WhatsNewDecision.Show)
            {
                var notesPath = Path.Combine(AppContext.BaseDirectory, "WhatsNew.md");
                var body = File.Exists(notesPath)
                    ? WhatsNew.ExtractSection(File.ReadAllText(notesPath), current)
                    : null;
                if (body is not null)
                {
                    var dialog = new WhatsNewWindow(current, body) { Owner = owner };
                    ShellTextScaling.Apply(dialog, Settings.ShellFontScale);
                    FocusReturn.ShowDialog(dialog);
                    if (dialog.NeverShowAgain)
                        Settings.ShowWhatsNew = false;
                    Log.Info($"What's New shown for v{current}");
                }
                else
                {
                    Log.Warn($"What's New: no section for v{current} in WhatsNew.md — nothing shown");
                }
            }
            Settings.LastSeenVersion = current;
            try { SettingsStore.Save(AppPaths.SettingsPath, Settings); }
            catch (Exception ex) { Log.Warn($"Saving the What's New seen-version failed: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            Log.Warn($"What's New failed: {ex.Message}");
        }
    }

    /// <summary>
    /// A second launch's intent (S11 #99/#100), computed in the
    /// launching process: a arenadesktop:// link validates against the
    /// SAVED profile list (a read-only load — the file the running
    /// instance owns isn't touched); a refused link still wakes the
    /// window, because the user clicked something and silence plus a
    /// log line they can't see would be worse than the app appearing.
    /// --safe-mode on a running instance is noted and dropped: safe
    /// mode describes how a process starts.
    /// </summary>
    private LaunchIntent SecondLaunchIntent(CommandLineOptions options)
    {
        // Seamless update: an exit-for-update launch carries exactly
        // one ask — it outranks any link or flag that rode along (the
        // installer passes the flag alone; anything else beside it is
        // noise).
        if (options.ExitForUpdate)
            return new LaunchIntent(LaunchIntentKind.ExitForUpdate);
        if (options.ProtocolUri is not null)
        {
            var saved = SettingsStore.Load(AppPaths.SettingsPath);
            var parsed = LaunchIntent.ParseProtocolUri(
                options.ProtocolUri, saved.Profiles.Select(p => p.Id).ToArray());
            if (parsed.Intent is not null)
            {
                if (parsed.Note is not null)
                    Log.Info($"arenadesktop:// link: {parsed.Note}");
                return parsed.Intent;
            }
            Log.Warn($"arenadesktop:// link refused: {parsed.Refusal} " +
                     $"({LaunchIntent.DescribeForLog(options.ProtocolUri)})");
            return LaunchIntent.ShowWindow;
        }
        if (options.SafeMode)
            Log.Info("--safe-mode ignored: ArenaDesktop is already running (safe mode is launch-time only)");
        return LaunchIntent.FromCommandLine(options);
    }

    /// <summary>
    /// The startup lock gate (S7 #64): a modal lock screen with no
    /// owner and no main window behind it. True only when the user
    /// unlocked; closing it (or its "Exit ArenaDesktop" button)
    /// returns false and the caller shuts down.
    /// </summary>
    private bool ShowStartupLockGate(AppLockRecord record)
    {
        var gate = new LockWindow(record, new AppLockThrottle(), exitOnClose: true);
        ShellTextScaling.Apply(gate, Settings.ShellFontScale);
        FocusReturn.ShowDialog(gate);
        return gate.Unlocked;
    }

    /// <summary>
    /// OS preference changes re-resolve the shell palette (S5 #43 made
    /// this Follow-Windows-only; S6 #51 widened it): a High Contrast
    /// toggle must also repaint the shell even in Dark/Light mode, and
    /// re-applying is cheap and idempotent, so every preference change
    /// simply re-applies.
    /// </summary>
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() => ThemeManager.Apply(Settings)));
    }

    /// <summary>
    /// The first-run setup wizard (S5 #50), shown once per settings
    /// file. It edits a clone; Save adopts the four choices, and ANY
    /// exit (Save, Skip, or the X) records completion so the wizard
    /// never nags twice. Adoption writes the live settings object the
    /// main window already holds, then persists.
    /// </summary>
    private void RunFirstRunWizard(MainWindow owner)
    {
        var target = Settings.Clone();
        var wizard = new SetupWizardWindow(target, markCompletedOnSkip: false) { Owner = owner };
        var saved = FocusReturn.ShowDialog(wizard) == true;
        if (saved)
        {
            Settings.CloseToTray = target.CloseToTray;
            Settings.StartWithWindows = target.StartWithWindows;
            Settings.DownloadsFolder = target.DownloadsFolder;
            Settings.CheckForUpdates = target.CheckForUpdates;
        }
        Settings.FirstRunCompleted = true;
        Autostart.Sync(Settings.StartWithWindows);
        try { SettingsStore.Save(AppPaths.SettingsPath, Settings); }
        catch (Exception ex) { Log.Warn($"Saving settings after the first-run wizard failed: {ex.Message}"); }
        Log.Info(saved ? "First-run setup wizard completed" : "First-run setup wizard skipped");
    }

    /// <summary>
    /// Deferred profile-folder deletion (S3 #28): profiles removed while
    /// their folder couldn't be deleted (it belonged to the then-running
    /// profile, or the delete failed) are retried here — after the single-
    /// instance check, before the main window creates any WebView2
    /// environment, and never for the profile this launch is using.
    /// Successes leave the list; failures stay queued for next launch.
    /// </summary>
    private void RunPendingProfileFolderDeletions()
    {
        if (Settings.PendingProfileFolderDeletions.Count == 0)
            return;
        var changed = false;
        foreach (var id in Settings.PendingProfileFolderDeletions.ToList())
        {
            if (id == Settings.ActiveProfileId)
                continue; // never delete the folder this launch is about to use
            try
            {
                var dir = AppPaths.ProfileDir(id);
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
                Settings.PendingProfileFolderDeletions.Remove(id);
                changed = true;
                Log.Info($"Deleted data folder of previously removed profile {id}");
            }
            catch (Exception ex)
            {
                Log.Warn($"Deferred deletion of profile {id} folder failed (will retry next launch): {ex.Message}");
            }
        }
        if (changed)
        {
            try { SettingsStore.Save(AppPaths.SettingsPath, Settings); }
            catch (Exception ex) { Log.Warn($"Saving settings after deferred deletions failed: {ex.Message}"); }
        }
    }

    private async void RunSmokeTest()
    {
        Settings = SettingsStore.Load(AppPaths.SettingsPath);
        MainWindow window;
        try
        {
            window = new MainWindow(Settings, Log);
        }
        catch (Exception ex)
        {
            Log.Error($"SMOKE-TEST FAILED (window construction): {ex}");
            Shutdown(1);
            return;
        }

        Log.Info("SMOKE-TEST: main window constructed");
        // The Lab pane is built at runtime, not in MainWindow's XAML, so
        // constructing the window would not catch a broken BattleLabView.
        // Build it here, and reflow it through every arrangement.
        try
        {
            Log.Info($"SMOKE-TEST: {window.SmokeTestBattleLabPane()}");
        }
        catch (Exception ex)
        {
            Log.Error($"SMOKE-TEST FAILED (Battle Lab pane): {ex}");
            Shutdown(1);
            return;
        }
        try
        {
            window.Show();
            var ready = await window.WaitForWebViewReadyAsync(TimeSpan.FromSeconds(45));
            if (ready)
            {
                Log.Info("SMOKE-TEST OK: window constructed and WebView2 initialized");
                window.Close();
                Shutdown(0);
            }
            else
            {
                Log.Error("SMOKE-TEST FAILED: WebView2 did not initialize within 45s");
                Shutdown(1);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"SMOKE-TEST FAILED: {ex}");
            Shutdown(1);
        }
    }

    private async void RunScreenshotCapture(string folder)
    {
        Settings = SettingsStore.Load(AppPaths.SettingsPath);
        MainWindow window;
        try
        {
            window = new MainWindow(Settings, Log);
        }
        catch (Exception ex)
        {
            Log.Error($"CAPTURE FAILED (window construction): {ex}");
            Shutdown(1);
            return;
        }

        try
        {
            window.Show();
            var ready = await window.WaitForWebViewReadyAsync(TimeSpan.FromSeconds(45));
            if (!ready)
            {
                Log.Error("CAPTURE FAILED: WebView2 did not initialize within 45s");
                Shutdown(1);
                return;
            }
            var lines = await window.CaptureReadmeScreenshotsAsync(folder);
            foreach (var line in lines)
                Log.Info(line);
            var failed = lines.Any(line => line.Contains("FAILED", StringComparison.Ordinal));
            window.Close();
            Shutdown(failed ? 1 : 0);
        }
        catch (Exception ex)
        {
            Log.Error($"CAPTURE FAILED: {ex}");
            Shutdown(1);
        }
    }

    /// <summary>
    /// Record a crash in the ledger and answer whether it looks like a loop
    /// (v0.14.0). Never throws, and never puts page or prompt content in the
    /// ledger — the headline and the exception summary only.
    /// </summary>
    private static bool RecordCrash(string ledgerPath, string headline, Exception exception)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var data = CrashHistoryStore.Record(ledgerPath,
                new CrashRecord(now, headline, CrashReport.Summary(exception)), now);
            return CrashHistory.IsLoop(data, now);
        }
        catch
        {
            return false;
        }
    }

    private void WaitForShowSignal()
    {
        while (_showEvent is not null)
        {
            try
            {
                _showEvent.WaitOne();
                Dispatcher.Invoke(() =>
                {
                    // S11 #99/#100: the wake carries the launching
                    // process's intent (written before it knocked).
                    // No file (a wake from before this feature, or a
                    // failed write) is the plain "show the window".
                    var intent = PendingIntentStore.Take(AppPaths.PendingIntentPath)
                                 ?? LaunchIntent.ShowWindow;
                    _window?.ApplyLaunchIntent(intent);
                });
            }
            catch (ObjectDisposedException) { return; }
            catch (ThreadInterruptedException) { return; }
        }
    }

    /// <summary>
    /// Phase 5: after an error exit, open the session's run.log in the
    /// user's default text editor so the trail is in front of them
    /// without being asked for. Once per process, GUI sessions only,
    /// and never on a clean exit (exit code 0 reaches here without
    /// calling this). Best-effort: a missing editor association must
    /// not turn a shutdown into a hang.
    /// </summary>
    private void TryOpenRunLog()
    {
        if (!_guiSession || _runLogOpened)
            return;
        _runLogOpened = true;
        try
        {
            if (File.Exists(AppPaths.RunLogPath))
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(AppPaths.RunLogPath) { UseShellExecute = true });
        }
        catch { /* shutdown must not hang on a file association */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_machineQuery)
        {
            base.OnExit(e);
            return;
        }

        // Phase 5: an error exit (a failure path called Shutdown(1))
        // opens run.log; a clean exit (code 0) never does.
        if (e.ApplicationExitCode != 0)
            TryOpenRunLog();

        try
        {
            // v0.14.0: a clean exit clears "the last run ended in an error".
            // Any path that skips this — a kill, a power cut, a crash — leaves
            // the marker set, which is exactly the signal the next launch wants.
            CrashHistoryStore.MarkCleanExit(AppPaths.CrashHistoryPath);
            Log.Info("ArenaDesktop exiting");
            _showEvent?.Dispose();
            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
        }
        catch { /* shutdown must not hang on cleanup */ }
        base.OnExit(e);
    }
}

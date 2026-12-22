namespace ArenaDesktop.Core;

/// <summary>
/// Where the app's files live. Everything is per-user: settings and logs
/// under %APPDATA%\ArenaDesktop, the WebView2 profile (cookies / local
/// storage — what keeps you signed in) under
/// %LOCALAPPDATA%\ArenaDesktop\WebView2.
/// Portable mode (v0.9.0, S5 #49): a <c>portable.txt</c> marker beside
/// the exe moves the settings root (settings, download history, logs)
/// to a <c>data</c> folder beside the exe — see
/// <see cref="SettingsLocation"/>. Since the completeness program
/// (slice A) the WebView2 profile moves with it (same-machine
/// portability; WebView2 cookies are DPAPI-bound to the Windows
/// user+machine, so the carried session only works there).
/// Tests can redirect the root via the ARENADESKTOP_HOME environment
/// variable, which outranks the portable marker (it is a test hook).
/// </summary>
public static class AppPaths
{
    private static SettingsLocation? _location;

    /// <summary>The resolved settings location (portable or installed), computed once per process.</summary>
    public static SettingsLocation Location => _location ??= ResolveLocation();

    /// <summary>True when the portable marker beside the exe put settings in the exe's data folder (S5 #49).</summary>
    public static bool IsPortable => Location.IsPortable;

    private static SettingsLocation ResolveLocation()
    {
        var overrideDir = Environment.GetEnvironmentVariable("ARENADESKTOP_HOME");
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return SettingsLocation.Installed(overrideDir);
        var exeDir = AppContext.BaseDirectory;
        var installedRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ArenaDesktop");
        // PortableApps.com layout: the exe sits in <package>\App\ArenaDesktop,
        // a folder upgrades replace — so the package's Data folder (the one
        // the PortableApps.com Installer preserves) is the data root, not a
        // folder under App. The package must show itself: a Data folder or
        // a *Portable.exe launcher at the package root.
        if (SettingsLocation.PortableAppsDataDir(exeDir) is { } pafDataDir
            && SettingsLocation.IsPortableAppsLayout(
                exeDir,
                packageDataDirExists: Directory.Exists(pafDataDir),
                packageLauncherExists: PackageLauncherExists(pafDataDir)))
            return SettingsLocation.Portable(pafDataDir);
        return SettingsLocation.Resolve(
            exeDir, installedRoot,
            File.Exists(Path.Combine(exeDir, SettingsLocation.MarkerFileName)));
    }

    /// <summary>True when a *Portable.exe launcher file sits at the package root beside Data.</summary>
    private static bool PackageLauncherExists(string packageDataDir)
    {
        try
        {
            // Resolve from the already-validated package Data path, not raw BaseDirectory.
            var packageRoot = Directory.GetParent(packageDataDir);
            return packageRoot is not null
                && Directory.GetFiles(packageRoot.FullName, "*Portable.exe").Length > 0;
        }
        catch
        {
            // A path that cannot be walked is not a package.
            return false;
        }
    }

    public static string RootDir => Location.RootDir;

    public static string SettingsPath => Location.SettingsPath;

    /// <summary>Finished-download history for the Downloads window (v0.4.0).</summary>
    public static string DownloadsHistoryPath => Location.DownloadsHistoryPath;

    /// <summary>Battle Lab's prompt library, run queue, and results journal (v0.2.0) — beside the settings, so portable mode carries it too.</summary>
    public static string BattleLabPath => Path.Combine(RootDir, "battle-lab.json");

    /// <summary>The field pass's recorded verdicts and notes (v0.2.0) — beside the settings, so portable mode carries it too.</summary>
    public static string FieldPassPath => Path.Combine(RootDir, "field-pass.json");

    /// <summary>The prompt pad's remembered prompts and target page (v0.9.0) — beside the settings, so portable mode carries it too. Prompts only: nothing is read from Arena.</summary>
    public static string PromptPadPath => Path.Combine(RootDir, "prompt-pad.json");

    /// <summary>Privacy report counters + recent permission denials (v0.11.0, S7 #62/#67) — counts and host names only, beside the settings.</summary>
    public static string PrivacyStatsPath => Path.Combine(RootDir, "privacy-stats.json");

    /// <summary>BYOK API keys as protected blobs only (completeness slice B1) — deliberately NOT inside settings.json, so settings exports never carry a key.</summary>
    public static string ApiKeysPath => Path.Combine(RootDir, "api-keys.json");

    /// <summary>The notification centre's durable entries (completeness slice D3).</summary>
    public static string NotificationsPath => Path.Combine(RootDir, "notifications.json");

    /// <summary>The user-facing audit log (completeness slice E): one JSON object per line, append-only.</summary>
    public static string AuditLogPath => Path.Combine(RootDir, "audit-log.jsonl");

    /// <summary>The crash ledger (v0.14.0): recent crashes, and whether the last run ended in one.</summary>
    public static string CrashHistoryPath => Path.Combine(RootDir, "crash-history.json");

    /// <summary>Automatic rotating backups of settings + download history (v0.12.0, S8 #79).</summary>
    public static string BackupsDir => Path.Combine(RootDir, "backups");

    /// <summary>Installers the in-app updater downloads + the kept current/previous slots (v0.13.0, S9 #81/#84). Beside the settings, so portable mode carries them too.</summary>
    public static string UpdatesDir => Path.Combine(RootDir, "updates");

    /// <summary>The last launches' startup timings (v0.12.0, S8 #73) — measurements only, no content.</summary>
    public static string StartupTimingsPath => Path.Combine(RootDir, "startup-timings.json");

    /// <summary>The pending launch intent (v1.0.0, S11 #99/#100): a second launch writes the action it asked for here, then fires the wake event; the running instance takes it on waking. Transient by design — deleted on take.</summary>
    public static string PendingIntentPath => Path.Combine(RootDir, "pending-intent.json");

    public static string LogDir => Path.Combine(RootDir, "logs");
    public static string LogPath => Path.Combine(LogDir, "arenadesktop.log");

    /// <summary>The session log (Phase 5): one run's user-action trail —
    /// window opens, mode jumps, downloads, settings changes, errors —
    /// in the same logs folder as the diagnostic log. Every line is
    /// redacted before it is written (see <see cref="SessionLog"/>).</summary>
    public static string RunLogPath => Path.Combine(LogDir, "run.log");

    private static string LocalAppDataDir =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>WebView2 profile (cookies / local storage — what keeps you signed in) for the default profile; additional profiles get sibling folders (see Profiles.FolderName). In portable mode this lives under the data root beside the exe (slice A).</summary>
    public static string WebViewDataDir => Location.WebViewProfileDir(LocalAppDataDir, Profiles.DefaultId);

    /// <summary>The WebView2 data folder for any profile id (v0.3.0). Portable mode relocates it under the data root (slice A).</summary>
    public static string ProfileDir(string profileId) => Location.WebViewProfileDir(LocalAppDataDir, profileId);

    public static string DownloadsHint =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
}

/// <summary>
/// A tiny local-only diagnostic log: timestamped lines, no telemetry, and a
/// single rollover file so it can never grow without bound. Every line is
/// passed through <see cref="RedactionAudit.Redact"/> before it is written —
/// the same redactor the log viewer's share-time check uses, so write-time
/// and share-time can never drift apart. (Callers should still keep page
/// content and prompt text out of log lines entirely; the redactor is the
/// backstop, not the design.)
/// </summary>
public sealed class DiagnosticLog
{
    private const long MaxBytes = 1_000_000;
    private readonly string _path;
    private readonly object _gate = new();

    public DiagnosticLog(string path) => _path = path;

    public string Path => _path;

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERROR", message);

    private void Write(string level, string message)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
                RollIfNeeded();
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {Sanitize(RedactionAudit.Redact(message))}\n";
                File.AppendAllText(_path, line);
            }
        }
        catch
        {
            // Logging must never take the app down.
        }
    }

    private void RollIfNeeded()
    {
        var info = new FileInfo(_path);
        if (info.Exists && info.Length > MaxBytes)
            File.Move(_path, _path + ".old", overwrite: true);
    }

    /// <summary>One event, one line, bounded length — log text cannot smuggle newlines.</summary>
    public static string Sanitize(string message)
    {
        var clean = message.Replace('\r', ' ').Replace('\n', ' ');
        return clean.Length <= 500 ? clean : clean[..500];
    }
}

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
/// MainWindow, diagnostics half, split out of MainWindow.xaml.cs:
/// the Diagnostics window and its report data, the mode route check,
/// the rollback and data repair actions, and the support bundle
/// export. Pure move from MainWindow.xaml.cs — no logic changed.
/// </summary>
public partial class MainWindow
{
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
                SetStatus(Strings.Get("There_s_no_log_file_yet_7887"));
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
        // a usable previous installer (kept, on-disk, this arch). Never
        // in a portable copy — a rollback launches that same Setup
        // installer the portable gate exists to keep out.
        var rollbackPath = PortableUpdatePolicy.SetupInstallerAllowed(AppPaths.IsPortable)
            ? RollbackOffer.UsableInstallerPath(
                _settings.PreviousInstaller, AppPaths.UpdatesDir, UpdateService.ArchToken, path => File.Exists(path) && UpdateService.HasKeptAuthorization(path))
            : null;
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
            Strings.Format("Reinstall_ArenaDesktop_arg0_The_installer_for", version),
            Strings.Get("Reinstall_previous_version"), MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
            return;
        try
        {
            using var verifiedFile = UpdateService.OpenKeptInstallerForLaunch(installerPath, version);
            if (verifiedFile is null)
            {
                _log.Warn("Rollback installer launch refused: no matching maintainer authorization");
                System.Windows.MessageBox.Show(this, Strings.Core("update.launchtrustfailed"),
                    Strings.Get("Reinstall_previous_version"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            using var process = Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
            if (process is null)
                throw new InvalidOperationException("Windows did not start the installer.");
            _log.Info($"Rollback: previous-version installer launched ({version}) — exiting so setup can take over");
        }
        catch (Exception ex)
        {
            _log.Warn($"Rollback installer launch failed: {ex.Message}");
            System.Windows.MessageBox.Show(this,
                Strings.Get("The_previous_version_s_installer_couldn") + "\n" +
                installerPath,
                Strings.Get("Reinstall_previous_version"), MessageBoxButton.OK, MessageBoxImage.Warning);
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
            Launch = _launchMeasurement,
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
                (Strings.Get("Active profile data"), ProfileDataInfo.MeasureFolderBytes(_profileDir)),
                (Strings.Get("Settings & app data"), ProfileDataInfo.MeasureFolderBytes(AppPaths.RootDir)),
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
            ? Strings.Get("No_screenshot_while_the_app_is")
            : Strings.Get("The_ArenaDesktop_window_isn_t_visible");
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
            Title = Strings.Get("Save_support_bundle"),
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
            SetStatus(Strings.Get("Support_bundle_saved"));
            Announcer.Polite(Strings.Get("Support_bundle_saved_a74a"));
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
}

using System.Diagnostics;
using System.Windows;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// The update window (v0.13.0, S9 #81/#83): download the new installer
/// in-app with progress, verify its maintainer signature and installer fingerprint, and launch it — only ever on the user's click.
/// Nothing here is automatic before that click: no auto-download, no
/// auto-launch, and a hash mismatch deletes the file with a plain
/// explanation. Since the seamless-update port the click is the LAST
/// one: Install launches the installer silently (/S) and the
/// installer itself closes the app (the --exit-for-update handshake),
/// installs, and reopens it — this window deliberately does not exit
/// the app itself, so the installer's running-instance detection
/// still sees the app and knows to relaunch it. Snooze
/// (tomorrow / next week) also lives here, writing the timestamp the
/// Core schedule consults before any automatic reminder.
/// </summary>
public partial class UpdateWindow : Window
{
    private readonly GitHubRelease _release;
    private readonly AppSettings _settings;
    private readonly DiagnosticLog _log;
    private readonly Action _persistSettings;
    private CancellationTokenSource? _downloadCts;
    private VerifiedUpdate? _verifiedInstaller;

    public UpdateWindow(GitHubRelease release, AppSettings settings, DiagnosticLog log,
        Action persistSettings)
    {
        _release = release;
        _settings = settings;
        _log = log;
        _persistSettings = persistSettings;
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        HeadlineText.Text = Strings.Format("ArenaDesktop_arg0_is_available", _release.Tag);
        // v0.3.0: show what changed in the offered version before the
        // user decides — the notes rode in on the check's release
        // payload. No notes (empty body, older flow) = the window
        // looks exactly as it did before they existed. The notes
        // themselves are never logged, only that they were there.
        var notes = ReleaseNotesFormatter.Format(_release.Notes);
        if (notes.Length > 0)
        {
            NotesHeadingText.Visibility = Visibility.Visible;
            NotesText.Visibility = Visibility.Visible;
            NotesText.Text = notes;
        }
        _log.Info($"Update window: {_release.Tag} offered, release notes {(notes.Length > 0 ? "shown" : "not available")}");
        if (_settings.UpdateSnoozedUntilUtc is { } until && DateTimeOffset.UtcNow < until)
            SnoozeNoteText.Text = UpdateSchedule.DescribeSnooze(until);
        if (!UpdateService.HasUpdateTrustAnchor)
        {
            DownloadButton.Visibility = Visibility.Collapsed;
            StatusText.Text = Strings.Core("update.trustunavailable");
        }
        Closing += (_, _) => _downloadCts?.Cancel();
    }

    private async void OnDownload(object sender, RoutedEventArgs e)
    {
        DownloadButton.Visibility = Visibility.Collapsed;
        SnoozeDayButton.Visibility = Visibility.Collapsed;
        SnoozeWeekButton.Visibility = Visibility.Collapsed;
        CancelDownloadButton.Visibility = Visibility.Visible;
        DownloadProgress.Visibility = Visibility.Visible;
        DownloadProgress.IsIndeterminate = true;
        StatusText.Text = Strings.Get("Downloading_update");
        _downloadCts = new CancellationTokenSource();
        var progress = new Progress<string>(text =>
        {
            StatusText.Text = text;
            var pctAt = text.IndexOf('%');
            if (pctAt > 0)
            {
                var start = pctAt;
                while (start > 0 && char.IsDigit(text[start - 1]))
                    start--;
                if (start < pctAt && int.TryParse(text.AsSpan(start, pctAt - start), out var pct))
                {
                    DownloadProgress.IsIndeterminate = false;
                    DownloadProgress.Value = pct;
                }
            }
        });
        var result = await UpdateService.DownloadAndVerifyAsync(
            _release, AppPaths.UpdatesDir, _log, progress, _downloadCts.Token);
        CancelDownloadButton.Visibility = Visibility.Collapsed;
        DownloadProgress.Visibility = Visibility.Collapsed;
        switch (result.Outcome)
        {
            case UpdateDownloadOutcome.Verified:
                _verifiedInstaller = result.Installer;
                StatusText.Text = Strings.Core("update.signatureverified");
                InstallButton.Visibility = Visibility.Visible;
                break;
            default:
                StatusText.Text = result.Message ?? Strings.Get("The_update_couldn_t_be_downloaded");
                DownloadButton.Visibility = Visibility.Visible;
                SnoozeDayButton.Visibility = Visibility.Visible;
                SnoozeWeekButton.Visibility = Visibility.Visible;
                break;
        }
    }

    private void OnCancelDownload(object sender, RoutedEventArgs e) => _downloadCts?.Cancel();

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (_verifiedInstaller is not { } installer)
            return;
        _verifiedInstaller = null;
        InstallButton.Visibility = Visibility.Collapsed;
        // Keep the exact checked file open, denying shared write/delete through
        // Process.Start. A changed or missing download never rotates rollback
        // state or reaches the launcher.
        using var verifiedFile = await Task.Run(installer.OpenForLaunch);
        if (verifiedFile is null || !IsLoaded)
        {
            StatusText.Text = Strings.Core("update.launchtrustfailed");
            DownloadButton.Visibility = Visibility.Visible;
            return;
        }
        var newVersion = UpdateInfo.ParseTag(_release.Tag)?.ToString(3) ?? _release.Tag;
        // S9 #84: rotate the kept installers BEFORE the installer takes
        // over — after it starts, this process is on its way out.
        UpdateService.PrepareRollback(_settings, AppPaths.UpdatesDir, newVersion, installer, _log);
        _persistSettings();
        // Seamless update: the status line goes up BEFORE the
        // installer starts — it is the last thing the user sees from
        // this version, and it says exactly what is about to happen.
        InstallButton.Visibility = Visibility.Collapsed;
        StatusText.Text = Strings.Get("Updating_ArenaDesktop_will_close_and_reopen");
        try
        {
            // Silent (/S): no wizard. The installer detects the
            // running instance (process check), asks it to close via
            // --exit-for-update, installs, and relaunches it. This
            // process must NOT exit first: if it did, the installer
            // would find nothing running and would skip the relaunch.
            // This window closes when the app does.
            using var process = Process.Start(new ProcessStartInfo(installer.Path)
            {
                UseShellExecute = true,
                Arguments = "/S",
            });
            if (process is null)
                throw new InvalidOperationException("Windows did not start the installer.");
            _log.Info($"Update installer launched silently ({_release.Tag}) — it will close ArenaDesktop and reopen it on the new version");
        }
        catch (Exception ex)
        {
            _log.Warn($"Launching the update installer failed ({ex.GetType().Name})");
            StatusText.Text = Strings.Format("The_installer_couldn_t_be_started_3f91", AppPaths.UpdatesDir);
            _verifiedInstaller = installer;
            InstallButton.Visibility = Visibility.Visible;
            return;
        }
    }

    private void OnSnoozeTomorrow(object sender, RoutedEventArgs e) => Snooze(UpdateSnooze.Tomorrow);

    private void OnSnoozeNextWeek(object sender, RoutedEventArgs e) => Snooze(UpdateSnooze.NextWeek);

    private void Snooze(UpdateSnooze choice)
    {
        var until = UpdateSchedule.SnoozeUntil(DateTimeOffset.UtcNow, choice);
        _settings.UpdateSnoozedUntilUtc = until;
        _persistSettings();
        _log.Info($"Update reminders snoozed until {until:yyyy-MM-dd}");
        Close();
    }

    private void OnOpenReleasePage(object sender, RoutedEventArgs e)
    {
        // The browser fallback always goes to the known repository; do not
        // open a release URL supplied by unsigned update metadata.
        try { Process.Start(new ProcessStartInfo(
            "https://github.com/SeanShaffer88/ArenaDesktop/releases") { UseShellExecute = true }); }
        catch { /* no default browser — nothing sensible to do */ }
    }
}

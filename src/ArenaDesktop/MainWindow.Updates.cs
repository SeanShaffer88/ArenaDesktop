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
/// MainWindow, update check half, split out of MainWindow.xaml.cs:
/// the check entry points (the menu item and the gated launch
/// auto-check), the outcome wiring to the menu and the status bar,
/// and the portable copy's notify-only update offer. Pure move
/// from MainWindow.xaml.cs — no logic changed.
/// </summary>
public partial class MainWindow
{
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

    // ───────────────────────── update check (v0.2.0) ─────────────────────────

    private void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        // Portable copies are notify-only: they never reach the update
        // window (which downloads and runs the Setup installer). A menu
        // click is just a fresh check; the check's portable branch
        // prompts with the portable package offer instead.
        if (AppPaths.IsPortable)
        {
            _ = CheckForUpdatesAsync(manual: true);
            return;
        }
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
            SetStatus(Strings.Get("Checking_for_updates"));
        _settings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
        var version = typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0);
        var outcome = await UpdateService.CheckAsync(version, _settings.UpdateChannel, _log);
        switch (outcome.Kind)
        {
            case UpdateOutcomeKind.Available when AppPaths.IsPortable:
                // A portable copy is notify-only — it never reaches the
                // update window (which downloads and runs the Setup
                // installer). The prompt offers the release's portable
                // package download instead. _updateRelease deliberately
                // stays null, so no path can open the update window.
                _updateTag = outcome.Tag;
                _updateUrl = outcome.Url;
                UpdateItem.Header = Strings.Format("Update_available_arg0", outcome.Tag);
                UpdateItem.ToolTip = Strings.Get("Get_the_new_portable_package_in_your_browser");
                SetStatus(Strings.Format("ArenaDesktop_arg0_is_available_see_the", outcome.Tag));
                Announcer.Polite(Strings.CoreFormat("announce.update", outcome.Tag ?? Strings.Get("new_version")));
                OfferPortableUpdate(outcome);
                break;
            case UpdateOutcomeKind.Available:
                _updateTag = outcome.Tag;
                _updateUrl = outcome.Url;
                _updateRelease = outcome.Release;
                UpdateItem.Header = Strings.Format("Update_available_arg0", outcome.Tag);
                UpdateItem.ToolTip = Strings.Get("Download_and_install_the_update_inside");
                SetStatus(Strings.Format("ArenaDesktop_arg0_is_available_see_the", outcome.Tag));
                // S6 #54: screen readers hear the update notice too.
                Announcer.Polite(Strings.CoreFormat("announce.update", outcome.Tag ?? Strings.Get("new_version")));
                break;
            case UpdateOutcomeKind.UpToDate:
                if (manual) SetStatus(Strings.Format("You_re_up_to_date_v", version.ToString(3)));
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

    /// <summary>
    /// The portable copy's update prompt: a newer release exists, and
    /// the offer is the release's portable package download in the
    /// browser (Core's PortableUpdateOffer picks the .paf.exe asset, or
    /// the release page for releases that predate the package). Running
    /// that installer over this copy is the update — the package keeps
    /// the Data folder. Nothing is ever downloaded or run by the app
    /// itself in portable mode. Yes opens the download; No snoozes the
    /// reminder until tomorrow through the ordinary snooze setting, so
    /// the launch prompt never nags. The URL is never logged (version
    /// and kind only).
    /// </summary>
    private void OfferPortableUpdate(UpdateOutcome outcome)
    {
        var offer = outcome.Release is null ? null : PortableUpdateOffer.Create(outcome.Release);
        if (offer is null)
        {
            SetStatus(UpdateFailureText.StatusLine(UpdateOutcomeKind.BadData));
            return;
        }
        _log.Info($"Portable update offered: v{offer.Version} ({(offer.IsPackageDownload ? "package download" : "release page")})");
        var answer = System.Windows.MessageBox.Show(this,
            Strings.Format("A_newer_portable_package_arg0_is_ready", "v" + offer.Version),
            Strings.Get("Portable_update_available"),
            MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (answer == MessageBoxResult.Yes)
        {
            OpenExternal(offer.DownloadUrl);
        }
        else
        {
            _settings.UpdateSnoozedUntilUtc =
                UpdateSchedule.SnoozeUntil(DateTimeOffset.UtcNow, UpdateSnooze.Tomorrow);
            SaveSettings();
        }
    }
}

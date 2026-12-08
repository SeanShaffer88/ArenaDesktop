using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Data;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// SettingsWindow, privacy & security half (S7), split out of
/// SettingsWindow.xaml.cs: clear-data choices and execution,
/// site permissions and site data, the counts-only privacy
/// report, and the app lock (idle picker, password set / remove).
/// Pure move from SettingsWindow.xaml.cs — no logic changed.
/// </summary>
public partial class SettingsWindow
{
    // ───────────────────────── S7: privacy & security ─────────────────────────

    private ClearDataChoice SelectedClearChoice =>
        ClearChoiceCombo.SelectedIndex >= 0 && ClearChoiceCombo.SelectedIndex < ClearChoices.Length
            ? ClearChoices[ClearChoiceCombo.SelectedIndex]
            : ClearDataChoice.AllSiteData;

    private ClearDataScope SelectedClearScope =>
        ClearScopeCombo.SelectedIndex == 1 ? ClearDataScope.AllProfiles : ClearDataScope.ActiveProfile;

    private string ActiveProfileName =>
        _working.Profiles.FirstOrDefault(p => p.Id == _working.ActiveProfileId)?.Name ?? "Default";

    private void OnClearChoiceChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        UpdateClearPlanNote();

    /// <summary>The note under the clear controls always states the current choice's consequence + scope (#61) — before anything is deleted.</summary>
    private void UpdateClearPlanNote()
    {
        if (ClearPlanNote is null)
            return;
        ClearPlanNote.Text = LocalizedClearDescribe(SelectedClearChoice) + " " +
            LocalizedClearScope(SelectedClearScope);
    }

    private async void OnClearDataGranular(object sender, RoutedEventArgs e)
    {
        if (_privacy is null)
        {
            ClearResultNote.Text = Strings.Get("The_web_view_isn_t_running");
            return;
        }
        var choice = SelectedClearChoice;
        var scope = SelectedClearScope;
        var targets = scope == ClearDataScope.AllProfiles
            ? _working.Profiles.Select(p => (p.Id, p.Name)).ToList()
            : new List<(string, string)> { (_working.ActiveProfileId, ActiveProfileName) };
        var invoker = FocusReturn.Capture();
        var confirm = System.Windows.MessageBox.Show(this,
            $"{LocalizedClearTitle(choice)} — {LocalizedClearScope(scope)}\n\n" +
            LocalizedClearDescribe(choice),
            Strings.Get("Clear_browsing_data"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
        FocusReturn.Restore(invoker);
        if (confirm != MessageBoxResult.Yes)
            return;
        ClearNowButton.IsEnabled = false;
        try
        {
            var result = await _privacy.ClearAsync(choice, targets);
            ClearResultNote.Text = result.Summary;
            if (result.Success)
                _audit?.Invoke(AuditLog.DataCleared, $"{choice} / {scope}");
            _ = RefreshSiteDataAsync();
            // The pre-v0.11.0 flow, preserved: a successful clear that
            // signed the RUNNING profile out closes Settings (adopting
            // the edits) while the main window lands on Home.
            if (result.Success && result.ActiveProfileTouched && ClearDataPlan.SignsOut(choice))
                DialogResult = true;
        }
        finally
        {
            ClearNowButton.IsEnabled = true;
        }
    }

    // #62: the running profile's saved permission choices, read live.
    private void OnRefreshPermissions(object sender, RoutedEventArgs e) => _ = RefreshPermissionsAsync();

    // ───────────────────── guided self-tests (S10 #92) ─────────────────────

    /// <summary>
    /// Test microphone: run the mic-test window on the live profile's
    /// environment, then show the outcome line plus what Arena's own
    /// saved microphone choice is. Announced (S6 live regions) as well
    /// as shown — the result is the point of the test.
    /// </summary>
    private async void OnTestMicrophone(object sender, RoutedEventArgs e)
    {
        if (_privacy?.LiveEnvironment is not { } environment)
        {
            SelfTestResultText.Text = Strings.Get("The_web_view_is_still_starting");
            return;
        }
        var dialog = new MicTestWindow(environment, _log) { Owner = this };
        FocusReturn.ShowDialog(dialog);
        if (dialog.ResultLine is not { } line)
            return;
        var savedLine = await SavedMicLineAsync();
        SelfTestResultText.Text = line + "\n" + savedLine;
        Announcer.Polite(line);
    }

    /// <summary>Arena's saved microphone choice for arena.ai (the S7 permission record), as one plain line.</summary>
    private async Task<string> SavedMicLineAsync()
    {
        if (_privacy is null || !_privacy.IsLiveReady)
            return GuidedSelfTests.SavedMicLine(null);
        try
        {
            var rows = await _privacy.GetPermissionsAsync();
            var mic = rows.FirstOrDefault(r =>
                r.Kind.Equals("Microphone", StringComparison.OrdinalIgnoreCase)
                && r.Host.Equals("arena.ai", StringComparison.OrdinalIgnoreCase));
            return GuidedSelfTests.SavedMicLine(mic?.State);
        }
        catch
        {
            return GuidedSelfTests.SavedMicLine(null);
        }
    }

    /// <summary>
    /// Send test notification: the main window performs it (it owns the
    /// tray) and returns the Core result line — sent even under quiet
    /// hours/DND because the user asked, with the suppression named.
    /// </summary>
    private void OnTestNotification(object sender, RoutedEventArgs e)
    {
        if (_notificationTest is null)
        {
            SelfTestResultText.Text = Strings.Get("The_test_notification_isn_t_available");
            return;
        }
        var line = _notificationTest();
        SelfTestResultText.Text = line;
        Announcer.Polite(line);
    }

    private async Task RefreshPermissionsAsync()
    {
        PermissionRows.Children.Clear();
        if (_privacy is null || !_privacy.IsLiveReady)
        {
            PermissionsNote.Text = Strings.Get("The_web_view_isn_t_running_8198") +
                Strings.Get("ArenaDesktop_s_own_policy_stands_either");
            return;
        }
        try
        {
            var rows = await _privacy.GetPermissionsAsync();
            PermissionsNote.Text = rows.Count == 0
                ? Strings.Get("No_site_has_a_saved_permission")
                : Strings.Get("Saved_choices_in_this_profile_from");
            foreach (var row in rows)
            {
                var line = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    Margin = new Thickness(0, 2, 0, 2),
                };
                line.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = $"{row.Kind} — {row.Host} — {row.State}",
                    Width = 218,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                line.Children.Add(PermissionButton(Strings.Get("Allow"), row, CoreWebView2PermissionState.Allow));
                line.Children.Add(PermissionButton(Strings.Get("Block"), row, CoreWebView2PermissionState.Deny));
                line.Children.Add(PermissionButton(Strings.Get("Forget"), row, CoreWebView2PermissionState.Default));
                PermissionRows.Children.Add(line);
            }
        }
        catch (Exception ex)
        {
            PermissionsNote.Text = Strings.Format("Couldn_t_read_saved_permissions_arg0", ex.Message);
        }
    }

    private System.Windows.Controls.Button PermissionButton(string label, PermissionRow row, CoreWebView2PermissionState state)
    {
        var button = new System.Windows.Controls.Button
        {
            Content = label,
            Width = 58,
            Margin = new Thickness(4, 0, 0, 0),
            Tag = (row, state),
            ToolTip = Strings.Format("arg0_arg1_for_arg2", label, row.Kind, row.Host),
        };
        button.Click += OnPermissionButton;
        return button;
    }

    private async void OnPermissionButton(object sender, RoutedEventArgs e)
    {
        if (_privacy is null || sender is not System.Windows.Controls.Button { Tag: (PermissionRow row, CoreWebView2PermissionState state) })
            return;
        try
        {
            await _privacy.SetPermissionAsync(row.Kind, row.Origin, state);
            await RefreshPermissionsAsync();
        }
        catch (Exception ex)
        {
            PermissionsNote.Text = Strings.Format("Couldn_t_change_that_permission_arg0", ex.Message);
        }
    }

    // #63: per-profile site data (folder size + cookie counts).
    private void OnRefreshSiteData(object sender, RoutedEventArgs e) => _ = RefreshSiteDataAsync();

    private async Task RefreshSiteDataAsync()
    {
        SiteDataRows.Children.Clear();
        foreach (var profile in _working.Profiles.ToList())
        {
            var label = new System.Windows.Controls.TextBlock
            {
                Text = Strings.Format("arg0_measuring", profile.Name),
                Width = 300,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var clearButton = new System.Windows.Controls.Button
            {
                Content = Strings.Get("Clear_this_profile"),
                Width = 118,
                Margin = new Thickness(4, 0, 0, 0),
                Tag = profile.Id,
                ToolTip = Strings.Format("Clear_all_site_data_for_arg0", profile.Name),
            };
            clearButton.Click += OnClearOneProfile;
            System.Windows.Automation.AutomationProperties.SetName(clearButton, $"{Strings.Get("Clear_this_profile")}: {profile.Name}");
            // S8 #75: the manual cache cleanup — disposable caches
            // only, from the same allowlist the automatic cap uses.
            var cleanButton = new System.Windows.Controls.Button
            {
                Content = Strings.Get("Clean_caches"),
                Width = 92,
                Margin = new Thickness(4, 0, 0, 0),
                Tag = profile.Id,
                ToolTip = Strings.Format("Delete_only_arg0_s_disposable_caches", profile.Name),
            };
            cleanButton.Click += OnCleanProfileCaches;
            System.Windows.Automation.AutomationProperties.SetName(cleanButton, $"{Strings.Get("Clean_caches")}: {profile.Name}");
            var line = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 2),
            };
            line.Children.Add(label);
            line.Children.Add(clearButton);
            line.Children.Add(cleanButton);
            SiteDataRows.Children.Add(line);

            var bytes = ProfileDataInfo.MeasureFolderBytes(AppPaths.ProfileDir(profile.Id));
            var sizeText = bytes is { } b ? DownloadText.FormatBytes(b) : Strings.Get("no_data_folder_yet");
            var cookieText = Strings.Get("cookie_count_unavailable");
            if (_privacy is not null && await _privacy.GetCookieSummaryAsync(profile.Id) is { } cookies)
            {
                cookieText = cookies.Count == 0
                    ? Strings.Get("no_cookies")
                    : Strings.Format("arg0_cookies_across_arg1_site_s", cookies.Count, cookies.Domains.Count);
            }
            // S8 #75: the cap and its last cleanup ride along so the
            // cleanup is visible here, never silent.
            var capText = profile.DataCapBytes > 0 ? Strings.Format("cap_arg0", CapLabel(profile.DataCapBytes)) : "";
            if (profile.LastCacheCleanupUtc is { } cleanedUtc)
                capText += Strings.Format("caches_cleaned_arg0_arg1", cleanedUtc.LocalDateTime.ToString("MMM d"), DownloadText.FormatBytes(profile.LastCacheCleanupFreedBytes));
            label.Text = Strings.Format("ProfileData_Line", profile.Name, sizeText, cookieText, capText);
        }
    }

    /// <summary>
    /// Manual cache cleanup (S8 #75): the plan comes from Core's
    /// allowlist model — only disposable cache folders, never cookies
    /// or session storage — runs off the UI thread, stamps the
    /// profile, and refreshes the rows so the result is visible.
    /// </summary>
    private async void OnCleanProfileCaches(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string profileId })
            return;
        var profile = _working.Profiles.FirstOrDefault(p => p.Id == profileId);
        if (profile is null)
            return;
        var profileDir = AppPaths.ProfileDir(profile.Id);
        var outcome = await Task.Run(() => CacheCleanupRunner.RunManual(profileDir, _log));
        if (outcome.DeletedCount > 0)
        {
            profile.LastCacheCleanupUtc = DateTimeOffset.UtcNow;
            profile.LastCacheCleanupFreedBytes = outcome.FreedBytes;
        }
        ClearResultNote.Text = outcome.DeletedCount == 0
            ? Strings.Format("arg0_no_disposable_caches_to_clean", profile.Name)
            : Strings.Format("arg0_cleaned_arg1_cache_folder_s", profile.Name, outcome.DeletedCount, DownloadText.FormatBytes(outcome.FreedBytes));
        _ = RefreshSiteDataAsync();
        UpdateProfileButtons();
    }

    private async void OnClearOneProfile(object sender, RoutedEventArgs e)
    {
        if (_privacy is null || sender is not System.Windows.Controls.Button { Tag: string profileId })
            return;
        var profile = _working.Profiles.FirstOrDefault(p => p.Id == profileId);
        if (profile is null)
            return;
        var invoker = FocusReturn.Capture();
        var confirm = System.Windows.MessageBox.Show(this,
            Strings.Format("Clear_all_site_data_for_arg0_8f5a", profile.Name) + "\n\n" + LocalizedClearDescribe(ClearDataChoice.AllSiteData),
            Strings.Get("Clear_this_profile_a8e5"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
        FocusReturn.Restore(invoker);
        if (confirm != MessageBoxResult.Yes)
            return;
        var result = await _privacy.ClearAsync(
            ClearDataChoice.AllSiteData, new List<(string, string)> { (profile.Id, profile.Name) });
        ClearResultNote.Text = result.Summary;
        _ = RefreshSiteDataAsync();
        if (result.Success && result.ActiveProfileTouched)
            DialogResult = true; // the running profile signed out — same close-and-adopt as the old clear
    }

    // #67: the counts-only privacy report (+ the #62 recent denials).
    private void RefreshPrivacyReport()
    {
        PrivacyStats stats;
        try { stats = PrivacyStatsStore.Load(AppPaths.PrivacyStatsPath); }
        catch { stats = new PrivacyStats(); }
        var sb = new StringBuilder();
        var since = stats.SinceUtc is { } sinceUtc ? Strings.Format("Since_arg0_on", sinceUtc.LocalDateTime.ToString("yyyy-MM-dd")) : Strings.Get("On");
        sb.AppendLine(Strings.Format("arg0_this_PC_all_profiles_combined", since));
        sb.AppendLine(Strings.Format("arg0_page_navigations_it_won_t", stats.Total(PrivacyEventCategory.BlockedNavigation)));
        sb.AppendLine(Strings.Format("arg0_pop_up_new_window_requests", stats.Total(PrivacyEventCategory.BlockedNewWindow)));
        sb.AppendLine(Strings.Format("arg0_permission_requests", stats.Total(PrivacyEventCategory.DeniedPermission)));
        var rows = stats.Rows().Take(6).ToList();
        if (rows.Count > 0)
        {
            sb.AppendLine(Strings.Get("Most_common"));
            foreach (var row in rows)
            {
                var what = row.Category switch
                {
                    nameof(PrivacyEventCategory.BlockedNavigation) => Strings.Get("blocked_navigation"),
                    nameof(PrivacyEventCategory.BlockedNewWindow) => Strings.Get("blocked_new_window"),
                    nameof(PrivacyEventCategory.DeniedPermission) => Strings.Get("denied_permission"),
                    _ => row.Category,
                };
                sb.AppendLine(Strings.Format("arg0_arg1_arg2", row.Count, what, row.Kind) +
                              (string.IsNullOrEmpty(row.Host) ? "" : $" — {row.Host}"));
            }
        }
        PrivacyReportText.Text = sb.ToString().TrimEnd();
        PermissionDenialsText.Text = stats.RecentDenials.Count == 0
            ? Strings.Get("Recently_denied_by_ArenaDesktop_nothing_yet")
            : Strings.Get("Recently_denied_by_ArenaDesktop_this_PC") + "\n" + string.Join("\n",
                stats.RecentDenials.Take(8).Select(d =>
                    Strings.Format("arg0_arg1_arg2_c067", d.TimeUtc.LocalDateTime.ToString("MMM d, HH:mm"), d.Kind, (string.IsNullOrEmpty(d.Host) ? Strings.Get("(unknown site)") : d.Host))));
    }

    private void OnResetPrivacyStats(object sender, RoutedEventArgs e)
    {
        var invoker = FocusReturn.Capture();
        var confirm = System.Windows.MessageBox.Show(this,
            Strings.Get("Start_the_privacy_report_s_counts_556c"),
            Strings.Get("Reset_privacy_counters"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        FocusReturn.Restore(invoker);
        if (confirm != MessageBoxResult.Yes)
            return;
        try
        {
            PrivacyStatsStore.Save(AppPaths.PrivacyStatsPath, new PrivacyStats());
            _log.Info("Privacy report counters reset from Settings");
        }
        catch (Exception ex)
        {
            _log.Warn($"Privacy report reset failed: {ex.Message}");
        }
        RefreshPrivacyReport();
    }

    private void OnViewLog(object sender, RoutedEventArgs e)
    {
        var dialog = new LogViewerWindow { Owner = this };
        ShellTextScaling.Apply(dialog, _working.ShellFontScale);
        FocusReturn.ShowDialog(dialog);
    }

    // #70: data-folder shortcut + the backup guide.
    private void OnOpenDataFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.RootDir);
            Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.RootDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Warn($"Open data folder failed: {ex.Message}");
            ImportNote.Text = Strings.Format("Couldn_t_open_the_data_folder", ex.Message, AppPaths.RootDir);
        }
    }

    private void OnBackupGuide(object sender, RoutedEventArgs e)
    {
        var webViewRoot = Path.GetDirectoryName(AppPaths.WebViewDataDir) ?? AppPaths.WebViewDataDir;
        var invoker = FocusReturn.Capture();
        System.Windows.MessageBox.Show(this,
            BackupGuide.Compose(AppPaths.RootDir, webViewRoot),
            Strings.Get("Back_up_ArenaDesktop"), MessageBoxButton.OK, MessageBoxImage.Information);
        FocusReturn.Restore(invoker);
    }

    // #64: the app lock — set/change/remove + the two switches. The
    // credential fields on the clone are write-through from these
    // dialogs (like the toolbar editor); OK adopts them, Cancel
    // discards them, exactly like every other setting here.
    private bool _syncingLockControls;

    /// <summary>One entry in the idle-lock picker (enhancement pack 10).</summary>
    private sealed record IdleLockOption(int Minutes, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// Fill the idle picker from <see cref="IdleLock.OfferedMinutes"/>.
    /// Rebuilt (not appended to) so reopening Settings cannot duplicate
    /// entries, and the stored value is selected when it is one of the
    /// offered ones — an out-of-range value would already have been
    /// sanitized to "never" on load.
    /// </summary>
    private void RebuildIdleLockCombo(int selectedMinutes)
    {
        if (AppLockIdleCombo is null)
            return;
        AppLockIdleCombo.Items.Clear();
        foreach (var minutes in IdleLock.OfferedMinutes)
        {
            var label = minutes == IdleLock.NeverMinutes
                ? "Never"
                : minutes < 60
                    ? $"{minutes} minutes"
                    : $"{minutes / 60} hour{(minutes == 60 ? "" : "s")}";
            AppLockIdleCombo.Items.Add(new IdleLockOption(minutes, label));
        }
        // OfType, not a cast: ComboBox.Items is only the non-generic
        // ICollection, so `as IEnumerable<IdleLockOption>` would quietly
        // be null and the picker would always sit on "Never" no matter
        // what had been saved.
        var wanted = AppLockIdleCombo.Items
            .OfType<IdleLockOption>()
            .FirstOrDefault(o => o.Minutes == IdleLock.Sanitize(selectedMinutes));
        AppLockIdleCombo.SelectedItem = wanted ?? AppLockIdleCombo.Items[0];
    }

    /// <summary>Keep the explanatory line in step with the picker.</summary>
    private void OnAppLockIdleChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingLockControls || AppLockIdleNote is null)
            return;
        var minutes = (AppLockIdleCombo.SelectedItem as IdleLockOption)?.Minutes ?? IdleLock.NeverMinutes;
        AppLockIdleNote.Text = AppLock.HasValidRecord(_working)
            ? IdleLock.SummaryText(minutes)
            : "Set a password first — ArenaDesktop never locks itself while no password is set.";
    }

    private void RefreshLockUi()
    {
        var hasRecord = AppLock.HasValidRecord(_working);
        _syncingLockControls = true;
        AppLockEnabledCheck.IsChecked = _working.AppLockEnabled && hasRecord;
        AppLockTrayHideCheck.IsChecked = _working.AppLockOnTrayHide;
        RebuildIdleLockCombo(_working.AppLockIdleMinutes);
        AppLockIdleNote.Text = hasRecord
            ? IdleLock.SummaryText(_working.AppLockIdleMinutes)
            : "Set a password first — ArenaDesktop never locks itself while no password is set.";
        _syncingLockControls = false;
        AppLockTrayHideCheck.IsEnabled = hasRecord;
        AppLockIdleCombo.IsEnabled = hasRecord;
        RemoveLockPasswordButton.Visibility = hasRecord ? Visibility.Visible : Visibility.Collapsed;
        // The idle-lock sentence is only added when it is actually set:
        // naming a lock that never fires would be worse than silence.
        var idleSentence = IdleLock.IsEnabled(_working.AppLockIdleMinutes)
            ? $" It also locks itself after {IdleLock.Sanitize(_working.AppLockIdleMinutes)} minutes with no input."
            : "";
        AppLockStatusText.Text = hasRecord
            ? _working.AppLockEnabled
                ? Strings.Get("App_lock_is_ON_your_password") + idleSentence
                : Strings.Get("A_password_is_set_but_the")
            : Strings.Get("App_lock_is_off_Set_a");
    }

    private void OnAppLockEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingLockControls)
            return;
        if (AppLockEnabledCheck.IsChecked == true && !AppLock.HasValidRecord(_working))
        {
            // Can't enable with no credential: go straight to setting one.
            if (!PromptSetLockPassword())
            {
                _syncingLockControls = true;
                AppLockEnabledCheck.IsChecked = false;
                _syncingLockControls = false;
            }
        }
        _working.AppLockEnabled = AppLockEnabledCheck.IsChecked == true && AppLock.HasValidRecord(_working);
        RefreshLockUi();
    }

    private void OnSetLockPassword(object sender, RoutedEventArgs e)
    {
        // Changing an existing password first proves the current one —
        // the app is unlocked, but a walk-up user shouldn't be able to
        // swap the lock's password from an unattended unlocked session.
        if (AppLock.TryGetRecord(_working, out var existing) && existing is not null)
        {
            var current = new PasswordPromptWindow(
                Strings.Get("Type_your_CURRENT_app_password_or"), confirm: false) { Owner = this };
            if (FocusReturn.ShowDialog(current) != true)
                return;
            if (!AppLock.Verify(current.Password, existing))
            {
                AppLockNote.Text = Strings.Get("That_s_not_the_current_password");
                return;
            }
        }
        PromptSetLockPassword();
    }

    /// <summary>Ask for a new lock password (twice) and store its record on the clone. True when one was set.</summary>
    private bool PromptSetLockPassword()
    {
        var prompt = new PasswordPromptWindow(
            Strings.Get("Choose_an_app_password_or_PIN"),
            confirm: true, AppLock.MinCredentialLength, AppLock.MaxCredentialLength) { Owner = this };
        if (FocusReturn.ShowDialog(prompt) != true)
            return false;
        AppLock.SetCredential(_working, prompt.Password);
        AppLockNote.Text = Strings.Get("App_password_set_the_lock_is");
        RefreshLockUi();
        return true;
    }

    private void OnRemoveLockPassword(object sender, RoutedEventArgs e)
    {
        var invoker = FocusReturn.Capture();
        var confirm = System.Windows.MessageBox.Show(this,
            Strings.Get("Remove_the_app_password_and_turn_6343"),
            Strings.Get("Remove_app_password"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        FocusReturn.Restore(invoker);
        if (confirm != MessageBoxResult.Yes)
            return;
        AppLock.RemoveCredential(_working);
        AppLockNote.Text = Strings.Get("App_password_removed_the_lock_is");
        RefreshLockUi();
    }
}

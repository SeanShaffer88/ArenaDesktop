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

/// <summary>Profile accent color key → brush for the profile list dot (S3 #24); "no color" paints transparent.
/// Media types are fully qualified: the WinForms global usings make the short names ambiguous with System.Drawing.</summary>
public sealed class ProfileColorBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string key && ProfileColors.HexFor(key) is { } hex
            ? new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex))
            : System.Windows.Media.Brushes.Transparent;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Edits a CLONE of the app settings (see AppSettings.Clone): OK adopts the
/// clone, Cancel discards it. The live actions live in the Privacy &amp;
/// security section (S7): clear-data, permissions, and site data run
/// against the WebView2 profiles through the main window's
/// <see cref="WebPrivacyGateway"/> — they act on profile data, not on
/// settings, so they take effect immediately and Cancel can't undo them
/// (each one confirms first and says exactly what it will do).
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly AppSettings _working;
    private readonly DiagnosticLog _log;
    private readonly WebPrivacyGateway? _privacy;
    private readonly Action<AppSettings, string> _switchProfile;
    private readonly Action<string, string>? _audit;
    private readonly Func<string>? _notificationTest;
    private readonly Func<string>? _globalHotkeyStatus;
    private readonly List<System.Windows.FrameworkElement> _searchControlMatches = new();
    private readonly List<string> _searchControlSectionIds = new();
    private int _searchControlMatchIndex;

    public SettingsWindow(AppSettings working, DiagnosticLog log, WebPrivacyGateway? privacy,
        Action<AppSettings, string> switchProfile, Func<string>? notificationTest = null,
        Func<string>? globalHotkeyStatus = null, Action<string, string>? audit = null)
    {
        _working = working;
        _log = log;
        _privacy = privacy;
        _switchProfile = switchProfile;
        _audit = audit;
        _notificationTest = notificationTest;
        _globalHotkeyStatus = globalHotkeyStatus;
        InitializeComponent();

        // Restore the remembered size and section after the left navigation
        // and its page viewport have been created.
        Width = _working.SettingsWindowWidth;
        if (_working.SettingsWindowHeight > 0)
            Height = _working.SettingsWindowHeight;
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        Loaded += OnSettingsLoaded;

        // The section registry (S5 #41/#48): id ↔ page container ↔ header,
        // in layout order — shared by navigation, search and memory.
        _sections = new (string, System.Windows.FrameworkElement, System.Windows.Controls.TextBlock)[]
        {
            (SettingsSearch.BehaviorId, SectionBehavior, HeaderBehavior),
            (SettingsSearch.TrayId, SectionTray, HeaderTray),
            (SettingsSearch.ProfilesId, SectionProfiles, HeaderProfiles),
            (SettingsSearch.AppearanceId, SectionAppearance, HeaderAppearance),
            (SettingsSearch.ZoomId, SectionZoom, HeaderZoom),
            (SettingsSearch.AccessibilityId, SectionAccessibility, HeaderAccessibility),
            (SettingsSearch.DownloadsId, SectionDownloads, HeaderDownloads),
            (SettingsSearch.DataId, SectionData, HeaderData),
            (SettingsSearch.PrivacyId, SectionPrivacy, HeaderPrivacy),
            (SettingsSearch.AdvancedId, SectionAdvanced, HeaderAdvanced),
        };
        SectionNavigation.ItemsSource = SettingsSearch.Sections;

        // S6 #57: the zoom lists come from the step table for the
        // working extended-range choice; the toggle rebuilds them.
        RebuildZoomCombos();
        // S6 #53: key capture for the shortcut editor runs at window
        // level (tunneling), active only while a capture is armed.
        PreviewKeyDown += OnSettingsPreviewKeyDown;

        // S5 (#43/#44/#46): theme choices in ThemeMode order, accent
        // keys parallel to AccentCombo's items, text-scale factors.
        _languageKeys.AddRange(new[] { Core.UiCulture.SystemDefault, "en", "es" });
        ThemeCombo.Items.Add(Strings.Get("Dark"));
        ThemeCombo.Items.Add(Strings.Get("Light"));
        ThemeCombo.Items.Add(Strings.Get("Follow_Windows"));
        // Shell layouts in ShellLayout order (Standard / Compact
        // Focus / Left Rail) — the combo index IS the enum value.
        LayoutCombo.Items.Add(Strings.Get("Standard"));
        LayoutCombo.Items.Add(Strings.Get("Compact_Focus"));
        LayoutCombo.Items.Add(Strings.Get("Left_Rail"));
        // Phase 4: language choices — System default, then each supported
        // language named in its own language; _languageKeys parallels items.
        LanguageCombo.Items.Add(Strings.Get("System_default"));
        LanguageCombo.Items.Add("English");
        LanguageCombo.Items.Add("Español");
        foreach (var (key, _, _) in AccentPalette.Palette)
        {
            _accentKeys.Add(key);
            AccentCombo.Items.Add(key);
        }
        foreach (var factor in ShellTextScale.Allowed)
            TextScaleCombo.Items.Add(ShellTextScale.FormatPercent(factor));

        // S3 #24: accent-color choices — "None" then the fixed palette.
        _colorKeys.Add(null);
        ProfileColorCombo.Items.Add(Strings.Get("None"));
        foreach (var (key, _) in ProfileColors.Palette)
        {
            _colorKeys.Add(key);
            ProfileColorCombo.Items.Add(key);
        }

        // S2 (#16/#21): collision-policy and history-cap choices.
        CollisionPolicyCombo.Items.Add(Strings.Get("Save_as_a_new_name"));
        CollisionPolicyCombo.Items.Add(Strings.Get("Ask_where_to_save"));
        foreach (var cap in DownloadHistoryStore.AllowedCaps)
            HistoryCapCombo.Items.Add(cap.ToString());

        // S8 #75: the per-profile data-cap choices (Off / 500 MB /
        // 1 GB / 2 GB), parallel to ProfileDataCaps.Allowed.
        foreach (var cap in ProfileDataCaps.Allowed)
            ProfileDataCapCombo.Items.Add(ProfileDataCaps.Label(cap));

        // S7 #61: the clear-data choices, titled by Core's plan model
        // so the UI and the confirm dialog always agree.
        foreach (var choice in ClearChoices)
            ClearChoiceCombo.Items.Add(ClearDataPlan.Title(choice));
        ClearScopeCombo.Items.Add(Strings.Get("This_profile_only"));
        ClearScopeCombo.Items.Add(Strings.Get("All_profiles"));
        ClearChoiceCombo.SelectedIndex = 2; // All site data — the pre-v0.11.0 behavior, one click away
        ClearScopeCombo.SelectedIndex = 0;

        // S4 (#34/#38): suspend-timeout and quiet-hours choices. The
        // quiet-hours combos offer whole hours only — minute precision
        // would be settings-file-only precision theatre.
        foreach (var option in SuspendTimeoutChoices)
            SuspendTimeoutCombo.Items.Add(option.Label);
        // S9 (#83/#88): update frequency + channel choices.
        foreach (var option in UpdateFrequencyChoices)
            UpdateFrequencyCombo.Items.Add(option.Label);
        foreach (var option in UpdateChannelChoices)
            UpdateChannelCombo.Items.Add(option.Label);
        for (var hour = 0; hour < 24; hour++)
        {
            QuietStartCombo.Items.Add($"{hour:00}:00");
            QuietEndCombo.Items.Add($"{hour:00}:00");
        }

        // Modes pack (v0.3.0): the startup-mode shapes, the specific
        // mode list, and the three favorite pickers ("None" first,
        // then the registry's labels — the parallel id lists below
        // turn a combo index back into a mode id).
        StartupModeCombo.Items.Add(Strings.Get("Battle_Arena_home"));
        StartupModeCombo.Items.Add(Strings.Get("Last_mode_I_used"));
        StartupModeCombo.Items.Add(Strings.Get("A_specific_mode"));
        foreach (var mode in ArenaModes.All)
        {
            _startupSpecificModeIds.Add(mode.Id);
            StartupSpecificModeCombo.Items.Add(Strings.Core($"mode.{mode.Id}.label"));
            _favoriteModeIds.Add(mode.Id);
        }
        foreach (var combo in new[] { FavoriteMode1Combo, FavoriteMode2Combo, FavoriteMode3Combo })
        {
            combo.Items.Add(Strings.Get("None"));
            foreach (var mode in ArenaModes.All)
                combo.Items.Add(Strings.Core($"mode.{mode.Id}.label"));
        }

        LoadControls();
    }

    /// <summary>Clear-data choices in display order (S7 #61), parallel to ClearChoiceCombo's items.</summary>
    private static readonly ClearDataChoice[] ClearChoices =
    {
        ClearDataChoice.Cookies, ClearDataChoice.Cache, ClearDataChoice.AllSiteData,
    };

    /// <summary>Suspend-timeout choices in display order (S4 #34), parallel to SuspendTimeoutCombo's items.</summary>
    private static readonly (SuspendTimeout Value, string Label)[] SuspendTimeoutChoices =
    {
        (SuspendTimeout.OneMinute, Strings.Get("S_1_minute")),
        (SuspendTimeout.FiveMinutes, Strings.Get("S_5_minutes")),
        (SuspendTimeout.FifteenMinutes, Strings.Get("S_15_minutes")),
        (SuspendTimeout.Never, Strings.Get("Never")),
    };

    /// <summary>Update check-frequency choices in display order (S9 #83), parallel to UpdateFrequencyCombo's items.</summary>
    private static readonly (UpdateCheckFrequency Value, string Label)[] UpdateFrequencyChoices =
    {
        (UpdateCheckFrequency.EveryLaunch, Strings.Get("Every_launch")),
        (UpdateCheckFrequency.Daily, Strings.Get("Once_a_day")),
        (UpdateCheckFrequency.Weekly, Strings.Get("Once_a_week")),
        (UpdateCheckFrequency.ManualOnly, Strings.Get("Manual_only_I_ll_check_myself")),
    };

    /// <summary>Update channel choices in display order (S9 #88), parallel to UpdateChannelCombo's items.</summary>
    private static readonly (UpdateChannel Value, string Label)[] UpdateChannelChoices =
    {
        (UpdateChannel.Stable, Strings.Get("Stable_releases_only")),
        (UpdateChannel.IncludePrereleases, Strings.Get("Stable_pre_releases")),
    };

    /// <summary>Mode ids parallel to StartupSpecificModeCombo's items (v0.3.0).</summary>
    private readonly List<string> _startupSpecificModeIds = new();

    /// <summary>Mode ids parallel to the favorite combos' items after "None" (v0.3.0).</summary>
    private readonly List<string> _favoriteModeIds = new();

    /// <summary>(Re)fill every control from the working settings — at open and after an import.</summary>
    private void LoadControls()
    {
        _loadFailures.Clear();
        StartWithWindowsCheck.IsChecked = _working.StartWithWindows;
        StartMinimizedCheck.IsChecked = _working.StartMinimizedToTray;
        CloseToTrayCheck.IsChecked = _working.CloseToTray;
        SimpleModeCheck.IsChecked = _working.SimpleMode;
        SuspendInTrayCheck.IsChecked = _working.SuspendWhenInTray;
        var timeoutIndex = Array.FindIndex(SuspendTimeoutChoices, c => c.Value == _working.TraySuspendTimeout);
        SuspendTimeoutCombo.SelectedIndex = timeoutIndex >= 0 ? timeoutIndex : 1;
        TraySingleClickCheck.IsChecked = _working.TraySingleClickRestore;
        FlashOnAttentionCheck.IsChecked = _working.FlashTaskbarOnAttention;
        QuietHoursCheck.IsChecked = _working.QuietHoursEnabled;
        QuietStartCombo.SelectedIndex = Math.Clamp(_working.QuietHoursStartMinutes / 60, 0, 23);
        QuietEndCombo.SelectedIndex = Math.Clamp(_working.QuietHoursEndMinutes / 60, 0, 23);
        CheckUpdatesCheck.IsChecked = _working.CheckForUpdates;
        // S9: update frequency/channel, What's New opt-out, snooze state.
        var freqIndex = Array.FindIndex(UpdateFrequencyChoices, c => c.Value == _working.UpdateCheckFrequency);
        UpdateFrequencyCombo.SelectedIndex = freqIndex >= 0 ? freqIndex : 0;
        var channelIndex = Array.FindIndex(UpdateChannelChoices, c => c.Value == _working.UpdateChannel);
        UpdateChannelCombo.SelectedIndex = channelIndex >= 0 ? channelIndex : 0;
        ShowWhatsNewCheck.IsChecked = _working.ShowWhatsNew;
        Guard("the update snooze line", RefreshUpdateSnoozeNote);
        // Modes pack (v0.3.0): the startup-mode shape picks the combo;
        // the specific combo follows the stored mode id; each
        // favorite combo shows its stored pick (or "None").
        StartupModeCombo.SelectedIndex = StartupModes.KindOf(_working.StartupMode) switch
        {
            StartupModeKind.Last => 1,
            StartupModeKind.Specific => 2,
            _ => 0,
        };
        var specificIndex = _startupSpecificModeIds.IndexOf(
            StartupModes.SpecificModeId(_working.StartupMode) ?? ArenaModes.BattleId);
        StartupSpecificModeCombo.SelectedIndex = specificIndex >= 0 ? specificIndex : 0;
        var favoriteCombos = new[] { FavoriteMode1Combo, FavoriteMode2Combo, FavoriteMode3Combo };
        for (var i = 0; i < favoriteCombos.Length; i++)
        {
            var favoriteId = i < _working.FavoriteModeIds.Count ? _working.FavoriteModeIds[i] : null;
            var favoriteIndex = favoriteId is null ? -1 : _favoriteModeIds.IndexOf(favoriteId);
            favoriteCombos[i].SelectedIndex = favoriteIndex >= 0 ? favoriteIndex + 1 : 0;
        }
        RefreshStartupSpecificEnabled();
        AskWhereToSaveCheck.IsChecked = _working.AskWhereToSave;
        NotifyDownloadCompleteCheck.IsChecked = _working.NotifyWhenDownloadCompletes;
        CollisionPolicyCombo.SelectedIndex = _working.CollisionPolicy == DownloadCollisionPolicy.AskWhereToSave ? 1 : 0;
        HistoryCapCombo.SelectedItem = DownloadHistoryStore.SanitizeCap(_working.DownloadHistoryCap).ToString();
        DownloadsFolderText.Text = _working.DownloadsFolder ?? "";
        // Enhancement pack: the folder health check and the pinned-mode row.
        Guard("the downloads-folder check", RefreshDownloadsFolderHealth);
        Guard("the pinned-mode row", RefreshPinnedModeRow);
        // (Behavior also owns the pinned-mode row; its note above the
        // row points at ⋯ → Pin this mode for setting it.)

        // S6: extended zoom range (its handler rebuilds the step lists
        // when it changes), reduce motion, the shortcut editor rows.
        ExtendedZoomCheck.IsChecked = _working.ExtendedZoomRange;
        RebuildZoomCombos();
        ReduceMotionCombo.SelectedIndex = (int)_working.ReduceMotion;
        RebuildShortcutRows();

        // S11: the global hotkey editor (#96 — its status line reports
        // the LIVE registration, which the main window owns) and the
        // arenadesktop:// links toggle (#99 — its status line reads the
        // actual registration, not the clone).
        // A lambda, not a method group: RefreshGlobalHotkeyControls takes an
        // optional override, and an optional parameter does not convert to Action.
        Guard("the global hotkey row", () => RefreshGlobalHotkeyControls());
        ProtocolLinksCheck.IsChecked = _working.RegisterProtocolLinks;
        ProtocolStatus.Text = ProtocolRegistration.StatusText(_working);

        var current = ZoomMath.FormatPercent(_working.ZoomFactor);
        ZoomCombo.SelectedItem = ZoomCombo.Items.Contains(current) ? current : "100%";

        // S5: appearance controls + the toolbar editor + the data note.
        ThemeCombo.SelectedIndex = (int)_working.Theme;
        var languageIndex = _languageKeys.IndexOf(_working.Language);
        LanguageCombo.SelectedIndex = languageIndex >= 0 ? languageIndex : 0;
        LayoutCombo.SelectedIndex = (int)_working.ShellLayout;
        DimToolbarCheck.IsChecked = _working.DimToolbarWhenReading;
        SpeakStatusCheck.IsChecked = _working.SpeakStatusMessages;
        RebuildClipboardLifetimeCombo();
        var accentIndex = _accentKeys.IndexOf(_working.AccentColor);
        AccentCombo.SelectedIndex = accentIndex >= 0 ? accentIndex : 0;
        TextScaleCombo.SelectedItem = ShellTextScale.FormatPercent(_working.ShellFontScale);
        RebuildToolbarEditor();
        PermissionsTransparencyText.Text = PermissionsTransparency.RenderText();
        AuditList.ItemsSource = AuditLog.ReadRecent(AppPaths.AuditLogPath, 100)
            .Select(a => $"{a.Utc.LocalDateTime:yyyy-MM-dd HH:mm} — {a.Kind}: {a.Detail}").ToList();
        PortableNote.Text = AppPaths.IsPortable
            ? Strings.Format("Portable_mode_is_ON_settings_download", AppPaths.RootDir)
            : Strings.Format("Settings_download_history_and_logs_live", AppPaths.RootDir);

        // Reading a profile's folder size touches the disk, which is the one
        // part of this that can fail on a machine that is not ours.
        Guard("the profile list", () => RefreshProfileCombo(_working.ActiveProfileId));

        // S7: privacy section state — the autofill toggles (#68), the
        // clear-data plan note (#61), the app lock (#64), the privacy
        // report (#67), and the two live reads (#62/#63, fire-and-
        // forget: they fill their rows when WebView2 answers).
        PasswordAutosaveCheck.IsChecked = _working.PasswordAutosaveEnabled;
        GeneralAutofillCheck.IsChecked = _working.GeneralAutofillEnabled;
        SharedFolderCheck.IsChecked = _working.SharedFolderEnabled;
        SharedFolderText.Text = _working.SharedFolderPath ?? "";
        Guard("the clear-data note", UpdateClearPlanNote);
        Guard("the app-lock row", RefreshLockUi);
        Guard("the privacy report", RefreshPrivacyReport);
        // Both of these are fire-and-forget reads that fill their rows when
        // WebView2 answers; guarding them keeps an immediate failure from
        // escaping the load.
        Guard("the permissions row", () => _ = RefreshPermissionsAsync());
        Guard("the site-data row", () => _ = RefreshSiteDataAsync());
        Guard("the backup list", RefreshBackupRows); // S8 #79: the rotating-backup list

        // S5 #46: the Settings window's own text follows the scale
        // (re-applied after every LoadControls — the design sizes are
        // remembered, so this never compounds).
        Guard("text scaling", () => ShellTextScaling.Apply(this, _working.ShellFontScale));

        ShowLoadFailures();
    }

    /// <summary>Load-time steps that threw (v0.13.0), named in the banner and the log.</summary>
    private readonly List<string> _loadFailures = new();

    /// <summary>
    /// Run one load step. A failure is logged with the step's name and listed
    /// in the banner; the rest of the window still loads and still works.
    /// Before this, any single throw here meant Settings never appeared and the
    /// user got a message box pointing at a log file (the v0.12.0 report).
    /// </summary>
    private void Guard(string step, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _loadFailures.Add(step);
            _log.Error($"Settings: {step} failed: {ex}");
        }
    }

    /// <summary>Show what did not load, or hide the banner when everything did.</summary>
    private void ShowLoadFailures()
    {
        if (LoadFailureBanner is null)
            return;
        if (_loadFailures.Count == 0)
        {
            LoadFailureBanner.Visibility = Visibility.Collapsed;
            return;
        }
        // Whole sentences, no fragment: the old text led with the bare step
        // name ("the profile list. The rest of this window works…"), which
        // read as a sentence cut off mid-thought. Name what could not be
        // shown, say the rest works, and say where the details live.
        LoadFailureDetail.Text =
            $"Could not show: {string.Join("; ", _loadFailures)}. " +
            "Everything else in this window works as normal. " +
            "The log has the technical details — open it from the ⋯ menu: Help → View log.";
        LoadFailureBanner.Visibility = Visibility.Visible;
    }

    /// <summary>The snooze line + its cancel button (S9 #83): visible only while a snooze is actually in force.</summary>
    private void RefreshUpdateSnoozeNote()
    {
        if (_working.UpdateSnoozedUntilUtc is { } until && DateTimeOffset.UtcNow < until)
        {
            UpdateSnoozeNote.Text = UpdateSchedule.DescribeSnooze(until);
            StopSnoozeButton.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateSnoozeNote.Text = "";
            StopSnoozeButton.Visibility = Visibility.Collapsed;
        }
    }

    private void OnStopUpdateSnooze(object sender, RoutedEventArgs e)
    {
        _working.UpdateSnoozedUntilUtc = null;
        RefreshUpdateSnoozeNote();
    }

    /// <summary>The specific-mode picker only means something with "A specific mode" chosen (v0.3.0).</summary>
    private void OnStartupModeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        RefreshStartupSpecificEnabled();

    private void RefreshStartupSpecificEnabled()
    {
        if (StartupSpecificModeCombo is not null)
            StartupSpecificModeCombo.IsEnabled = StartupModeCombo.SelectedIndex == 2;
    }

    /// <summary>Read the plain controls back into the working settings (OK and Export share this).</summary>
    private void HarvestControls()
    {
        // Enhancement pack: the toolbar-dimming preference.
        _working.DimToolbarWhenReading = DimToolbarCheck.IsChecked == true;
        // Hardening pack: the status announcements and the clipboard lifetime.
        _working.SpeakStatusMessages = SpeakStatusCheck.IsChecked == true;
        _working.ClipboardClearMinutes =
            ClipboardClearCombo.SelectedItem is ClipboardLifetimeOption clipOption ? clipOption.Minutes : 0;
        _working.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        _working.StartMinimizedToTray = StartMinimizedCheck.IsChecked == true;
        _working.CloseToTray = CloseToTrayCheck.IsChecked == true;
        _working.SimpleMode = SimpleModeCheck.IsChecked == true;
        _working.SuspendWhenInTray = SuspendInTrayCheck.IsChecked == true;
        if (SuspendTimeoutCombo.SelectedIndex >= 0 && SuspendTimeoutCombo.SelectedIndex < SuspendTimeoutChoices.Length)
            _working.TraySuspendTimeout = SuspendTimeoutChoices[SuspendTimeoutCombo.SelectedIndex].Value;
        _working.TraySingleClickRestore = TraySingleClickCheck.IsChecked == true;
        _working.FlashTaskbarOnAttention = FlashOnAttentionCheck.IsChecked == true;
        _working.QuietHoursEnabled = QuietHoursCheck.IsChecked == true;
        if (QuietStartCombo.SelectedIndex >= 0)
            _working.QuietHoursStartMinutes = QuietStartCombo.SelectedIndex * 60;
        if (QuietEndCombo.SelectedIndex >= 0)
            _working.QuietHoursEndMinutes = QuietEndCombo.SelectedIndex * 60;
        _working.CheckForUpdates = CheckUpdatesCheck.IsChecked == true;
        // S9: frequency + channel + What's New (the snooze itself is
        // written by its own button / the update window, not harvested).
        if (UpdateFrequencyCombo.SelectedIndex >= 0 && UpdateFrequencyCombo.SelectedIndex < UpdateFrequencyChoices.Length)
            _working.UpdateCheckFrequency = UpdateFrequencyChoices[UpdateFrequencyCombo.SelectedIndex].Value;
        if (UpdateChannelCombo.SelectedIndex >= 0 && UpdateChannelCombo.SelectedIndex < UpdateChannelChoices.Length)
            _working.UpdateChannel = UpdateChannelChoices[UpdateChannelCombo.SelectedIndex].Value;
        _working.ShowWhatsNew = ShowWhatsNewCheck.IsChecked == true;
        // Modes pack (v0.3.0): the startup shape + the specific mode
        // become the one stored string; the favorite pickers become
        // the ordered id list (Core sanitizes on save/load anyway).
        _working.StartupMode = StartupModeCombo.SelectedIndex switch
        {
            1 => StartupModes.Last,
            2 when StartupSpecificModeCombo.SelectedIndex >= 0
                   && StartupSpecificModeCombo.SelectedIndex < _startupSpecificModeIds.Count
                => StartupModes.ForMode(_startupSpecificModeIds[StartupSpecificModeCombo.SelectedIndex]),
            _ => StartupModes.Battle,
        };
        _working.FavoriteModeIds = new[] { FavoriteMode1Combo, FavoriteMode2Combo, FavoriteMode3Combo }
            .Select(combo => combo.SelectedIndex > 0 && combo.SelectedIndex <= _favoriteModeIds.Count
                ? _favoriteModeIds[combo.SelectedIndex - 1]
                : null)
            .Where(id => id is not null)
            .Cast<string>()
            .ToList();
        // S11: links toggle (the hotkey's enabled box is harvested
        // with its editor below; its gesture is write-through in the
        // capture handler, like the shortcut overrides).
        _working.RegisterProtocolLinks = ProtocolLinksCheck.IsChecked == true;
        _working.GlobalHotkeyEnabled = GlobalHotkeyCheck.IsChecked == true;
        _working.AskWhereToSave = AskWhereToSaveCheck.IsChecked == true;
        _working.NotifyWhenDownloadCompletes = NotifyDownloadCompleteCheck.IsChecked == true;
        _working.CollisionPolicy = CollisionPolicyCombo.SelectedIndex == 1
            ? DownloadCollisionPolicy.AskWhereToSave
            : DownloadCollisionPolicy.AutoRename;
        if (HistoryCapCombo.SelectedItem is string capText && int.TryParse(capText, out var cap))
            _working.DownloadHistoryCap = cap;
        _working.DownloadsFolder = string.IsNullOrWhiteSpace(DownloadsFolderText.Text)
            ? null
            : DownloadsFolderText.Text.Trim();
        if (ZoomCombo.SelectedItem is string pct &&
            int.TryParse(pct.TrimEnd('%'), out var value))
        {
            _working.ZoomFactor = value / 100.0;
        }
        // S6: reduce motion + extended zoom (shortcut overrides are
        // write-through in the editor handlers, like the toolbar).
        _working.ExtendedZoomRange = ExtendedZoomCheck.IsChecked == true;
        _working.ReduceMotion = ReduceMotionCombo.SelectedIndex switch
        {
            1 => ReduceMotionSetting.On,
            2 => ReduceMotionSetting.Off,
            _ => ReduceMotionSetting.FollowSystem,
        };
        // S5 appearance (the toolbar layout itself is write-through —
        // see the toolbar editor handlers).
        if (ThemeCombo.SelectedIndex >= 0 && ThemeCombo.SelectedIndex <= (int)Core.ThemeMode.FollowSystem)
            _working.Theme = (Core.ThemeMode)ThemeCombo.SelectedIndex;
        if (LanguageCombo.SelectedIndex >= 0 && LanguageCombo.SelectedIndex < _languageKeys.Count)
            _working.Language = _languageKeys[LanguageCombo.SelectedIndex];
        if (LayoutCombo.SelectedIndex >= 0 && LayoutCombo.SelectedIndex <= (int)Core.ShellLayout.LeftRail)
            _working.ShellLayout = (Core.ShellLayout)LayoutCombo.SelectedIndex;
        if (AccentCombo.SelectedIndex >= 0 && AccentCombo.SelectedIndex < _accentKeys.Count)
            _working.AccentColor = _accentKeys[AccentCombo.SelectedIndex];
        if (TextScaleCombo.SelectedItem is string scaleText &&
            int.TryParse(scaleText.TrimEnd('%'), out var scaleValue))
        {
            _working.ShellFontScale = scaleValue / 100.0;
        }
        // S7: the autofill toggles (#68) and the app lock's tray-hide
        // switch (#64). The lock's on/off comes from its checkbox too,
        // but the credential fields are write-through from the lock
        // dialogs — and the switch only counts with a record present
        // (AppLock.IsLockActive enforces the same rule everywhere).
        _working.PasswordAutosaveEnabled = PasswordAutosaveCheck.IsChecked == true;
        _working.GeneralAutofillEnabled = GeneralAutofillCheck.IsChecked == true;
        // Shared folder (2026-12-01): the toggle + the picked folder
        // text (blank = nothing shared, even with the switch on).
        _working.SharedFolderEnabled = SharedFolderCheck.IsChecked == true;
        _working.SharedFolderPath = string.IsNullOrWhiteSpace(SharedFolderText.Text)
            ? null
            : SharedFolderText.Text.Trim();
        _working.AppLockEnabled = AppLockEnabledCheck.IsChecked == true && AppLock.HasValidRecord(_working);
        _working.AppLockOnTrayHide = AppLockTrayHideCheck.IsChecked == true;
        _working.AppLockIdleMinutes = (AppLockIdleCombo.SelectedItem as IdleLockOption)?.Minutes
                                      ?? IdleLock.NeverMinutes;
        // S5 #48: remember where Settings was left (size + section).
        if (ActualWidth > 0)
            _working.SettingsWindowWidth = ActualWidth;
        if (ActualHeight > 0)
            _working.SettingsWindowHeight = ActualHeight;
        if (_currentSectionId is not null)
            _working.SettingsLastSection = _currentSectionId;
    }

    /// <summary>Enhancement pack: the toolbar-dimming toggle, written straight into the working clone (OK still decides whether it ships).</summary>
    private void OnDimToolbarChanged(object sender, RoutedEventArgs e)
    {
        if (DimToolbarCheck is not null)
            _working.DimToolbarWhenReading = DimToolbarCheck.IsChecked == true;
    }

    /// <summary>One choice in the clipboard-lifetime combo (hardening pack).</summary>
    private sealed record ClipboardLifetimeOption(string Label, int Minutes)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// Fill the clipboard-lifetime combo with "Never" plus the offered
    /// delays, and select the stored one (hardening pack). An unknown
    /// stored value reads as Never — the sanitizer's answer, restated
    /// here so the UI and the model can never disagree.
    /// </summary>
    private void RebuildClipboardLifetimeCombo()
    {
        if (ClipboardClearCombo is null)
            return;
        var options = new List<ClipboardLifetimeOption> { new("Never", 0) };
        options.AddRange(ClipboardLifetime.OfferedMinutes.Select(m =>
            new ClipboardLifetimeOption(m == 1 ? "1 minute" : $"{m} minutes", m)));
        var selectedMinutes = ClipboardLifetime.Sanitize(_working.ClipboardClearMinutes);
        ClipboardClearCombo.ItemsSource = options;
        ClipboardClearCombo.SelectedItem = options.FirstOrDefault(o => o.Minutes == selectedMinutes) ?? options[0];
    }

    /// <summary>Hardening pack: the status-announcement toggle, written into the working clone like every other checkbox here.</summary>
    private void OnSpeakStatusChanged(object sender, RoutedEventArgs e)
    {
        if (SpeakStatusCheck is not null)
            _working.SpeakStatusMessages = SpeakStatusCheck.IsChecked == true;
    }

    /// <summary>Enhancement pack: the pinned-mode row in Behavior — what is pinned, and a one-click way to clear it.</summary>
    private void RefreshPinnedModeRow()
    {
        if (PinnedModeText is null)
            return;
        var mode = PinnedMode.Resolve(_working.PinnedModeId);
        PinnedModeText.Text = mode is null ? "Nothing pinned." : $"Pinned: {mode.Label}";
        UnpinModeButton.Visibility = mode is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnUnpinModeSetting(object sender, RoutedEventArgs e)
    {
        _working.PinnedModeId = null;
        RefreshPinnedModeRow();
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        HarvestControls();
        DialogResult = true;
    }

    // ───────────────────────── S5: search, memory, appearance, reset, wizard ─────────────────────────

    /// <summary>Section registry (S5 #41/#48), built in the constructor: (Core section id, container, header) in layout order.</summary>
    private readonly (string Id, System.Windows.FrameworkElement Container, System.Windows.Controls.TextBlock Header)[] _sections = null!;

    /// <summary>Accent keys parallel to AccentCombo's items (S5 #44).</summary>
    private readonly List<string> _accentKeys = new();
        private readonly List<string> _languageKeys = new();

    /// <summary>The section currently selected in the left navigation (S5 #48).</summary>
    private string? _currentSectionId;

    private void OnSettingsLoaded(object sender, RoutedEventArgs e)
    {
        var remembered = SettingsSearch.Sections.FirstOrDefault(section => section.Id == _working.SettingsLastSection)
                         ?? SettingsSearch.Sections[0];
        SectionNavigation.SelectedItem = remembered;
        UpdateSectionNavigationVisibility(null);
        ShowSection(remembered.Id, scrollToTop: true);
    }

    private void OnSectionNavigationChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (SectionNavigation.SelectedItem is SettingsSectionInfo section)
            ShowSection(section.Id, scrollToTop: true);
        else
            ShowSection(null, scrollToTop: false);
    }

    private void ShowSection(string? sectionId, bool scrollToTop)
    {
        foreach (var (id, container, _) in _sections)
            container.Visibility = id == sectionId ? Visibility.Visible : Visibility.Collapsed;
        _currentSectionId = SettingsSearch.IsKnownSection(sectionId) ? sectionId : null;
        if (_currentSectionId is not null)
            _working.SettingsLastSection = _currentSectionId;
        if (scrollToTop)
            SettingsScroller.ScrollToTop();
    }

    private void UpdateSectionNavigationVisibility(ISet<string>? matchingIds)
    {
        foreach (var section in SettingsSearch.Sections)
        {
            if (SectionNavigation.ItemContainerGenerator.ContainerFromItem(section)
                is System.Windows.Controls.ListBoxItem item)
                item.Visibility = matchingIds is null || matchingIds.Contains(section.Id)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }
    }

    // ── #41 search: section + control filter, highlight, and keyboard navigation ──

    private void OnSearchTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        ApplySearch();

    private void OnSearchPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_searchControlMatches.Count == 0)
            return;
        if (e.Key is System.Windows.Input.Key.Down or System.Windows.Input.Key.Up)
        {
            var direction = e.Key == System.Windows.Input.Key.Down ? 1 : -1;
            _searchControlMatchIndex = (_searchControlMatchIndex + direction + _searchControlMatches.Count)
                                       % _searchControlMatches.Count;
            ShowSearchControl(_searchControlMatchIndex, focus: false);
            UpdateSearchSummary();
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Enter)
        {
            ShowSearchControl(_searchControlMatchIndex, focus: true);
            e.Handled = true;
        }
    }

    private void ShowSearchControl(int index, bool focus)
    {
        var selected = _searchControlMatches[index];
        var sectionId = _searchControlSectionIds[index];
        var navigationItem = SettingsSearch.Sections.FirstOrDefault(section => section.Id == sectionId);
        if (navigationItem is not null)
            SectionNavigation.SelectedItem = navigationItem;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            selected.BringIntoView();
            if (focus)
                selected.Focus();
        }));
    }

    private void ApplySearch()
    {
        var query = SettingsSearchText.Text;
        _searchControlMatches.Clear();
        _searchControlSectionIds.Clear();
        _searchControlMatchIndex = 0;
        if (string.IsNullOrWhiteSpace(query))
        {
            foreach (var (_, _, header) in _sections)
                header.Background = null;
            UpdateSectionNavigationVisibility(null);
            if (SectionNavigation.SelectedItem is not SettingsSectionInfo current)
                SectionNavigation.SelectedItem = SettingsSearch.Sections.FirstOrDefault(section => section.Id == _currentSectionId)
                                                ?? SettingsSearch.Sections.FirstOrDefault(section => section.Id == _working.SettingsLastSection)
                                                ?? SettingsSearch.Sections[0];
            SearchSummary.Text = "";
            return;
        }

        var matchingSections = new HashSet<string>(SettingsSearch.Search(query).Select(section => section.Id));
        foreach (var (id, container, header) in _sections)
        {
            var hits = EnumerateSearchControls(container)
                .Where(control => SearchControlMatches(control, query))
                .ToList();
            _searchControlMatches.AddRange(hits);
            _searchControlSectionIds.AddRange(Enumerable.Repeat(id, hits.Count));
            if (hits.Count > 0)
                matchingSections.Add(id);
            header.Background = matchingSections.Contains(id) ? SearchHighlightBrush() : null;
        }

        UpdateSectionNavigationVisibility(matchingSections);
        string? firstMatchSection = _searchControlSectionIds.FirstOrDefault();
        firstMatchSection ??= _sections.Where(section => matchingSections.Contains(section.Id))
            .Select(section => section.Id).FirstOrDefault();
        if (firstMatchSection is null)
            SectionNavigation.SelectedIndex = -1;
        else
            SectionNavigation.SelectedItem = SettingsSearch.Sections.FirstOrDefault(section => section.Id == firstMatchSection);

        UpdateSearchSummary(matchingSections.Count);
        if (_searchControlMatches.Count > 0)
            Dispatcher.BeginInvoke(new Action(() => _searchControlMatches[0].BringIntoView()));
    }

    private void UpdateSearchSummary(int? matchingSectionCount = null)
    {
        if (_searchControlMatches.Count == 0)
        {
            SearchSummary.Text = matchingSectionCount is > 0
                ? $"{matchingSectionCount} sections match. No individual control matched; clear or refine the search."
                : "No setting matches that search — clear the search box to see everything again.";
            return;
        }
        var selected = _searchControlMatches[_searchControlMatchIndex];
        var label = SearchControlLabel(selected);
        SearchSummary.Text = $"{_searchControlMatches.Count} control{(_searchControlMatches.Count == 1 ? "" : "s")} match — " +
                             $"{_searchControlMatchIndex + 1} of {_searchControlMatches.Count}: {label}. " +
                             "Use Down/Up to browse; Enter to move focus.";
    }

    private static IEnumerable<System.Windows.FrameworkElement> EnumerateSearchControls(System.Windows.DependencyObject root)
    {
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(root).OfType<System.Windows.DependencyObject>())
        {
            if (child is System.Windows.Controls.Control control
                && control.IsEnabled
                && control.Visibility == Visibility.Visible
                && control.Focusable
                && (control is System.Windows.Controls.TextBox
                    or System.Windows.Controls.ComboBox
                    or System.Windows.Controls.Button
                    or System.Windows.Controls.CheckBox
                    or System.Windows.Controls.RadioButton))
                yield return control;
            foreach (var descendant in EnumerateSearchControls(child))
                yield return descendant;
        }
    }

    private static bool SearchControlMatches(System.Windows.FrameworkElement control, string query) =>
        SettingsControlSearch.Matches(query, SearchControlDescription(control) + " " + SearchControlOptions(control));

    private static string SearchControlLabel(System.Windows.FrameworkElement element)
    {
        var automation = System.Windows.Automation.AutomationProperties.GetName(element);
        if (!string.IsNullOrWhiteSpace(automation)) return automation;
        if (element is System.Windows.Controls.ContentControl content && content.Content is string text && !string.IsNullOrWhiteSpace(text))
            return text;
        if (element is System.Windows.Controls.TextBox textBox && !string.IsNullOrWhiteSpace(textBox.Text))
            return textBox.Text.Length > 48 ? textBox.Text[..45] + "…" : textBox.Text;
        if (element.Parent is System.Windows.Controls.Panel panel)
        {
            var index = panel.Children.IndexOf(element);
            for (var i = index - 1; i >= 0 && i >= index - 2; i--)
                if (panel.Children[i] is System.Windows.Controls.TextBlock label && !string.IsNullOrWhiteSpace(label.Text))
                    return label.Text;
        }
        if (!string.IsNullOrWhiteSpace(element.Name)) return HumanizeSearchName(element.Name);
        if (element.ToolTip is string tip) return tip.Length > 48 ? tip[..45] + "…" : tip;
        return element.GetType().Name;
    }

    private static string SearchControlDescription(System.Windows.FrameworkElement element)
    {
        var parts = new List<string>();
        var automation = System.Windows.Automation.AutomationProperties.GetName(element);
        if (!string.IsNullOrWhiteSpace(automation)) parts.Add(automation);
        if (element.ToolTip is string tip) parts.Add(tip);
        if (element is System.Windows.Controls.ContentControl content && content.Content is string text) parts.Add(text);
        if (element is System.Windows.Controls.TextBox textBox) parts.Add(textBox.Text);
        if (!string.IsNullOrWhiteSpace(element.Name)) parts.Add(HumanizeSearchName(element.Name));
        if (element.Parent is System.Windows.Controls.Panel panel)
        {
            var index = panel.Children.IndexOf(element);
            for (var i = index - 1; i >= 0 && i >= index - 2; i--)
                if (panel.Children[i] is System.Windows.Controls.TextBlock label && !string.IsNullOrWhiteSpace(label.Text))
                    parts.Add(label.Text);
        }
        return string.Join(" ", parts);
    }

    private static string SearchControlOptions(System.Windows.FrameworkElement element)
    {
        if (element is not System.Windows.Controls.ComboBox combo)
            return "";
        return string.Join(" ", combo.Items.Cast<object>().Select(item => item switch
        {
            string text => text,
            System.Windows.Controls.ContentControl content when content.Content is string text => text,
            _ => "",
        }));
    }

    private static string HumanizeSearchName(string name)
    {
        var result = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1])) result.Append(' ');
            result.Append(name[i]);
        }
        return result.ToString();
    }

    /// <summary>A translucent wash of the current accent behind a matched section's header.</summary>
    private static System.Windows.Media.Brush SearchHighlightBrush()
    {
        if (System.Windows.Application.Current?.Resources["AccentBrush"] is System.Windows.Media.SolidColorBrush accent)
        {
            var color = accent.Color;
            color.A = 0x40;
            return new System.Windows.Media.SolidColorBrush(color);
        }
        return System.Windows.Media.Brushes.Transparent;
    }

    // ── #45 toolbar editor: write-through into the working settings ──

    private void RebuildToolbarEditor()
    {
        ToolbarList.Items.Clear();
        foreach (var id in _working.ToolbarOrder)
        {
            var item = ToolbarLayout.Find(id);
            if (item is null)
                continue;
            var check = new System.Windows.Controls.CheckBox
            {
                Content = item.DisplayName,
                IsChecked = !_working.ToolbarHidden.Contains(id),
                IsEnabled = item.CanHide,
                Tag = id,
            };
            check.Click += OnToolbarItemToggle;
            ToolbarList.Items.Add(new System.Windows.Controls.ListBoxItem { Content = check, Tag = id });
        }
    }

    private void OnToolbarItemToggle(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.CheckBox check || check.Tag is not string id)
            return;
        if (check.IsChecked == true)
            _working.ToolbarHidden.Remove(id);
        else if (ToolbarLayout.Find(id)?.CanHide == true && !_working.ToolbarHidden.Contains(id))
            _working.ToolbarHidden.Add(id);
    }

    private void OnToolbarMoveUp(object sender, RoutedEventArgs e) => MoveToolbarSelection(-1);

    private void OnToolbarMoveDown(object sender, RoutedEventArgs e) => MoveToolbarSelection(+1);

    private void MoveToolbarSelection(int delta)
    {
        var index = ToolbarList.SelectedIndex;
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _working.ToolbarOrder.Count)
            return;
        (_working.ToolbarOrder[index], _working.ToolbarOrder[target]) =
            (_working.ToolbarOrder[target], _working.ToolbarOrder[index]);
        RebuildToolbarEditor();
        ToolbarList.SelectedIndex = target;
    }

    private void OnToolbarReset(object sender, RoutedEventArgs e)
    {
        _working.ToolbarOrder = ToolbarLayout.DefaultOrder();
        _working.ToolbarHidden = new List<string>();
        RebuildToolbarEditor();
    }

    // ── #50 re-run the setup wizard against the working clone ──

    private void OnRunSetupWizard(object sender, RoutedEventArgs e)
    {
        HarvestControls();
        var wizard = new SetupWizardWindow(_working, markCompletedOnSkip: false) { Owner = this };
        if (FocusReturn.ShowDialog(wizard) == true)
            LoadControls(); // the wizard's four choices refresh this window
    }

    // ── #42 reset all settings (backup first, always) ──

    private void OnResetSettings(object sender, RoutedEventArgs e)
    {
        HarvestControls();
        var backupName = SettingsReset.BackupFileName(DateTimeOffset.Now);
        var backupPath = Path.Combine(AppPaths.RootDir, backupName);
        var invoker = FocusReturn.Capture();
        var confirm = System.Windows.MessageBox.Show(this,
            "Reset all settings to their defaults?\n\n" +
            $"First, your current settings are saved to a backup file:\n{backupPath}\n\n" +
            "Preferences (startup, theme, downloads, tray, zoom…) return to defaults, and the setup wizard " +
            "will offer itself again next launch. Your profiles, sign-ins, last pages, and downloaded files " +
            "are NOT touched — and you can Import the backup at any time to undo this.",
            "Reset all settings", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
        {
            FocusReturn.Restore(invoker);
            return;
        }
        FocusReturn.Restore(invoker);
        try
        {
            Directory.CreateDirectory(AppPaths.RootDir);
            File.WriteAllText(backupPath, SettingsStore.Export(_working));
        }
        catch (Exception ex)
        {
            // No backup, no reset — forgiving means never destructive.
            ResetNote.Text = Strings.Format("Couldn_t_write_the_backup_file", ex.Message);
            _log.Warn($"Settings reset aborted — backup failed: {ex.Message}");
            return;
        }
        SettingsReset.ApplyDefaults(_working);
        LoadControls();
        ResetNote.Text = Strings.Format("Settings_reset_to_defaults_Backup_saved", backupName);
        _log.Info("Settings reset to defaults from Settings window (backup written first)");
    }

    // ── #72 guided reset ──

    private void OnOpenResetWizard(object sender, RoutedEventArgs e)
    {
        HarvestControls();
        var wizard = new ResetWizardWindow(_working, _privacy, _log) { Owner = this };
        ThemeManager.ApplyTitleBar(wizard);
        FocusReturn.ShowDialog(wizard);
        if (wizard.SettingsWereReset)
            LoadControls();
        // Site data may have been cleared from the wizard — refresh
        // the live rows either way.
        _ = RefreshSiteDataAsync();
    }

    // ── #79 rotating backups ──

    /// <summary>Rebuild the backup list: one row per kept backup (newest first), each with its own Restore.</summary>
    private void RefreshBackupRows()
    {
        BackupRows.Children.Clear();
        var catalog = BackupRotation.Catalog(BackupService.ExistingNames());
        if (catalog.Count == 0)
        {
            BackupRows.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = Strings.Get("No_backups_yet_the_first_automatic"),
                Style = (Style)FindResource("Note"),
            });
            return;
        }
        foreach (var backup in catalog)
        {
            var label = new System.Windows.Controls.TextBlock
            {
                Text = Strings.Format("arg0_arg1", (backup.Kind == "settings" ? "Settings" : "Downloads history"), backup.Stamp.LocalDateTime),
                Width = 300,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var restore = new System.Windows.Controls.Button
            {
                Content = Strings.Get("Restore"),
                Width = 76,
                Margin = new Thickness(4, 0, 0, 0),
                Tag = backup,
                ToolTip = backup.Kind == "settings"
                    ? "Replace the settings in this window with this backup (OK still applies them)"
                    : "Replace the downloads history file with this backup",
            };
            restore.Click += OnRestoreBackup;
            System.Windows.Automation.AutomationProperties.SetName(restore, $"{Strings.Get("Restore")}: {label.Text}");
            var line = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 2),
            };
            line.Children.Add(label);
            line.Children.Add(restore);
            BackupRows.Children.Add(line);
        }
    }

    private void OnBackupNow(object sender, RoutedEventArgs e)
    {
        HarvestControls();
        if (BackupService.CreateBackup(_log, automatic: false) is { } written)
        {
            BackupNote.Text = Strings.Format("Backed_up_arg0_kept_in_the", string.Join(", ", written));
            RefreshBackupRows();
        }
        else
        {
            BackupNote.Text = Strings.Get("The_backup_couldn_t_be_written");
        }
    }

    private void OnRestoreBackup(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: BackupFileInfo backup })
            return;
        var path = Path.Combine(AppPaths.BackupsDir, backup.FileName);
        var invoker = FocusReturn.Capture();
        if (backup.Kind == "settings")
        {
            string json;
            try { json = File.ReadAllText(path); }
            catch (Exception ex)
            {
                BackupNote.Text = Strings.Format("That_backup_couldn_t_be_read", ex.Message);
                return;
            }
            if (!SettingsStore.TryImport(json, out var imported, out var error) || imported is null)
            {
                BackupNote.Text = Strings.Format("That_backup_isn_t_a_settings", error);
                return;
            }

            HarvestControls();
            var preview = SettingsRestorePreview.Compare(_working, imported);
            var profileNames = preview.ProfileNames.Count == 0
                ? "(none)"
                : string.Join(", ", preview.ProfileNames);
            var confirm = System.Windows.MessageBox.Show(this,
                $"Restore settings from the {backup.Stamp.LocalDateTime:yyyy-MM-dd HH:mm} backup?\n\n" +
                preview.Summary + "\n\n" +
                $"Profiles in this backup: {profileNames}.\n\n" +
                "This only replaces the settings in this window. Choose OK here to apply them, or Cancel to discard. " +
                "Sign-ins, cookies and profile data folders are not part of a settings backup.",
                "Preview settings restore", MessageBoxButton.YesNo, MessageBoxImage.Question);
            FocusReturn.Restore(invoker);
            if (confirm != MessageBoxResult.Yes)
                return;
            CopySettingsInto(imported, _working);
            LoadControls();
            BackupNote.Text = Strings.Format("Settings_restored_from_the_arg0_backup", backup.Stamp.LocalDateTime);
            _log.Info($"Settings restored from rotating backup {backup.FileName}");
            return;
        }
        var confirmDownloads = System.Windows.MessageBox.Show(this,
            $"Restore the downloads history from the {backup.Stamp.LocalDateTime:yyyy-MM-dd HH:mm} backup?\n\n" +
            "The current history file is replaced. The Downloads window shows the restored history next time it opens.",
            "Restore downloads history", MessageBoxButton.YesNo, MessageBoxImage.Question);
        FocusReturn.Restore(invoker);
        if (confirmDownloads != MessageBoxResult.Yes)
            return;
        try
        {
            Directory.CreateDirectory(AppPaths.RootDir);
            File.Copy(path, AppPaths.DownloadsHistoryPath, overwrite: true);
            BackupNote.Text = Strings.Format("Downloads_history_restored_from_the_arg0", backup.Stamp.LocalDateTime);
            _log.Info($"Downloads history restored from rotating backup {backup.FileName}");
        }
        catch (Exception ex)
        {
            BackupNote.Text = Strings.Format("The_history_couldn_t_be_restored", ex.Message);
        }
    }

    // ───────────────────────── settings export / import (v0.4.0) ─────────────────────────

    private void OnExportSettings(object sender, RoutedEventArgs e)
    {
        HarvestControls();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "arenadesktop-settings.json",
            Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
            Title = Strings.Get("Export_ArenaDesktop_settings"),
        };
        var invoker = FocusReturn.Capture();
        var chosen = dialog.ShowDialog(this) == true;
        FocusReturn.Restore(invoker);
        if (!chosen)
            return;
        // S7 #65: offer the encrypted form first (it's the safer
        // default for a file that may leave this PC). The unencrypted
        // warning is stated before the file is written, not after.
        invoker = FocusReturn.Capture();
        var encrypt = System.Windows.MessageBox.Show(this,
            "Encrypt this export with a password?\n\n" +
            "Yes — the file can only be opened with the password (you'll choose it next). Recommended if the file will leave this PC.\n" +
            "No — a plain settings file. Anyone who can read it can read your profile names and start pages" +
            (AppLock.HasValidRecord(_working) ? ", and it includes your app-lock password hash (never the password itself)" : "") + ".",
            "Export settings", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        FocusReturn.Restore(invoker);
        if (encrypt == MessageBoxResult.Cancel)
            return;
        string contents;
        if (encrypt == MessageBoxResult.Yes)
        {
            var prompt = new PasswordPromptWindow(
                "Choose a password for this encrypted export. You'll need it to import the file — it can't be recovered.",
                confirm: true) { Owner = this };
            if (FocusReturn.ShowDialog(prompt) != true)
                return;
            contents = EncryptedExport.Encrypt(SettingsStore.Export(_working), prompt.Password);
        }
        else
        {
            contents = SettingsStore.Export(_working);
        }
        try
        {
            File.WriteAllText(dialog.FileName, contents);
            ImportNote.Text = encrypt == MessageBoxResult.Yes
                ? $"Encrypted settings exported to {dialog.FileName}."
                : $"Settings exported to {dialog.FileName} — unencrypted: profile names and start pages in it are readable by anyone who opens the file.";
            _log.Info(encrypt == MessageBoxResult.Yes
                ? "Settings exported (encrypted) from Settings window"
                : "Settings exported from Settings window");
        }
        catch (Exception ex)
        {
            _log.Warn($"Settings export failed: {ex.Message}");
            ImportNote.Text = Strings.Format("Couldn_t_write_that_file_arg0", ex.Message);
        }
    }

    private void OnImportSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
            Title = Strings.Get("Import_ArenaDesktop_settings"),
        };
        var invoker = FocusReturn.Capture();
        var chosen = dialog.ShowDialog(this) == true;
        FocusReturn.Restore(invoker);
        if (!chosen)
            return;
        string json;
        try
        {
            json = File.ReadAllText(dialog.FileName);
        }
        catch (Exception ex)
        {
            ImportNote.Text = Strings.Format("Couldn_t_read_that_file_arg0", ex.Message);
            return;
        }
        // S7 #65: an encrypted export is detected by its envelope and
        // asks for its password; wrong password and damaged file are
        // different messages, from Core's format code.
        if (EncryptedExport.IsEncrypted(json))
        {
            var prompt = new PasswordPromptWindow(
                "This settings export is encrypted. Type its password to import it:",
                confirm: false) { Owner = this };
            if (FocusReturn.ShowDialog(prompt) != true)
                return;
            if (!EncryptedExport.TryDecrypt(json, prompt.Password, out var plain, out _, out var decryptMessage)
                || plain is null)
            {
                ImportNote.Text = decryptMessage ?? "That file couldn't be decrypted.";
                return;
            }
            json = plain;
        }
        if (!SettingsStore.TryImport(json, out var imported, out var error) || imported is null)
        {
            ImportNote.Text = error ?? "That file couldn't be imported.";
            return;
        }
        CopySettingsInto(imported, _working);
        LoadControls();
        ImportNote.Text = Strings.Get("Settings_imported_choose_OK_to_apply");
        _log.Info("Settings imported from Settings window");
    }

    /// <summary>Overwrite every field of <paramref name="target"/> with <paramref name="source"/>'s (the window keeps editing the same clone).</summary>
    private static void CopySettingsInto(AppSettings source, AppSettings target)
    {
        target.SchemaVersion = source.SchemaVersion;
        target.WindowLeft = source.WindowLeft;
        target.WindowTop = source.WindowTop;
        target.WindowWidth = source.WindowWidth;
        target.WindowHeight = source.WindowHeight;
        target.WindowMaximized = source.WindowMaximized;
        target.ZoomFactor = source.ZoomFactor;
        target.CloseToTray = source.CloseToTray;
        target.SimpleMode = source.SimpleMode;
        target.StartWithWindows = source.StartWithWindows;
        target.DownloadsFolder = source.DownloadsFolder;
        target.AskWhereToSave = source.AskWhereToSave;
        target.NotifyWhenDownloadCompletes = source.NotifyWhenDownloadCompletes;
        target.DownloadHistoryCap = source.DownloadHistoryCap;
        target.CollisionPolicy = source.CollisionPolicy;
        target.AlwaysOnTop = source.AlwaysOnTop;
        target.WindowPlacementByProfile = source.WindowPlacementByProfile;
        target.CheckForUpdates = source.CheckForUpdates;
        target.SuspendWhenInTray = source.SuspendWhenInTray;
        target.StartMinimizedToTray = source.StartMinimizedToTray;
        target.TraySuspendTimeout = source.TraySuspendTimeout;
        target.TraySingleClickRestore = source.TraySingleClickRestore;
        target.FlashTaskbarOnAttention = source.FlashTaskbarOnAttention;
        target.QuietHoursEnabled = source.QuietHoursEnabled;
        target.QuietHoursStartMinutes = source.QuietHoursStartMinutes;
        target.QuietHoursEndMinutes = source.QuietHoursEndMinutes;
        target.Profiles = source.Profiles;
        target.ActiveProfileId = source.ActiveProfileId;
        target.PendingProfileFolderDeletions = source.PendingProfileFolderDeletions;
        target.LastUrl = source.LastUrl;
        target.LastUrlByProfile = source.LastUrlByProfile;
        // S5 fields (appearance, Settings-window memory, first-run flag).
        target.Theme = source.Theme;
        target.AccentColor = source.AccentColor;
        target.ShellFontScale = source.ShellFontScale;
        target.ToolbarOrder = source.ToolbarOrder;
        target.ToolbarHidden = source.ToolbarHidden;
        target.SettingsLastSection = source.SettingsLastSection;
        target.SettingsWindowWidth = source.SettingsWindowWidth;
        target.SettingsWindowHeight = source.SettingsWindowHeight;
        target.FirstRunCompleted = source.FirstRunCompleted;
        // S6 fields (shortcut remaps, reduce motion, extended zoom).
        target.ShortcutOverrides = source.ShortcutOverrides;
        target.ReduceMotion = source.ReduceMotion;
        target.ExtendedZoomRange = source.ExtendedZoomRange;
        // S7 fields (autofill toggles #68, app lock #64 — the record
        // travels with exports/imports like everything else; a plain
        // export exposes the salted hash, never a password, and the
        // fail-open sanitize means a bad record can never lock
        // anyone out).
        target.PasswordAutosaveEnabled = source.PasswordAutosaveEnabled;
        target.GeneralAutofillEnabled = source.GeneralAutofillEnabled;
        target.AppLockEnabled = source.AppLockEnabled;
        target.AppLockSalt = source.AppLockSalt;
        target.AppLockHash = source.AppLockHash;
        target.AppLockIterations = source.AppLockIterations;
        target.AppLockOnTrayHide = source.AppLockOnTrayHide;
        // S9 fields (update channel/frequency/snooze, What's New
        // seen-state + opt-out, kept/previous installer records) —
        // state records travel with exports too: importing settings
        // onto the same PC keeps the rollback offer intact.
        target.UpdateChannel = source.UpdateChannel;
        target.UpdateCheckFrequency = source.UpdateCheckFrequency;
        target.LastUpdateCheckUtc = source.LastUpdateCheckUtc;
        target.UpdateSnoozedUntilUtc = source.UpdateSnoozedUntilUtc;
        target.LastSeenVersion = source.LastSeenVersion;
        target.ShowWhatsNew = source.ShowWhatsNew;
        target.KeptInstaller = source.KeptInstaller;
        target.PreviousInstaller = source.PreviousInstaller;
        // S11 fields (the global hotkey + the links toggle).
        target.GlobalHotkeyEnabled = source.GlobalHotkeyEnabled;
        target.GlobalHotkeyGesture = source.GlobalHotkeyGesture;
        target.RegisterProtocolLinks = source.RegisterProtocolLinks;
    }

    // Phase 4: ClearDataPlan's texts live in Core's catalog — display them localized.
    private static string ClearKey(ClearDataChoice choice) => choice switch
    {
        ClearDataChoice.Cookies => "cookies",
        ClearDataChoice.Cache => "cache",
        _ => "all",
    };

    private static string LocalizedClearTitle(ClearDataChoice choice) =>
        Strings.Core($"cleardata.{ClearKey(choice)}.title");

    private static string LocalizedClearDescribe(ClearDataChoice choice) =>
        Strings.Core($"cleardata.{ClearKey(choice)}.describe");

    private string LocalizedClearScope(ClearDataScope scope) => scope == ClearDataScope.AllProfiles
        ? Strings.CoreFormat("cleardata.scope.all", _working.Profiles.Count)
        : Strings.CoreFormat("cleardata.scope.one", ActiveProfileName);

    // Phase 4: the data-cap label — sizes are units, only "Off" is a word.
    private static string CapLabel(long bytes) =>
        bytes <= 0 ? Strings.Core("datacap.off") : ProfileDataCaps.Label(bytes);
}

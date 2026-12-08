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
/// SettingsWindow, profiles half (v0.3.0), split out of
/// SettingsWindow.xaml.cs: the profile picker and per-profile
/// controls (start page, color, zoom, downloads folder, shared
/// folder), profile create / remove / switch, and per-profile
/// settings export / import. Pure move from
/// SettingsWindow.xaml.cs — no logic changed.
/// </summary>
public partial class SettingsWindow
{
    // ───────────────────────── profiles (v0.3.0) ─────────────────────────

    private AccountProfile? SelectedProfile =>
        ProfileCombo.SelectedItem is AccountProfile p ? p : null;

    private void RefreshProfileCombo(string selectId)
    {
        ProfileCombo.ItemsSource = null;
        ProfileCombo.ItemsSource = _working.Profiles;
        // No DisplayMemberPath here: ProfileCombo has an ItemTemplate in XAML
        // (color dot + Name), and WPF throws InvalidOperationException when both are set.
        ProfileCombo.SelectedItem = _working.Profiles.FirstOrDefault(p => p.Id == selectId)
                                    ?? _working.Profiles.FirstOrDefault();
        RefreshCopyFromCombo();
        UpdateProfileButtons();
    }

    /// <summary>Rebuild the "copy settings from" choices (S3 #29), keeping the current pick by profile id.</summary>
    private void RefreshCopyFromCombo()
    {
        _copyFromIds.Clear();
        _copyFromIds.Add(null);
        var items = new List<string> { Strings.Get("Don_t_copy_settings") };
        foreach (var p in _working.Profiles)
        {
            _copyFromIds.Add(p.Id);
            items.Add(p.Name);
        }
        CopyFromCombo.ItemsSource = items;
        var keep = _copyFromId is null ? 0 : _copyFromIds.IndexOf(_copyFromId);
        CopyFromCombo.SelectedIndex = keep >= 0 ? keep : 0;
    }

    private void OnCopyFromChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var idx = CopyFromCombo.SelectedIndex;
        _copyFromId = idx >= 0 && idx < _copyFromIds.Count ? _copyFromIds[idx] : null;
    }

    private void UpdateProfileButtons()
    {
        var selected = SelectedProfile;
        SwitchProfileButton.IsEnabled = selected is not null && selected.Id != _working.ActiveProfileId;
        RemoveProfileButton.IsEnabled = selected is not null
                                         && selected.Id != _working.ActiveProfileId
                                         && _working.Profiles.Count > 1;
        CreateShortcutButton.IsEnabled = selected is not null;
        ExportProfileSettingsButton.IsEnabled = selected is not null;
        ImportProfileSettingsButton.IsEnabled = selected is not null;
        OpenProfileDataFolderButton.IsEnabled = selected is not null;
        // S5 #47: the 3-way start-page choice (replaces the old
        // StartAtHome checkbox; EnsureValid keeps the bool in sync).
        _syncingStartPage = true;
        ProfileStartLastRadio.IsChecked = selected?.StartPage == StartPageMode.LastPage;
        ProfileStartHomeRadio.IsChecked = selected?.StartPage == StartPageMode.Home;
        ProfileStartCustomRadio.IsChecked = selected?.StartPage == StartPageMode.Custom;
        ProfileCustomUrlText.Text = selected?.CustomStartUrl ?? "";
        _syncingStartPage = false;
        ProfileStartLastRadio.IsEnabled = selected is not null;
        ProfileStartHomeRadio.IsEnabled = selected is not null;
        ProfileStartCustomRadio.IsEnabled = selected is not null;
        UpdateStartPageControls();
        // S2 #20: the selected profile's downloads-folder override.
        ProfileDownloadsFolderText.Text = selected?.DownloadsFolder ?? "";
        BrowseProfileFolderButton.IsEnabled = selected is not null;
        ClearProfileFolderButton.IsEnabled = selected is not null && !string.IsNullOrWhiteSpace(selected.DownloadsFolder);
        // S3 #24/#26/#27: name, color, per-profile zoom, data facts.
        _syncingProfileControls = true;
        ProfileNameText.Text = selected?.Name ?? "";
        ProfileNameText.IsEnabled = selected is not null;
        var colorIndex = selected?.DisplayColor is { } color ? _colorKeys.IndexOf(color) : 0;
        ProfileColorCombo.SelectedIndex = colorIndex >= 0 ? colorIndex : 0;
        ProfileColorCombo.IsEnabled = selected is not null;
        ProfileZoomCheck.IsChecked = selected?.ZoomFactor is not null;
        ProfileZoomCheck.IsEnabled = selected is not null;
        var zoomShown = selected?.ZoomFactor ?? _working.ZoomFactor;
        ProfileZoomCombo.SelectedItem = ZoomMath.FormatPercent(zoomShown);
        ProfileZoomCombo.IsEnabled = selected is not null && selected.ZoomFactor is not null;
        // S8 #75: the data cap rides the same sync guard.
        ProfileDataCapCombo.SelectedItem = ProfileDataCaps.Label(selected?.DataCapBytes ?? 0);
        ProfileDataCapCombo.IsEnabled = selected is not null;
        _syncingProfileControls = false;
        ProfileDataText.Text = selected is null
            ? ""
            : ProfileDataInfo.Describe(AppPaths.ProfileDir(selected.Id), selected);
        ProfileCapNote.Text = selected is null ? "" : DescribeCap(selected);
    }

    /// <summary>The #75 cap line for the selected profile: the cap, the promise, and the last cleanup (never silent).</summary>
    private static string DescribeCap(AccountProfile profile)
    {
        var cleaned = profile.LastCacheCleanupUtc is { } utc
            ? Strings.Format("Last_cleanup_arg0_freed_arg1", utc.LocalDateTime.ToString("MMM d, HH:mm"), DownloadText.FormatBytes(profile.LastCacheCleanupFreedBytes))
            : "";
        return profile.DataCapBytes <= 0
            ? Strings.Get("No_size_cap_this_profile_s") + cleaned
            : Strings.Format("When_this_profile_s_data_folder", CapLabel(profile.DataCapBytes)) + cleaned;
    }

    private void OnProfileDataCapChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingProfileControls)
            return;
        var selected = SelectedProfile;
        var index = ProfileDataCapCombo.SelectedIndex;
        if (selected is null || index < 0 || index >= ProfileDataCaps.Allowed.Count)
            return;
        selected.DataCapBytes = ProfileDataCaps.Allowed[index];
        ProfileCapNote.Text = DescribeCap(selected);
        _log.Info($"Profile {selected.Id} data cap set to {ProfileDataCaps.Label(selected.DataCapBytes)}");
    }

    private void OnBrowseProfileDownloadsFolder(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } selected)
            return;
        var dialog = new OpenFolderDialog
        {
            Title = Strings.Format("Choose_where_profile_arg0_saves_downloads", selected.Name),
            InitialDirectory = Directory.Exists(ProfileDownloadsFolderText.Text)
                ? ProfileDownloadsFolderText.Text
                : AppPaths.DownloadsHint,
        };
        var invoker = FocusReturn.Capture();
        var chosen = dialog.ShowDialog(this) == true;
        FocusReturn.Restore(invoker);
        if (chosen)
        {
            selected.DownloadsFolder = dialog.FolderName;
            ProfileDownloadsFolderText.Text = dialog.FolderName;
            ClearProfileFolderButton.IsEnabled = true;
        }
    }

    private void OnClearProfileDownloadsFolder(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } selected)
            return;
        selected.DownloadsFolder = null;
        ProfileDownloadsFolderText.Text = "";
        ClearProfileFolderButton.IsEnabled = false;
    }

    // ── Shared folder (2026-12-01): pick / clear the one folder the
    // bridge may expose. The text box is read-only; the value is
    // harvested with the other Privacy controls on OK. ──
    private void OnBrowseSharedFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Strings.Get("Choose_the_folder_Arena_may_read"),
            InitialDirectory = Directory.Exists(SharedFolderText.Text)
                ? SharedFolderText.Text
                : AppPaths.DownloadsHint,
        };
        var invoker = FocusReturn.Capture();
        var chosen = dialog.ShowDialog(this) == true;
        FocusReturn.Restore(invoker);
        if (chosen)
            SharedFolderText.Text = dialog.FolderName;
    }

    private void OnClearSharedFolder(object sender, RoutedEventArgs e) =>
        SharedFolderText.Text = "";

    // ── S5 #47: start-page write-through, like the other per-profile controls ──
    private bool _syncingStartPage;

    private void OnProfileStartModeChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingStartPage)
            return;
        if (SelectedProfile is not { } selected)
            return;
        selected.StartPage = ProfileStartCustomRadio.IsChecked == true
            ? StartPageMode.Custom
            : ProfileStartHomeRadio.IsChecked == true
                ? StartPageMode.Home
                : StartPageMode.LastPage;
        selected.StartAtHome = selected.StartPage == StartPageMode.Home;
        UpdateStartPageControls();
    }

    private void OnProfileCustomUrlLostFocus(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } selected)
            return;
        var text = ProfileCustomUrlText.Text.Trim();
        selected.CustomStartUrl = text.Length == 0 ? null : text;
        UpdateStartPageControls();
    }

    /// <summary>The custom-URL box is editable only in Custom mode, and its note always says plainly whether the address will be used or will fall back to Home.</summary>
    private void UpdateStartPageControls()
    {
        var selected = SelectedProfile;
        ProfileCustomUrlText.IsEnabled = selected is not null && selected.StartPage == StartPageMode.Custom;
        ProfileCustomUrlNote.Text = selected is null || selected.StartPage != StartPageMode.Custom
            ? ""
            : StartPagePolicy.IsValidCustomUrl(selected.CustomStartUrl)
                ? Strings.Get("This_profile_will_start_at_that")
                : "That address can't be used — it must be an https:// arena.ai page. Until it is fixed, this profile starts at the Arena home page instead.";
    }

    // ── S3: color palette keys parallel to ProfileColorCombo items ──
    private readonly List<string?> _colorKeys = new();

    private readonly List<string?> _copyFromIds = new();

    private string? _copyFromId;

    private bool _syncingProfileControls;

    /// <summary>Rename (S3 #24): write-through on focus loss, like the other per-profile controls.</summary>
    private void OnProfileNameLostFocus(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } selected)
            return;
        var name = ProfileNameText.Text.Trim();
        if (name.Length == 0)
        {
            ProfileNameText.Text = selected.Name; // a profile always has a name
            return;
        }
        if (name.Length > 40)
            name = name[..40];
        if (name != selected.Name)
        {
            selected.Name = name;
            RefreshProfileCombo(selected.Id); // refresh the list label
        }
    }

    private void OnProfileColorChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingProfileControls)
            return;
        if (SelectedProfile is { } selected)
        {
            var idx = ProfileColorCombo.SelectedIndex;
            selected.DisplayColor = idx >= 0 && idx < _colorKeys.Count ? _colorKeys[idx] : null;
            RefreshProfileCombo(selected.Id); // refresh the dot in the list
        }
    }

    private void OnProfileZoomChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingProfileControls)
            return;
        if (SelectedProfile is not { } selected)
            return;
        if (ProfileZoomCheck.IsChecked == true)
        {
            selected.ZoomFactor = ProfileZoomCombo.SelectedItem is string pct
                                  && int.TryParse(pct.TrimEnd('%'), out var value)
                ? value / 100.0
                : _working.ZoomFactor;
        }
        else
        {
            selected.ZoomFactor = null;
        }
        UpdateProfileButtons();
    }

    private void OnProfileZoomComboChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingProfileControls)
            return;
        if (SelectedProfile is { } selected && selected.ZoomFactor is not null
            && ProfileZoomCombo.SelectedItem is string pct
            && int.TryParse(pct.TrimEnd('%'), out var value))
        {
            selected.ZoomFactor = value / 100.0;
        }
    }

    /// <summary>Per-profile desktop shortcut (S3 #23).</summary>
    private void OnCreateProfileShortcut(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } selected)
            return;
        var error = ProfileShortcut.CreateOnDesktop(selected, _log);
        ProfileNote.Text = error ?? Strings.Format("Desktop_shortcut_created_arg0", Profiles.ShortcutFileName(selected));
    }

    private void OnProfileSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        UpdateProfileButtons();

    private void OnExportProfileSettings(object sender, RoutedEventArgs e)
    {
        HarvestControls();
        if (SelectedProfile is not { } selected)
            return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"arenadesktop-profile-{selected.Id}.json",
            Filter = "Profile settings (*.json)|*.json|All files (*.*)|*.*",
            Title = Strings.Get("Export_profile_settings_2"),
        };
        var invoker = FocusReturn.Capture();
        var chosen = dialog.ShowDialog(this) == true;
        FocusReturn.Restore(invoker);
        if (!chosen)
            return;
        invoker = FocusReturn.Capture();
        var encrypt = System.Windows.MessageBox.Show(this,
            "Encrypt this profile export with a password?\n\n" +
            "Yes — encrypted; you'll choose a password next.\n" +
            "No — plain JSON, readable by anyone who opens it. It contains the profile name, custom start page and local folder choices, but not sign-in cookies or site data.",
            "Export profile settings", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        FocusReturn.Restore(invoker);
        if (encrypt == MessageBoxResult.Cancel)
            return;
        string contents = ProfileSettingsTransfer.Export(selected);
        if (encrypt == MessageBoxResult.Yes)
        {
            var prompt = new PasswordPromptWindow(
                "Choose a password for this encrypted profile export. You'll need it to restore the file; it can't be recovered.",
                confirm: true) { Owner = this };
            if (FocusReturn.ShowDialog(prompt) != true)
                return;
            contents = EncryptedExport.Encrypt(contents, prompt.Password);
        }
        try
        {
            File.WriteAllText(dialog.FileName, contents);
            ProfileNote.Text = encrypt == MessageBoxResult.Yes
                ? $"Encrypted profile preferences exported to {dialog.FileName}. Sign-in cookies and site data are not included."
                : $"Profile preferences exported to {dialog.FileName} as plain JSON. It contains the profile name, custom start page and local folder choices, but no sign-in cookies or site data.";
            _log.Info(encrypt == MessageBoxResult.Yes
                ? "Profile settings exported (encrypted) from Settings window"
                : "Profile settings exported (plain) from Settings window");
        }
        catch (Exception ex)
        {
            ProfileNote.Text = $"Couldn't export profile settings ({ex.Message}).";
            _log.Warn($"Profile settings export failed: {ex.Message}");
        }
    }

    private void OnOpenProfileDataFolder(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } selected)
            return;
        var path = AppPaths.ProfileDir(selected.Id);
        var invoker = FocusReturn.Capture();
        var confirm = System.Windows.MessageBox.Show(this,
            $"Open this profile's WebView2 site-data folder?\n\n{path}\n\n" +
            "It contains sign-in cookies and private site data. Do not copy or replace its files while ArenaDesktop is running. " +
            "Exit ArenaDesktop fully before backing it up or restoring it. A copy usually works only for the same Windows user on the same PC.",
            "Profile site data", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        FocusReturn.Restore(invoker);
        if (confirm != MessageBoxResult.OK)
            return;
        try
        {
            Directory.CreateDirectory(path);
            var start = new ProcessStartInfo { FileName = "explorer.exe", UseShellExecute = true };
            start.ArgumentList.Add(path);
            Process.Start(start);
            ProfileNote.Text = $"Opened {path}. Exit ArenaDesktop before copying or restoring files in this folder.";
        }
        catch (Exception ex)
        {
            ProfileNote.Text = $"Couldn't open the profile data folder ({ex.Message}).";
        }
    }

    private void OnImportProfileSettings(object sender, RoutedEventArgs e)
    {
        HarvestControls();
        if (SelectedProfile is not { } selected)
            return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Profile settings (*.json)|*.json|All files (*.*)|*.*",
            Title = Strings.Get("Restore_profile_settings_2"),
        };
        var invoker = FocusReturn.Capture();
        var chosen = dialog.ShowDialog(this) == true;
        FocusReturn.Restore(invoker);
        if (!chosen)
            return;
        string json;
        try { json = File.ReadAllText(dialog.FileName); }
        catch (Exception ex)
        {
            ProfileNote.Text = $"Couldn't read profile settings ({ex.Message}).";
            return;
        }
        if (EncryptedExport.IsEncrypted(json))
        {
            var prompt = new PasswordPromptWindow(
                "This profile settings export is encrypted. Type its password to restore it:",
                confirm: false) { Owner = this };
            if (FocusReturn.ShowDialog(prompt) != true)
                return;
            if (!EncryptedExport.TryDecrypt(json, prompt.Password, out var plain, out _, out var decryptMessage)
                || plain is null)
            {
                ProfileNote.Text = decryptMessage ?? "That encrypted profile file couldn't be opened.";
                return;
            }
            json = plain;
        }
        if (!ProfileSettingsTransfer.TryImport(json, out var snapshot, out var error) || snapshot is null)
        {
            ProfileNote.Text = error ?? "That profile settings file couldn't be used.";
            return;
        }
        invoker = FocusReturn.Capture();
        var confirm = System.Windows.MessageBox.Show(this,
            $"Restore the preferences from profile \"{snapshot.Name}\" into \"{selected.Name}\"?\n\n" +
            "This replaces the selected profile's name, start page, downloads folder, color, zoom and data cap. " +
            "Its sign-in, cookies, site data, profile id and session history are not changed. Review the result, then choose OK to save.",
            "Restore profile settings", MessageBoxButton.YesNo, MessageBoxImage.Question);
        FocusReturn.Restore(invoker);
        if (confirm != MessageBoxResult.Yes)
            return;
        ProfileSettingsTransfer.Apply(snapshot, selected);
        RefreshProfileCombo(selected.Id);
        ProfileNote.Text = $"Preferences restored into {selected.Name}. Sign-in and site data were left untouched; choose OK to save.";
        _log.Info("Profile settings restored in Settings window");
    }

    private void OnAddProfile(object sender, RoutedEventArgs e)
    {
        if (_working.Profiles.Count >= Profiles.MaxProfiles)
        {
            var capInvoker = FocusReturn.Capture();
            System.Windows.MessageBox.Show(this,
                Strings.Format("ArenaDesktop_supports_up_to_arg0_profiles", Profiles.MaxProfiles),
                Strings.Get("Profiles"), MessageBoxButton.OK, MessageBoxImage.Information);
            FocusReturn.Restore(capInvoker);
            return;
        }
        // S3 #30: past the soft threshold, adding is a deliberate choice —
        // every profile keeps its own sign-in data on this PC.
        if (_working.Profiles.Count >= Profiles.SoftProfileWarningThreshold)
        {
            var warnInvoker = FocusReturn.Capture();
            var warn = System.Windows.MessageBox.Show(this,
                Strings.Format("You_already_have_arg0_profiles_Each", _working.Profiles.Count),
                Strings.Get("Profiles"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (warn != MessageBoxResult.Yes)
            {
                FocusReturn.Restore(warnInvoker);
                return;
            }
        }
        var name = string.IsNullOrWhiteSpace(NewProfileNameText.Text)
            ? Strings.Format("Profile_arg0_adcd", _working.Profiles.Count + 1)
            : NewProfileNameText.Text.Trim();
        // S3 #29: optionally seed the new profile's SETTINGS from an
        // existing one — never its sign-in or session state.
        var source = _copyFromId is null
            ? null
            : _working.Profiles.FirstOrDefault(p => p.Id == _copyFromId);
        var profile = source is null
            ? new AccountProfile { Id = Profiles.NewId(), Name = name }
            : Profiles.CopySettingsFrom(source, Profiles.NewId(), name);
        _working.Profiles.Add(profile);
        NewProfileNameText.Text = "";
        RefreshProfileCombo(profile.Id);
    }

    private void OnRemoveProfile(object sender, RoutedEventArgs e)
    {
        var selected = SelectedProfile;
        if (selected is null || selected.Id == _working.ActiveProfileId)
            return;
        _working.Profiles.Remove(selected);
        RefreshProfileCombo(_working.ActiveProfileId);
    }

    private void OnSwitchProfile(object sender, RoutedEventArgs e)
    {
        var selected = SelectedProfile;
        if (selected is null || selected.Id == _working.ActiveProfileId)
            return;
        var invoker = FocusReturn.Capture();
        var confirm = System.Windows.MessageBox.Show(this,
            Strings.Format("Switch_to_profile_arg0_ArenaDesktop_restarts", selected.Name),
            Strings.Get("Switch_profile"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
        {
            FocusReturn.Restore(invoker);
            return;
        }
        _switchProfile(_working, selected.Id);
        // The app is exiting for the restart; this window goes with it.
    }

    private void OnBrowseDownloadsFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Strings.Get("Choose_where_ArenaDesktop_saves_downloads"),
            InitialDirectory = Directory.Exists(DownloadsFolderText.Text)
                ? DownloadsFolderText.Text
                : AppPaths.DownloadsHint,
        };
        var invoker = FocusReturn.Capture();
        var chosen = dialog.ShowDialog(this) == true;
        FocusReturn.Restore(invoker);
        if (chosen)
        {
            DownloadsFolderText.Text = dialog.FolderName;
            RefreshDownloadsFolderHealth();
        }
    }

    /// <summary>
    /// Enhancement pack: check that the chosen downloads folder exists,
    /// can be written to, and has room, and say so in one plain line.
    /// The check is a single tiny probe file, created and deleted at
    /// once; a folder that can't be probed is reported as unprobed,
    /// never as healthy.
    /// </summary>
    private void RefreshDownloadsFolderHealth()
    {
        if (DownloadsFolderHealthText is null)
            return;
        var folder = DownloadsFolderText?.Text;
        DownloadsFolderCheck check;
        try
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                check = new DownloadsFolderCheck(null, false, false, null, null);
            }
            else if (!Directory.Exists(folder))
            {
                check = new DownloadsFolderCheck(folder, Exists: false, Writable: false, FreeBytes: null, Error: null);
            }
            else
            {
                var probe = Path.Combine(folder, $".arenadesktop-write-test-{Guid.NewGuid():N}.tmp");
                try
                {
                    File.WriteAllText(probe, "probe");
                    File.Delete(probe);
                }
                catch
                {
                    check = new DownloadsFolderCheck(folder, Exists: true, Writable: false, FreeBytes: null, Error: null);
                    DownloadsFolderHealthText.Text = check.Line;
                    DownloadsFolderHealthText.Visibility = Visibility.Visible;
                    return;
                }
                long? free = null;
                try
                {
                    free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder)) ?? "").AvailableFreeSpace;
                }
                catch
                {
                    free = null; // a UNC path or an odd drive — the line says space unknown
                }
                check = new DownloadsFolderCheck(folder, Exists: true, Writable: true, FreeBytes: free, Error: null);
            }
        }
        catch (Exception ex)
        {
            check = DownloadsFolderCheck.Failed(folder, ex.Message);
        }
        DownloadsFolderHealthText.Text = check.Line;
        DownloadsFolderHealthText.Visibility = Visibility.Visible;
        _log.Info($"Downloads folder check: {check.Line}");
    }
}

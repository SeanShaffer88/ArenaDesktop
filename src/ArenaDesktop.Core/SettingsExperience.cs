namespace ArenaDesktop.Core;

// ───────────────────────── settings search (S5 #41) ─────────────────────────

/// <summary>One searchable Settings section: id (matching the Settings window's section containers), display title, and the words that find it.</summary>
public sealed record SettingsSectionInfo(string Id, string Title, string Keywords);

/// <summary>
/// The stable section keyword index for Settings search. A query keeps
/// a section visible when every term appears in its title or keywords;
/// the WPF shell also searches the live controls in each section (labels,
/// help text, accessible names and combo choices) and can move keyboard
/// focus to a selected match. The section map lives in Core so its
/// vocabulary and layout identifiers stay independently testable.
/// </summary>
public static class SettingsSearch
{
    public const string BehaviorId = "behavior";
    public const string TrayId = "tray";
    public const string ProfilesId = "profiles";
    public const string AppearanceId = "appearance";
    public const string ZoomId = "zoom";
    public const string AccessibilityId = "accessibility";
    public const string DownloadsId = "downloads";
    public const string DataId = "data";
    public const string PrivacyId = "privacy";
    public const string AdvancedId = "advanced";

    public static readonly IReadOnlyList<SettingsSectionInfo> Sections = new[]
    {
        new SettingsSectionInfo(BehaviorId, "Behavior",
            "simple mode simplified calmer fewer features hide battle lab prompt pad command palette start with windows startup sign in autostart start in tray minimized close to tray suspend memory timeout check for updates update updates snooze remind later frequency daily weekly manual rollback previous version what's new first run welcome startup mode modes favorite favorites open mode battle last used pin pinned pinning clipboard clear clearing copy copied prompt prompts paste security privacy shared history wipe timeout minutes"),
        new SettingsSectionInfo(TrayId, "Tray & notifications",
            "tray icon single click double click reopen flash taskbar attention quiet hours do not disturb notifications balloon silent night"),
        new SettingsSectionInfo(ProfilesId, "Account profiles",
            "profile account sign-in rename accent color dot switch remove add copy settings start page home custom url zoom downloads folder data size last used shortcut desktop storage cap limit cache cleanup export restore backup preferences profile settings site data cookies"),
        new SettingsSectionInfo(AppearanceId, "Appearance & toolbar",
            "theme dark light follow windows system accent color shell text size font scale toolbar customize reorder hide show buttons layout compact focus left rail standard reset appearance dim dimming dimmed reading quieter language"),
        new SettingsSectionInfo(ZoomId, "Zoom",
            "zoom default percent bigger smaller text size page extended range low vision 500"),
        new SettingsSectionInfo(AccessibilityId, "Keyboard & accessibility",
            "keyboard shortcuts keys remap rebind change hotkey dictate reduce motion animation effects announcements announce announcement screen reader narrator spoken speak speech status message messages focus dialog extended zoom range low vision accessibility"),
        new SettingsSectionInfo(DownloadsId, "Downloads",
            "downloads folder save ask where collision already exists rename history keep cap notify finished balloon health check writable free space sort size filter old smallest newest"),
        new SettingsSectionInfo(DataId, "Data",
            "export import backup backups rotation restore portable mode data location usb setup wizard open data folder reset arenaDesktop troubleshooting won't start safe mode storage size cap cleanup diagnostics help support bundle"),
        // S7 (v0.11.0): listed LAST so the older sections keep winning
        // first-match for the queries they already owned (tests pin a
        // few); the privacy words here are distinct enough to find it.
        new SettingsSectionInfo(PrivacyId, "Privacy & security",
            "privacy security permissions microphone notifications camera granted denied revoke clear cookies cache site data per profile encrypted export password autosave autofill forms connection certificate padlock log viewer redaction privacy report blocked counts backup guide sign-ins app lock unlock pin locked microphone test notification test voice dictation test"),
        // Listed LAST, like Privacy before it, so the everyday sections
        // keep winning first-match for the queries they already owned.
        // Advanced gathers the rare controls moved out of Behavior,
        // Appearance, Keyboard & accessibility, Data and Privacy.
        new SettingsSectionInfo(AdvancedId, "Advanced",
            "advanced expert power release channel prerelease pre-release beta protocol links arenadesktop url handler command line launching setup wizard toolbar buttons customize reorder hide show global hotkey windows anywhere shared folder share local files bridge read-only automatic backups restore"),
    };

    public static bool IsKnownSection(string? id) =>
        id is not null && Sections.Any(s => s.Id == id);

    /// <summary>
    /// Sections matching <paramref name="query"/>, in layout order.
    /// A blank query matches nothing (the shell shows everything then).
    /// Terms are whole-word prefix matches over title + keywords, so
    /// "down" finds Downloads and "sign" finds the sign-in sections.
    /// </summary>
    public static IReadOnlyList<SettingsSectionInfo> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Array.Empty<SettingsSectionInfo>();
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .Select(t => t.ToLowerInvariant())
                         .ToList();
        if (terms.Count == 0)
            return Array.Empty<SettingsSectionInfo>();
        return Sections.Where(s => terms.All(t => Matches(s, t))).ToList();
    }

    private static bool Matches(SettingsSectionInfo section, string term)
    {
        var haystack = (section.Title + " " + section.Keywords).ToLowerInvariant();
        return haystack.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                       .Any(word => word.StartsWith(term, StringComparison.Ordinal));
    }
}

// ───────────────────────── reset all settings (S5 #42) ─────────────────────────

/// <summary>
/// Reset-all-settings support (S5 #42). The reset is deliberately
/// preference-only: it restores every user preference to the factory
/// default but PRESERVES identity and session state — the profile list
/// and which one is active, per-profile last pages, window placements,
/// and the deferred-deletion queue. Removing a profile (and its
/// sign-in data) is a separate, explicit Settings action; a "reset"
/// that silently signed the user out of every account or orphaned
/// profile folders would not be forgiving. The caller additionally
/// writes an <see cref="BackupFileName"/> export of the pre-reset
/// settings BEFORE calling <see cref="ApplyDefaults"/>, so even the
/// preferences are one Import away from coming back.
/// </summary>
public static class SettingsReset
{
    /// <summary>The timestamped backup file name for a reset made at <paramref name="now"/> (local time).</summary>
    public static string BackupFileName(DateTimeOffset now) =>
        $"settings-backup-{now:yyyyMMdd-HHmmss}.json";

    /// <summary>Copy every PREFERENCE field of a fresh default settings object into <paramref name="target"/>; identity/session fields survive untouched.</summary>
    public static void ApplyDefaults(AppSettings target)
    {
        var fresh = new AppSettings();

        // SchemaVersion is NOT a preference — it records the settings
        // format generation (App uses it to tell a pre-v0.9.0 upgrade
        // from a genuine first run), so it is preserved like identity.
        target.ZoomFactor = fresh.ZoomFactor;
        target.CloseToTray = fresh.CloseToTray;
        target.StartWithWindows = fresh.StartWithWindows;
        target.AlwaysOnTop = fresh.AlwaysOnTop;
        target.DownloadsFolder = fresh.DownloadsFolder;
        target.AskWhereToSave = fresh.AskWhereToSave;
        target.NotifyWhenDownloadCompletes = fresh.NotifyWhenDownloadCompletes;
        target.DownloadHistoryCap = fresh.DownloadHistoryCap;
        target.CollisionPolicy = fresh.CollisionPolicy;
        target.CheckForUpdates = fresh.CheckForUpdates;
        target.SuspendWhenInTray = fresh.SuspendWhenInTray;
        target.StartMinimizedToTray = fresh.StartMinimizedToTray;
        target.TraySuspendTimeout = fresh.TraySuspendTimeout;
        target.TraySingleClickRestore = fresh.TraySingleClickRestore;
        target.FlashTaskbarOnAttention = fresh.FlashTaskbarOnAttention;
        target.QuietHoursEnabled = fresh.QuietHoursEnabled;
        target.QuietHoursStartMinutes = fresh.QuietHoursStartMinutes;
        target.QuietHoursEndMinutes = fresh.QuietHoursEndMinutes;
        // S6 fields (v0.10.0): remapped shortcuts return to their
        // catalog defaults, reduce motion follows Windows again, and
        // the zoom range returns to standard.
        target.ShortcutOverrides = fresh.ShortcutOverrides;
        target.ReduceMotion = fresh.ReduceMotion;
        target.ExtendedZoomRange = fresh.ExtendedZoomRange;
        // S7 fields (v0.11.0): password autosave / general autofill
        // return to the WebView2 defaults (both on).
        target.PasswordAutosaveEnabled = fresh.PasswordAutosaveEnabled;
        target.GeneralAutofillEnabled = fresh.GeneralAutofillEnabled;
        // S11 fields (v1.0.0): the global hotkey returns to on with
        // its default gesture, and arenadesktop:// links register
        // again (the sync applies at next startup / Settings OK).
        target.GlobalHotkeyEnabled = fresh.GlobalHotkeyEnabled;
        target.GlobalHotkeyGesture = fresh.GlobalHotkeyGesture;
        target.RegisterProtocolLinks = fresh.RegisterProtocolLinks;
        // S9 fields (v0.13.0): the update channel returns to stable
        // only, the check frequency to every launch, any snooze is
        // cleared, and What's New shows again. NOT preferences, so
        // preserved below: LastUpdateCheckUtc, LastSeenVersion, and
        // the kept/previous installer records — a reset must not
        // strand a rollback or re-show old release notes.
        target.UpdateChannel = fresh.UpdateChannel;
        target.UpdateCheckFrequency = fresh.UpdateCheckFrequency;
        target.UpdateSnoozedUntilUtc = fresh.UpdateSnoozedUntilUtc;
        target.ShowWhatsNew = fresh.ShowWhatsNew;
        // Enhancement pack 10: the idle lock returns to off. The app-lock
        // credential itself is identity, not a preference, and a settings
        // reset keeps it (a reset must not silently unlock the app), but
        // the idle delay the user opted into does reset.
        target.AppLockIdleMinutes = fresh.AppLockIdleMinutes;
        // S5 fields.
        target.Theme = fresh.Theme;
        target.AccentColor = fresh.AccentColor;
        target.ShellFontScale = fresh.ShellFontScale;
        // The shell layout (v0.2.0) is an appearance preference too:
        // a reset returns it to the fresh-install default.
        target.ShellLayout = fresh.ShellLayout;
        target.ToolbarOrder = fresh.ToolbarOrder;
        target.ToolbarHidden = fresh.ToolbarHidden;
        // Modes pack (v0.3.0): the startup-mode choice and the
        // favorite modes are preferences and reset with the rest.
        // NOT copied (preserved, session state like LastUrlByProfile):
        // LastModeIdByProfile — a reset must not erase where each
        // profile has been.
        target.StartupMode = fresh.StartupMode;
        target.FavoriteModeIds = fresh.FavoriteModeIds;
        // Enhancement pack (v0.4.0): the pinned mode and the toolbar
        // dimming are preferences and reset with the rest.
        target.PinnedModeId = fresh.PinnedModeId;
        target.DimToolbarWhenReading = fresh.DimToolbarWhenReading;
        // Hardening pack: the clipboard lifetime and status announcements
        // are preferences too — a reset returns them to "never clear"
        // and "don't announce", the quiet defaults.
        target.ClipboardClearMinutes = fresh.ClipboardClearMinutes;
        target.SpeakStatusMessages = fresh.SpeakStatusMessages;
        // A reset returns the app to its first-run state, wizard
        // included: the setup wizard offers itself again next launch.
        target.FirstRunCompleted = fresh.FirstRunCompleted;

        // NOT copied (preserved by design): SchemaVersion, Profiles,
        // ActiveProfileId, LastUrl, LastUrlByProfile,
        // WindowPlacementByProfile and the legacy Window* placement
        // fields, PendingProfileFolderDeletions, and the
        // Settings-window memory (SettingsLastSection /
        // SettingsWindowWidth / SettingsWindowHeight).
    }
}

// ───────────────────────── per-profile start page (S5 #47) ─────────────────────────

/// <summary>Where a profile starts (S5 #47): the 3-way extension of the old StartAtHome bool.</summary>
public enum StartPageMode
{
    /// <summary>Reopen the page the profile was last on (the long-standing default).</summary>
    LastPage,

    /// <summary>Always the Arena home page (the old StartAtHome = true).</summary>
    Home,

    /// <summary>A specific arena.ai page, validated by <see cref="StartPagePolicy"/>.</summary>
    Custom,
}

public static class StartPagePolicy
{
    /// <summary>
    /// A custom start page must be a page this app would itself show:
    /// an absolute HTTPS URL on an in-app host (arena.ai or a sign-in
    /// host), passing the ordinary top-level navigation policy. Chat
    /// URLs carry no tokens in the path, and the value is only ever
    /// logged through <see cref="UrlPolicy.RedactForLog"/>.
    /// </summary>
    public static bool IsValidCustomUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return false;
        return uri.Scheme == "https"
               && UrlPolicy.ClassifyNavigation(url) == LinkDisposition.InApp
               && UrlPolicy.IsInAppHost(uri.Host);
    }

    /// <summary>
    /// The URL a launch opens for <paramref name="profile"/>.
    /// <paramref name="CustomFellBack"/> is true when Custom mode named
    /// a URL that fails validation — the caller logs the fallback (the
    /// URL redacted) and the user lands on Home, never on a broken or
    /// off-policy page.
    /// </summary>
    public static (string Url, bool CustomFellBack) Resolve(AccountProfile? profile, string? lastUrl)
    {
        switch (profile?.StartPage)
        {
            case StartPageMode.Home:
                return (UrlPolicy.HomeUrl, false);
            case StartPageMode.Custom:
                var custom = profile.CustomStartUrl?.Trim();
                return IsValidCustomUrl(custom)
                    ? (custom!, false)
                    : (UrlPolicy.HomeUrl, true);
            default:
                return (lastUrl ?? UrlPolicy.HomeUrl, false);
        }
    }
}

// ───────────────────────── portable mode (S5 #49) ─────────────────────────

/// <summary>
/// Where ArenaDesktop's own files live (S5 #49). Default ("installed")
/// mode is the long-standing per-user root under %APPDATA%. Portable
/// mode is opt-in by marker file: when <c>portable.txt</c> sits beside
/// the exe, settings and download history (and the log, which already
/// lives under the same root) go to a <c>data</c> folder beside the exe
/// instead — the zip build becomes carry-on-a-USB-stick software.
/// Nothing is migrated automatically: a portable launch starts fresh
/// in its data folder, and removing the marker returns to the installed
/// data untouched. Since the completeness program (slice A), portable
/// mode also carries the WebView2 sign-in profiles — they live under
/// the data root via <see cref="WebViewProfileDir"/> — but only for
/// the same Windows user on the same machine: WebView2 cookies are
/// DPAPI-bound to that user+machine, so a copied folder never carries
/// a live sign-in elsewhere. See DECISIONS.md.
/// The PortableApps.com package is the second portable shape: the exe
/// sits in <c>&lt;package&gt;\App\ArenaDesktop</c>, a folder upgrades
/// replace, so the data root is the package's <c>Data</c> folder
/// instead (see <see cref="PortableAppsDataDir"/>) — the one folder
/// the PortableApps.com Installer preserves across upgrades.
/// </summary>
public sealed record SettingsLocation(bool IsPortable, string RootDir)
{
    public const string MarkerFileName = "portable.txt";
    public const string DataFolderName = "data";

    public string SettingsPath => Path.Combine(RootDir, "settings.json");
    public string DownloadsHistoryPath => Path.Combine(RootDir, "downloads.json");
    public string LogDir => Path.Combine(RootDir, "logs");

    /// <summary>Pure resolution: portable iff the marker is present beside the exe.</summary>
    public static SettingsLocation Resolve(string exeDirectory, string installedRoot, bool markerExists) =>
        markerExists
            ? new SettingsLocation(true, Path.Combine(exeDirectory, DataFolderName))
            : new SettingsLocation(false, installedRoot);

    public static SettingsLocation Installed(string root) => new(false, root);

    /// <summary>A portable location with an explicit data root (the PortableApps.com layout below).</summary>
    public static SettingsLocation Portable(string root) => new(true, root);

    /// <summary>
    /// The <c>Data</c> folder of the PortableApps.com package containing
    /// <paramref name="exeDirectory"/>, or null when the exe is not in
    /// the package layout. The layout is strict: the exe sits in
    /// <c>&lt;package&gt;\App\ArenaDesktop</c> and the package's data
    /// folder is <c>&lt;package&gt;\Data</c> — the folder the
    /// PortableApps.com Installer preserves across upgrades while it
    /// replaces <c>App</c>. Pure path math; the caller additionally
    /// checks that the package is real (see <see cref="IsPortableAppsLayout"/>),
    /// so an ordinary install that merely resembles the layout is never
    /// mistaken for a portable package.
    /// </summary>
    public static string? PortableAppsDataDir(string exeDirectory)
    {
        // AppContext.BaseDirectory ends in a separator. GetParent on that
        // raw value returns the executable directory, not its App parent.
        var appDir = Directory.GetParent(Path.TrimEndingDirectorySeparator(Path.GetFullPath(exeDirectory)));
        if (appDir is null
            || !string.Equals(appDir.Name, "App", StringComparison.OrdinalIgnoreCase))
            return null;
        var packageRoot = appDir.Parent;
        // A package folder is a real folder, never a filesystem root:
        // an exe in <root>\App\<name> has no package above it.
        if (packageRoot?.Parent is null)
            return null;
        return Path.Combine(packageRoot.FullName, "Data");
    }

    /// <summary>
    /// True when <paramref name="exeDirectory"/> is in the PortableApps.com
    /// package layout AND the package root shows a real package: a
    /// <c>Data</c> folder there, or a <c>*Portable.exe</c> launcher file
    /// there. The filesystem facts are passed in so the rule is pure
    /// and headless-testable; <see cref="PortableAppsDataDir"/> supplies
    /// the layout half.
    /// </summary>
    public static bool IsPortableAppsLayout(
        string exeDirectory, bool packageDataDirExists, bool packageLauncherExists) =>
        PortableAppsDataDir(exeDirectory) is not null
        && (packageDataDirExists || packageLauncherExists);

    /// <summary>
    /// The WebView2 user-data folder for one profile (completeness
    /// slice A). Installed mode keeps the long-standing location,
    /// <paramref name="localAppDataDir"/>\ArenaDesktop\&lt;folder&gt;;
    /// portable mode puts the same folder directly under the data
    /// root, so the whole app — sign-in session included — is one
    /// carryable folder on the machine it was created on. Folder
    /// naming is <see cref="Profiles.FolderName"/> in both modes.
    /// </summary>
    public string WebViewProfileDir(string localAppDataDir, string profileId) =>
        IsPortable
            ? Path.Combine(RootDir, Profiles.FolderName(profileId))
            : Path.Combine(localAppDataDir, "ArenaDesktop", Profiles.FolderName(profileId));
}

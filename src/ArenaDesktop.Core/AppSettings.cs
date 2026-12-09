using System.Text.Json;

namespace ArenaDesktop.Core;

/// <summary>
/// Everything the app persists about itself. Versioned JSON: the raw
/// file passes through <see cref="SettingsMigrations"/> before it is
/// read, so an older file is upgraded step by step and a file from a
/// newer build is refused whole instead of being silently rewritten.
/// Missing fields fall back to defaults. Fields this build does not
/// know are kept in <see cref="ExtensionData"/> and written back on
/// save — an unknown field is the user's data too.
/// </summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = SettingsMigrations.CurrentSchema;

    /// <summary>Fields this build does not know (written by a hand edit or a build with the same schema but more fields), kept verbatim and written back on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement> ExtensionData { get; set; } = new();

    // Window placement (physical pixels, restored via WPF RestoreBounds semantics).
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 860;
    public bool WindowMaximized { get; set; }

    /// <summary>Keep the window above other windows (v0.5.0, S1 #5). Off by default.</summary>
    public bool AlwaysOnTop { get; set; }

    /// <summary>
    /// Window placement per profile (v0.5.0, S1 #8). The legacy global
    /// Window* fields above remain the fallback/default-profile source and
    /// are migrated into this map for the default profile on first load;
    /// the shell reads/writes the active profile's placement from here.
    /// </summary>
    public Dictionary<string, WindowPlacement> WindowPlacementByProfile { get; set; } = new();

    /// <summary>The active profile's placement, or the legacy global placement when none is stored.</summary>
    public WindowPlacement ActivePlacement
    {
        get
        {
            if (WindowPlacementByProfile.TryGetValue(ActiveProfileId, out var p) && p is not null)
                return p;
            return new WindowPlacement
            {
                Left = WindowLeft,
                Top = WindowTop,
                Width = WindowWidth,
                Height = WindowHeight,
                Maximized = WindowMaximized,
            };
        }
    }

    /// <summary>Store the active profile's placement (and mirror it to the legacy global fields for downgrade compat).</summary>
    public void SetActivePlacement(WindowPlacement placement)
    {
        WindowPlacementByProfile[ActiveProfileId] = placement;
        WindowLeft = placement.Left;
        WindowTop = placement.Top;
        WindowWidth = placement.Width;
        WindowHeight = placement.Height;
        WindowMaximized = placement.Maximized;
    }

    public double ZoomFactor { get; set; } = 1.0;

    /// <summary>When true, closing the window hides to the tray instead of exiting. Default since v0.1.3 (SEAN's direction after field verification); existing installs keep their saved value.</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>Simple Mode: hide Battle Lab and the prompt pad, disable the command palette, and cut the tray menu down to Open and Exit. Off by default; the policy is <see cref="SimpleModePolicy"/>. A plain on/off preference, so Sanitized() needs no repair for it.</summary>
    public bool SimpleMode { get; set; }

    /// <summary>Start with Windows (HKCU Run). Off by default; user opt-in only.</summary>
    public bool StartWithWindows { get; set; }

    // Downloads (v0.2.0).
    /// <summary>Folder downloads land in. Null/empty = the Windows Downloads folder.</summary>
    public string? DownloadsFolder { get; set; }

    /// <summary>Ask where to save each download (Save-As dialog per file).</summary>
    public bool AskWhereToSave { get; set; }

    /// <summary>Show a tray balloon when a download completes while the window is hidden (S2 #18). Off by default — no nagging, no sound.</summary>
    public bool NotifyWhenDownloadCompletes { get; set; }

    /// <summary>How many entries the download history keeps: 50, 200, or 1000 (S2 #16). Sanitized to one of those.</summary>
    public int DownloadHistoryCap { get; set; } = DownloadHistoryStore.MaxEntries;

    /// <summary>What to do when a download's target file already exists (S2 #21).</summary>
    public DownloadCollisionPolicy CollisionPolicy { get; set; } = DownloadCollisionPolicy.AutoRename;

    /// <summary>
    /// The folder this launch's downloads land in (S2 #20): the active
    /// profile's override wins over the shared <see cref="DownloadsFolder"/>;
    /// null means the system Downloads folder (WebView2's default).
    /// </summary>
    public string? EffectiveDownloadsFolder() =>
        DownloadFolderResolver.Resolve(
            Profiles.FirstOrDefault(p => p.Id == ActiveProfileId)?.DownloadsFolder,
            DownloadsFolder);

    // Updates (v0.2.0).
    /// <summary>Check GitHub Releases for a newer version once per launch. On by default; the check is silent on failure (offline-first).</summary>
    public bool CheckForUpdates { get; set; } = true;

    // Update delivery (v0.13.0, S9 #81/#82/#83/#84/#88).
    /// <summary>Which releases the checker may offer (S9 #88): Stable (default) or Stable + pre-releases (opt-in, warned in Settings). Undefined values sanitize to Stable.</summary>
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Stable;

    /// <summary>How often the automatic check runs (S9 #83): every launch (the historical behavior), daily, weekly, or manual-only. The manual ⋯-menu check always works.</summary>
    public UpdateCheckFrequency UpdateCheckFrequency { get; set; } = UpdateCheckFrequency.EveryLaunch;

    /// <summary>When the last automatic or manual check actually ran (S9 #83) — the frequency gate's input. State, not a preference: reset does not touch it.</summary>
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }

    /// <summary>Update reminders are snoozed until this moment (S9 #83), set from the update window (tomorrow / next week). Null = not snoozed.</summary>
    public DateTimeOffset? UpdateSnoozedUntilUtc { get; set; }

    /// <summary>The newest app version this settings file has accounted for (S9 #82): the What's New window shows once when a launch's version differs from it. Null = fresh install.</summary>
    public string? LastSeenVersion { get; set; }

    /// <summary>Show the What's New window on the first launch of a new version (S9 #82). On by default; the window's own "don't show again" turns it off.</summary>
    public bool ShowWhatsNew { get; set; } = true;

    /// <summary>The installer the updater currently keeps (S9 #84): version + file name in the updates folder's "current" slot — the NEXT update rotates it into the rollback slot. Null until the in-app updater has downloaded a version.</summary>
    public PreviousInstallerInfo? KeptInstaller { get; set; }

    /// <summary>The rollback offer (S9 #84): the previous version's installer, kept in the updates folder's "previous" slot. Exactly one is kept; only versions installed through the in-app updater ever appear here.</summary>
    public PreviousInstallerInfo? PreviousInstaller { get; set; }

    // Resources (v0.2.0).
    /// <summary>Suspend the WebView2 renderer after the window has been hidden in the tray for a while, to free memory/CPU. On by default.</summary>
    public bool SuspendWhenInTray { get; set; } = true;

    // Tray, notifications & presence (v0.8.0, S4).
    /// <summary>
    /// Start-in-tray for background (autostart-style) launches (S4 #40):
    /// separate from StartWithWindows itself. On (default, and the
    /// behavior autostart launches have always had): a --background
    /// launch lands in the tray. Off: it shows the window like a manual
    /// launch. Manual launches always show the window either way.
    /// </summary>
    public bool StartMinimizedToTray { get; set; } = true;

    /// <summary>How long hidden-in-tray before the web view suspends (S4 #34); replaces the fixed 5 minutes. Sanitized to a defined option.</summary>
    public SuspendTimeout TraySuspendTimeout { get; set; } = SuspendTimeout.FiveMinutes;

    /// <summary>Single-click the tray icon reopens the window instead of double-click (S4 #36). Off by default — double-click is the long-standing behavior.</summary>
    public bool TraySingleClickRestore { get; set; }

    /// <summary>Flash the taskbar button when Arena asks for attention while the window is hidden (S4 #39). Off by default.</summary>
    public bool FlashTaskbarOnAttention { get; set; }

    /// <summary>In-app quiet hours (S4 #38): while on and inside the window, ArenaDesktop's own balloons/flash stay quiet (and say so in the log).</summary>
    public bool QuietHoursEnabled { get; set; }

    /// <summary>Quiet-hours start, minutes after local midnight (default 22:00). Sanitized to 0–1439.</summary>
    public int QuietHoursStartMinutes { get; set; } = 22 * 60;

    /// <summary>Quiet-hours end, minutes after local midnight (default 07:00; may be earlier than the start — the window wraps midnight).</summary>
    public int QuietHoursEndMinutes { get; set; } = 7 * 60;

    // Appearance & personalization (v0.9.0, S5).
    /// <summary>Shell theme (S5 #43): Dark (the family identity), Light, or FollowSystem. Shell chrome only — the Arena page is never restyled. Undefined values sanitize to Dark.</summary>
    public ThemeMode Theme { get; set; } = ThemeMode.Dark;

    /// <summary>Shell accent color key from <see cref="AccentPalette"/> (S5 #44); sanitized to a palette key, default Red. Profile colors are a separate feature.</summary>
    public string AccentColor { get; set; } = AccentPalette.DefaultKey;

    /// <summary>Shell UI text scale (S5 #46): 1.0, 1.25, or 1.5 (sanitized to the nearest offered factor). Independent of page zoom.</summary>
    public double ShellFontScale { get; set; } = 1.0;

    /// <summary>
    /// UI language (Phase 4 localization): a two-letter ISO code naming a
    /// supported language ("es"), or "" for System default (follow the
    /// Windows UI language, falling back to English). Additive field —
    /// files written before it existed load with the default, the same
    /// migration shape as every other settings addition here; Sanitized
    /// normalizes any unsupported or malformed value back to System
    /// default via <see cref="UiCulture.SanitizeSetting"/>. Applied at
    /// startup; changing it takes effect on the next launch.
    /// </summary>
    public string Language { get; set; } = UiCulture.SystemDefault;

    /// <summary>Shell layout (v0.2.0): Standard (the long-standing toolbar + full status bar), CompactFocus (slim 30px toolbar, the status bar replaced by a floating status pill, the page gains the height) or LeftRail (56px navigation rail down the left edge carrying navigation and the Arena modes, 30px title strip, full status bar). Shell chrome only — the Arena page is never restyled. The DEFAULT is CompactFocus — it only ever applies when no value was saved; a persisted value always wins, and Sanitized repairs an undefined value to that same default.</summary>
    public ShellLayout ShellLayout { get; set; } = ShellLayout.CompactFocus;

    /// <summary>Toolbar button order (S5 #45): every known item id in display order. Sanitized by ToolbarLayout.</summary>
    public List<string> ToolbarOrder { get; set; } = ToolbarLayout.DefaultOrder();

    /// <summary>Toolbar items the user hid (S5 #45). Sanitized by ToolbarLayout (Back can never be hidden).</summary>
    public List<string> ToolbarHidden { get; set; } = new();

    // Enhancement pack (v0.4.0): pinned mode + toolbar dimming.
    /// <summary>
    /// The pinned mode (enhancement pack): one Arena mode the app can
    /// jump back to from the status bar and the ⋯ menu, and names in the
    /// Diagnostics session block. Null = nothing pinned, which is the
    /// default so the status line stays as quiet as it has always been.
    /// Sanitized by <see cref="PinnedMode.Sanitize"/>; a pinned mode never
    /// changes what a launch opens on its own.
    /// </summary>
    public string? PinnedModeId { get; set; }

    /// <summary>
    /// Dim the toolbar while the Arena page has keyboard focus
    /// (enhancement pack). Off by default — the existing look is the
    /// touchstone; this is an opt-in for a quieter shell. The toolbar
    /// returns to full strength on hover or when the shell takes focus,
    /// and the page itself is never affected (see <see cref="ShellQuiet"/>).
    /// </summary>
    public bool DimToolbarWhenReading { get; set; }

    /// <summary>
    /// Minutes before a copied prompt is cleared from the clipboard
    /// (hardening pack). 0 = never clear, which is the default: the
    /// clipboard is shared state, and silently emptying it is the kind of
    /// surprise a default must not spring. Sanitized by
    /// <see cref="ClipboardLifetime.Sanitize"/>; the app only ever clears
    /// text it put there itself.
    /// </summary>
    public int ClipboardClearMinutes { get; set; }

    /// <summary>
    /// Announce status-bar outcomes to assistive technology (hardening
    /// pack). Off by default — the three existing announcements
    /// (downloads, updates) stay unconditional, and this only widens the
    /// polite live region to ordinary outcomes like a failed copy. A
    /// screen-reader user turns it on; everyone else never hears a thing.
    /// </summary>
    public bool SpeakStatusMessages { get; set; }

    // Modes pack (v0.3.0): startup mode + favorite modes.
    /// <summary>
    /// Which Arena mode a launch opens with when it would otherwise
    /// land on the Arena home page (v0.3.0): "battle" (default — the
    /// long-standing behavior), "last", or "mode:&lt;id&gt;". Shapes
    /// and resolution live in <see cref="StartupModes"/>; Sanitized
    /// repairs anything else to "battle". The per-profile start page
    /// (S5 #47) still wins wherever it names a page of its own.
    /// </summary>
    public string StartupMode { get; set; } = StartupModes.Battle;

    /// <summary>
    /// The mode each profile last navigated to (v0.3.0), keyed by
    /// profile id like <see cref="LastUrlByProfile"/>: mode jumps are
    /// account-scoped in the same way pages are, so one profile's
    /// last mode is never another's startup suggestion. Session
    /// state, not a preference: reset-all-settings preserves it.
    /// </summary>
    public Dictionary<string, string> LastModeIdByProfile { get; set; } = new();

    /// <summary>The active profile's last-used mode id, or null when it has never jumped to a mode.</summary>
    public string? ActiveLastModeId =>
        LastModeIdByProfile.TryGetValue(ActiveProfileId, out var id) ? id : null;

    /// <summary>Favorite mode ids (v0.3.0): at most <see cref="FavoriteModes.MaxFavorites"/>, in the user's order. Sanitized by <see cref="FavoriteModes"/>.</summary>
    public List<string> FavoriteModeIds { get; set; } = new();

    // Settings-window memory (v0.9.0, S5 #48).
    /// <summary>The last selected Settings section (a SettingsSearch section id), so Settings reopens where it was left. Sanitized to a known id or null.</summary>
    public string? SettingsLastSection { get; set; }

    /// <summary>Settings window width in pixels (S5 #48). Sanitized to a sane range; the default accommodates the left navigation and section page.</summary>
    public double SettingsWindowWidth { get; set; } = 860;

    /// <summary>Settings window height in pixels (S5 #48); 0 = the window's default height. Sanitized to 0 or a sane range.</summary>
    public double SettingsWindowHeight { get; set; }

    /// <summary>
    /// The first-run setup wizard has been completed or skipped (S5 #50).
    /// False only on a genuinely fresh settings file — Reset-all-settings
    /// restores it to false with the other preferences (see SettingsReset).
    /// </summary>
    public bool FirstRunCompleted { get; set; }

    // Accessibility, keyboard & focus (v0.10.0, S6).
    /// <summary>
    /// Remapped shortcut gestures (S6 #53): action id → canonical
    /// gesture text ("Ctrl+Shift+D") for the remappable actions in
    /// <see cref="ShortcutCatalog"/>. Empty = all defaults. Sanitized by
    /// <see cref="ShortcutBindings.SanitizeOverrides"/>.
    /// </summary>
    public Dictionary<string, string> ShortcutOverrides { get; set; } = new();

    /// <summary>Reduce motion (S6 #55): follow the Windows animation preference, always reduce, or never. Undefined values sanitize to FollowSystem.</summary>
    public ReduceMotionSetting ReduceMotion { get; set; } = ReduceMotionSetting.FollowSystem;

    /// <summary>Extended zoom range (S6 #57): 25%–500% instead of 50%–200%, for low-vision users. Off by default.</summary>
    public bool ExtendedZoomRange { get; set; }

    // Privacy & security (v0.11.0, S7).
    /// <summary>
    /// Let Arena (and its sign-in pages) save passwords in WebView2 and
    /// offer them back (S7 #68). This is WebView2's own default (on);
    /// the app hardcoded it on before v0.11.0. Applied to each profile's
    /// web view at init and live when changed in Settings.
    /// </summary>
    public bool PasswordAutosaveEnabled { get; set; } = true;

    /// <summary>Let WebView2 remember and refill ordinary form fields (S7 #68). WebView2's default (on), like password autosave.</summary>
    public bool GeneralAutofillEnabled { get; set; } = true;

    // App lock (v0.11.0, S7 #64). The credential itself is NEVER stored —
    // only the AppLock record: a random salt + PBKDF2 hash + iteration
    // count. Off by default; IsLockActive also requires a valid record,
    // and Sanitized() repairs an enabled-but-recordless state to off,
    // so a damaged settings file can never lock the user out.
    /// <summary>App lock on/off (S7 #64). Only meaningful with a valid credential record — see <see cref="AppLock"/>.</summary>
    public bool AppLockEnabled { get; set; }

    /// <summary>App-lock credential salt, base64 (16 bytes). Null = no credential set.</summary>
    public string? AppLockSalt { get; set; }

    /// <summary>App-lock credential PBKDF2-HMAC-SHA256 hash, base64 (32 bytes). Null = no credential set.</summary>
    public string? AppLockHash { get; set; }

    /// <summary>App-lock PBKDF2 iteration count stored with the record (0 = no credential).</summary>
    public int AppLockIterations { get; set; }

    /// <summary>Lock when the window hides to the tray (S7 #64). Default ON per the item's "lock on hide/start"; only the at-startup lock is unconditional.</summary>
    public bool AppLockOnTrayHide { get; set; } = true;

    /// <summary>
    /// Lock after this many minutes with no input anywhere on the PC
    /// (enhancement pack 10). 0 = never, which is the default: the other
    /// two lock paths are already on, and a lock that surprises someone
    /// mid-read is worse than one they asked for. Only ever acts when the
    /// app lock has a valid credential — see <see cref="IdleLock"/>.
    /// </summary>
    public int AppLockIdleMinutes { get; set; } = IdleLock.NeverMinutes;

    /// <summary>
    /// Set by <see cref="Sanitized"/> when it had to disable a broken
    /// app-lock record (enabled but missing/malformed), so the shell
    /// can log the repair. Not persisted (JsonIgnore) — it's a
    /// diagnostic about THIS load, not a setting.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AppLockWasRepaired { get; set; }

    // Launching & links (v1.0.0, S11 #96/#99).
    /// <summary>
    /// The global show/hide hotkey is on (S11 #96): RegisterHotKey
    /// with <see cref="GlobalHotkeyGesture"/> (or the Ctrl+Alt+A
    /// default) toggles ArenaDesktop from any app. On by default —
    /// it is the resident-companion feature; a registration failure
    /// (another app owns the combination) is reported in Settings and
    /// the log, never fatal.
    /// </summary>
    public bool GlobalHotkeyEnabled { get; set; } = true;

    /// <summary>
    /// The global hotkey's gesture in canonical text (S11 #96), or
    /// null for the default (Ctrl+Alt+A). Sanitized: unparseable or
    /// modifier-less values fall back to null — a global key without
    /// Ctrl/Alt would capture a plain key in every app. Collision
    /// with the in-app bindings is resolved (by blocking) in
    /// <see cref="GlobalHotkey.Resolve"/>, not here, because the
    /// in-app side can change independently.
    /// </summary>
    public string? GlobalHotkeyGesture { get; set; }

    /// <summary>
    /// Keep <c>arenadesktop://</c> links registered to this app
    /// (S11 #99): the installer registers them; the app syncs the
    /// HKCU registration to this toggle at startup — registering when
    /// missing, removing only its OWN registration when off, and never
    /// touching a registration that points at a different program.
    /// </summary>
    public bool RegisterProtocolLinks { get; set; } = true;

    // Account profiles (v0.3.0).
    /// <summary>Sign-in profiles; each has its own WebView2 data folder. Always contains at least the default profile (see Profiles.EnsureValid).</summary>
    public List<AccountProfile> Profiles { get; set; } = new() { new AccountProfile() };

    /// <summary>The profile this launch uses. Switching profiles restarts the app with the other folder.</summary>
    public string ActiveProfileId { get; set; } = global::ArenaDesktop.Core.Profiles.DefaultId;

    /// <summary>
    /// Removed profiles whose data folders could not be deleted at
    /// removal time (S3 #28) — the folder belonged to the running profile
    /// or the delete failed. Startup retries these deletions before any
    /// WebView2 environment exists. Sanitized by Profiles.SanitizePendingDeletions.
    /// </summary>
    public List<string> PendingProfileFolderDeletions { get; set; } = new();

    // BYOK providers (completeness slice B1/B2). Config only — the
    /// keys themselves live in the ApiKeyVault, never in this file.
    /// <summary>Configured bring-your-own-key and local-model providers.</summary>
    public List<ChatProviderConfig> ChatProviders { get; set; } = new();

    /// <summary>The developer project folder (completeness slice C): the Git panel's and terminal's home. Null = not chosen.</summary>
    public string? ProjectFolder { get; set; }

    // Shared folder (2026-12-01): the scoped bridge exception — see
    // DECISIONS.md and SECURITY.md. Two plain fields, so the settings
    // schema stays at version 1 (missing fields load as the defaults:
    // off, no folder — exactly the pre-bridge behaviour).
    /// <summary>Share one local folder with the Arena page, read-only, through the scoped bridge. Off by default; only meaningful with <see cref="SharedFolderPath"/> set.</summary>
    public bool SharedFolderEnabled { get; set; }

    /// <summary>The one folder the bridge exposes. Null = none picked. Sanitized like <see cref="ProjectFolder"/> (trimmed, blank = null); existence is checked per call by the service, not here.</summary>
    public string? SharedFolderPath { get; set; }

    /// <summary>Open browser tabs per profile (completeness slice D1), restored on the next launch.</summary>
    public Dictionary<string, TabSet> OpenTabsByProfile { get; set; } = new();

    /// <summary>Notification-centre categories the user has muted (completeness slice D3), by category name.</summary>
    public List<string> MutedNotificationCategories { get; set; } = new();

    /// <summary>Shell UI language (completeness slice D4): "" / "system" follows Windows; a culture name pins it. Only English tables ship today.</summary>
    public string UiLanguage { get; set; } = "";

    /// <summary>User-defined script commands (completeness slice D5) — the palette's Scripts family.</summary>
    public List<ScriptCommand> ScriptCommands { get; set; } = new();

    /// <summary>Legacy shared last-page (pre-v0.3.1). Migrated into LastUrlByProfile for the default profile on load, then cleared.</summary>
    public string? LastUrl { get; set; }

    /// <summary>
    /// Last in-app page per profile (v0.3.1). Session restore is per
    /// profile on purpose: Arena chat URLs are account-scoped, so one
    /// profile must never reopen another profile's last page.
    /// </summary>
    public Dictionary<string, string> LastUrlByProfile { get; set; } = new();

    /// <summary>The active profile's last page, or null.</summary>
    public string? ActiveLastUrl =>
        LastUrlByProfile.TryGetValue(ActiveProfileId, out var url) ? url : null;

    /// <summary>Clamp/repair values that cannot be trusted (hand-edited or corrupt files).</summary>
    public AppSettings Sanitized()
    {
        WindowWidth = WindowWidth is >= 480 and <= 10000 ? WindowWidth : 1280;
        WindowHeight = WindowHeight is >= 320 and <= 10000 ? WindowHeight : 860;
        ZoomFactor = ZoomMath.Clamp(ZoomFactor, ExtendedZoomRange);
        global::ArenaDesktop.Core.Profiles.EnsureValid(this, ExtendedZoomRange);
        // S6: shortcut overrides are repaired by the bindings model
        // (unknown ids, unparseable gestures, and conflicts all drop);
        // an undefined reduce-motion value means follow the system.
        ShortcutOverrides = ShortcutBindings.SanitizeOverrides(ShortcutOverrides);
        ShortcutOverrides ??= new Dictionary<string, string>();
        if (!Enum.IsDefined(ReduceMotion))
            ReduceMotion = ReduceMotionSetting.FollowSystem;
        // After the profile list is final: pending deletions must never
        // name a live profile (S3 #28).
        global::ArenaDesktop.Core.Profiles.SanitizePendingDeletions(this);
        if (string.IsNullOrWhiteSpace(DownloadsFolder))
            DownloadsFolder = null;
        else
            DownloadsFolder = DownloadsFolder.Trim();
        DownloadHistoryCap = DownloadHistoryStore.SanitizeCap(DownloadHistoryCap);
        ChatProviders = ChatProviderCatalog.Sanitize(ChatProviders);
        if (string.IsNullOrWhiteSpace(ProjectFolder)) ProjectFolder = null;
        else ProjectFolder = ProjectFolder.Trim();
        if (string.IsNullOrWhiteSpace(SharedFolderPath)) SharedFolderPath = null;
        else SharedFolderPath = SharedFolderPath.Trim();
        OpenTabsByProfile ??= new Dictionary<string, TabSet>();
        foreach (var key in OpenTabsByProfile.Keys.ToList())
            OpenTabsByProfile[key] = TabSet.Sanitize(OpenTabsByProfile[key]);
        MutedNotificationCategories = NotificationStore.SanitizeMuted(MutedNotificationCategories);
        UiLanguage = ShellStrings.SanitizeUiLanguage(UiLanguage);
        ScriptCommands = ScriptCommandCatalog.Sanitize(ScriptCommands);
        if (!Enum.IsDefined(CollisionPolicy))
            CollisionPolicy = DownloadCollisionPolicy.AutoRename;
        // S4: the suspend timeout must be one of the offered options,
        // and quiet-hours bounds must be real minutes-of-day — a bad
        // pair resets BOTH to the defaults rather than muting oddly.
        if (!Enum.IsDefined(TraySuspendTimeout))
            TraySuspendTimeout = SuspendTimeout.FiveMinutes;
        if (!QuietHours.IsValidMinutes(QuietHoursStartMinutes) || !QuietHours.IsValidMinutes(QuietHoursEndMinutes))
        {
            QuietHoursStartMinutes = 22 * 60;
            QuietHoursEndMinutes = 7 * 60;
        }
        // S5: theme/accent/text-scale/toolbar repairs, in the same
        // spirit — a hand-edited file degrades to the default look,
        // never to an unusable one.
        if (!Enum.IsDefined(Theme))
            Theme = ThemeMode.Dark;
        if (!Enum.IsDefined(ShellLayout))
            ShellLayout = ShellLayout.CompactFocus;
        AccentColor = AccentPalette.Sanitize(AccentColor);
        ShellFontScale = ShellTextScale.Sanitize(ShellFontScale);
        // Phase 4: an unsupported language value reads as System default.
        Language = UiCulture.SanitizeSetting(Language);
        var (order, hidden) = ToolbarLayout.Sanitize(ToolbarOrder, ToolbarHidden);
        ToolbarOrder = order;
        ToolbarHidden = hidden;
        // Modes pack (v0.3.0): the startup-mode string must be one of
        // the three shapes (unknown mode ids inside "mode:" fall back
        // to Battle); favorites are sanitized by their own model; and
        // the per-profile last-mode map — repaired here, after the
        // profile list is final — drops entries for profiles that no
        // longer exist and ids that name no mode.
        StartupMode = StartupModes.Sanitize(StartupMode);
        FavoriteModeIds = FavoriteModes.Sanitize(FavoriteModeIds);
        // Enhancement pack (v0.4.0): the pinned mode must name a real
        // mode (anything else reads as "nothing pinned"), and dimming
        // the toolbar is a plain on/off preference.
        PinnedModeId = PinnedMode.Sanitize(PinnedModeId);
        ClipboardClearMinutes = ClipboardLifetime.Sanitize(ClipboardClearMinutes);
        LastModeIdByProfile ??= new Dictionary<string, string>();
        foreach (var key in LastModeIdByProfile.Keys.ToList())
        {
            if (Profiles.All(p => p.Id != key)
                || !ArenaModes.TryGet(LastModeIdByProfile[key], out var mode))
                LastModeIdByProfile.Remove(key);
            else
                LastModeIdByProfile[key] = mode.Id;
        }
        // S5 #48: Settings-window memory — a known section id or
        // nothing; sizes clamped to what a real monitor could show.
        if (!SettingsSearch.IsKnownSection(SettingsLastSection))
            SettingsLastSection = null;
        // S9: update-delivery repairs — undefined channel/frequency
        // values fall back to the safe defaults (stable only, every
        // launch); malformed kept-installer records drop (a bad record
        // must never produce a rollback offer); a blank last-seen
        // version reads as "fresh install".
        if (!Enum.IsDefined(UpdateChannel))
            UpdateChannel = UpdateChannel.Stable;
        if (!Enum.IsDefined(UpdateCheckFrequency))
            UpdateCheckFrequency = UpdateCheckFrequency.EveryLaunch;
        if (KeptInstaller is { IsWellFormed: false })
            KeptInstaller = null;
        if (PreviousInstaller is { IsWellFormed: false })
            PreviousInstaller = null;
        if (string.IsNullOrWhiteSpace(LastSeenVersion))
            LastSeenVersion = null;
        else
            LastSeenVersion = LastSeenVersion.Trim();
        // S11 #96: the global-hotkey gesture must parse and carry
        // Ctrl or Alt — anything else reads as "the default" (null).
        if (GlobalHotkeyGesture is not null)
        {
            if (ShortcutGesture.TryParse(GlobalHotkeyGesture, out var parsed)
                && (parsed.Modifiers.HasFlag(GestureModifiers.Control)
                    || parsed.Modifiers.HasFlag(GestureModifiers.Alt)))
                GlobalHotkeyGesture = parsed.Format();
            else
                GlobalHotkeyGesture = null;
        }
        // S7 #64: an enabled app lock with a missing/malformed
        // credential record can never be satisfied — disable it
        // (fail-open) rather than lock the user out of their own app.
        // The shell logs the repair via AppLockWasRepaired.
        if (AppLockEnabled && !AppLock.HasValidRecord(this))
        {
            AppLockEnabled = false;
            AppLockSalt = null;
            AppLockHash = null;
            AppLockIterations = 0;
            AppLockWasRepaired = true;
        }
        // Enhancement pack 10: an out-of-range idle delay reads as "never"
        // rather than being clamped up — a hand-edited 600 must not quietly
        // become a two-hour lock the user never chose.
        AppLockIdleMinutes = IdleLock.Sanitize(AppLockIdleMinutes);
        SettingsWindowWidth = SettingsWindowWidth is >= 800 and <= 2000 ? SettingsWindowWidth : 860;
        SettingsWindowHeight = SettingsWindowHeight == 0 || SettingsWindowHeight is >= 400 and <= 2000
            ? SettingsWindowHeight
            : 0;
        LastUrlByProfile ??= new Dictionary<string, string>();
        // Migrate the pre-v0.3.1 shared last page into the default profile.
        if (LastUrl is not null)
        {
            if (IsRestorableUrl(LastUrl) && !LastUrlByProfile.ContainsKey(global::ArenaDesktop.Core.Profiles.DefaultId))
                LastUrlByProfile[global::ArenaDesktop.Core.Profiles.DefaultId] = LastUrl;
            LastUrl = null;
        }
        // Drop per-profile entries that are not restorable Arena pages.
        foreach (var key in LastUrlByProfile.Keys.ToList())
        {
            if (!IsRestorableUrl(LastUrlByProfile[key]))
                LastUrlByProfile.Remove(key);
        }
        // Per-profile window placement (v0.5.0, S1 #8): migrate the legacy
        // global placement into the default profile's entry on first load,
        // drop entries for profiles that no longer exist, and clamp sizes.
        WindowPlacementByProfile ??= new Dictionary<string, WindowPlacement>();
        if (!WindowPlacementByProfile.ContainsKey(global::ArenaDesktop.Core.Profiles.DefaultId))
        {
            WindowPlacementByProfile[global::ArenaDesktop.Core.Profiles.DefaultId] = new WindowPlacement
            {
                Left = WindowLeft,
                Top = WindowTop,
                Width = WindowWidth,
                Height = WindowHeight,
                Maximized = WindowMaximized,
            };
        }
        foreach (var key in WindowPlacementByProfile.Keys.ToList())
        {
            var p = WindowPlacementByProfile[key];
            if (p is null || Profiles.All(pr => pr.Id != key))
            {
                WindowPlacementByProfile.Remove(key);
                continue;
            }
            p.Width = p.Width is >= 480 and <= 10000 ? p.Width : 1280;
            p.Height = p.Height is >= 320 and <= 10000 ? p.Height : 860;
        }
        return this;
    }

    private static bool IsRestorableUrl(string? url) =>
        url is not null &&
        UrlPolicy.ClassifyNavigation(url) == LinkDisposition.InApp &&
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        UrlPolicy.IsInAppHost(u.Host);

    /// <summary>
    /// The page to open at launch, per the active profile's start-page
    /// choice (v0.4.0 StartAtHome; v0.9.0 S5 #47 the 3-way mode incl. a
    /// validated custom Arena page). Resolution lives in
    /// <see cref="StartPagePolicy"/> so the fallback is unit-tested.
    /// </summary>
    public string StartupUrl => ResolveStartupUrl().Url;

    /// <summary>The launch page plus whether a custom start page failed validation and fell back to Home (the shell logs that case, redacted).</summary>
    public (string Url, bool CustomFellBack) ResolveStartupUrl()
    {
        var active = Profiles.FirstOrDefault(p => p.Id == ActiveProfileId);
        return StartPagePolicy.Resolve(active, ActiveLastUrl);
    }

    /// <summary>Deep copy (JSON round-trip) — the Settings window edits a clone so Cancel can discard cleanly.</summary>
    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this)) ?? new AppSettings();
}

/// <summary>One profile's remembered window placement (v0.5.0, S1 #8).</summary>
public sealed class WindowPlacement
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 860;
    public bool Maximized { get; set; }
}

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as JSON.
/// Saves are atomic (write to a temp file, then replace) so a crash or
/// power loss mid-save cannot leave a torn file. Loads run the raw
/// file through <see cref="SettingsMigrations"/> first: older files
/// upgrade step by step, files from a newer build are quarantined
/// whole, and a file that fails to parse is preserved next to the
/// original as <c>.corrupt-*</c> with defaults used — the user's data
/// is never silently discarded.
/// </summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static AppSettings Load(string path) => Load(path, out _);

    /// <summary>
    /// Load the settings at <paramref name="path"/>. The raw file runs
    /// through <see cref="SettingsMigrations"/> first: an older file is
    /// upgraded step by step (the pre-migration file stays beside it as
    /// <c>.schema&lt;N&gt;.bak</c>, then the upgraded file is written
    /// back once); a file from a newer build is moved whole to a
    /// <c>.newer-*</c> quarantine beside it and defaults are used —
    /// this build never overwrites it. Any other unreadable file keeps
    /// the old contract: a <c>.corrupt-*</c> copy is preserved and
    /// defaults are used. <paramref name="warning"/> tells the shell
    /// what happened, in plain words, so it can log the event; a clean
    /// load leaves it null.
    /// </summary>
    public static AppSettings Load(string path, out string? warning)
    {
        warning = null;
        try
        {
            if (!File.Exists(path))
                return new AppSettings();
            var json = File.ReadAllText(path);

            // Before any migration runs, keep the old file as a backup.
            // A failed backup never blocks the load: the upgrade then
            // happens in memory only and the original stays untouched.
            var backupKept = true;
            if (SettingsMigrations.TryReadVersion(json, out var fileVersion)
                && fileVersion >= 1 && fileVersion < SettingsMigrations.CurrentSchema)
            {
                try { File.Copy(path, BackupPath(path, fileVersion), overwrite: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { backupKept = false; }
            }

            var migration = SettingsMigrations.Upgrade(json);
            if (!migration.Success)
            {
                if (migration.Problem == SettingsMigrationProblem.NewerVersion)
                {
                    var kept = QuarantineNewerFile(path, DateTimeOffset.Now);
                    warning = kept is not null
                        ? $"Settings file uses schema {migration.FromVersion}, which is newer than this build supports ({SettingsMigrations.CurrentSchema}); the file was kept whole as {Path.GetFileName(kept)} and defaults were loaded. This build did not overwrite it."
                        : $"Settings file uses schema {migration.FromVersion}, which is newer than this build supports ({SettingsMigrations.CurrentSchema}); defaults were loaded and the file was left untouched.";
                    return new AppSettings();
                }
                throw new JsonException(migration.Error);
            }

            var settings = JsonSerializer.Deserialize<AppSettings>(migration.UpgradedJson, Options);
            var clean = (settings ?? new AppSettings()).Sanitized();
            clean.SchemaVersion = SettingsMigrations.CurrentSchema;
            if (migration.FromVersion < SettingsMigrations.CurrentSchema)
            {
                if (!backupKept)
                {
                    warning = "Settings were upgraded in memory, but the backup copy failed; the original file was left untouched.";
                }
                else
                {
                    // Write the upgraded file back once. A failed
                    // write-back never fails the load — the original is
                    // still on disk and the next load migrates again.
                    try { Save(path, clean); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        warning = "Settings were upgraded in memory, but writing the upgraded file failed; the original file was left untouched.";
                    }
                }
            }
            return clean;
        }
        catch (Exception)
        {
            // Best effort only — returning defaults is the contract.
            CorruptFile.Preserve(path, DateTimeOffset.Now);
            warning = "Settings file could not be read; a copy was kept beside it and defaults were loaded.";
            return new AppSettings();
        }
    }

    /// <summary>The backup a load keeps before it migrates a file: <c>settings.json.schema&lt;N&gt;.bak</c>.</summary>
    public static string BackupPath(string path, int fromVersion) => path + ".schema" + fromVersion + ".bak";

    /// <summary>
    /// Move a settings file from a newer build whole to a sibling
    /// <c>.newer-&lt;stamp&gt;</c> file and return the new path, or null
    /// when the move failed (the original is then left where it was).
    /// Never throws.
    /// </summary>
    public static string? QuarantineNewerFile(string path, DateTimeOffset now)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var target = $"{path}.newer-{now.ToLocalTime():yyyyMMdd-HHmmss}";
            var attempt = 1;
            while (File.Exists(target))
            {
                if (++attempt > 9)
                    return null;
                target = $"{path}.newer-{now.ToLocalTime():yyyyMMdd-HHmmss}-{attempt}";
            }
            File.Move(path, target);
            return target;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(string path, AppSettings settings) =>
        // AtomicFile owns the temp-file dance (unique temp name, retried
        // swap, cleanup on failure) so every store in the app writes the
        // same way — hardening pack.
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(settings, Options));

    // Settings export / import (v0.4.0): the same JSON the app itself
    // writes, so a backup made by any build loads in any other. Import
    // goes through Sanitized like every other load — a hand-edited or
    // damaged file can never produce an invalid settings object.

    /// <summary>Serialize settings for the Settings window's Export button.</summary>
    public static string Export(AppSettings settings) =>
        JsonSerializer.Serialize(settings, Options);

    /// <summary>Parse an imported settings file. The text runs through <see cref="SettingsMigrations"/> like a load, so an older export upgrades and a newer one is refused. On failure, <paramref name="error"/> says why in plain words.</summary>
    public static bool TryImport(string json, out AppSettings? settings, out string? error)
    {
        settings = null;
        error = null;
        try
        {
            var migration = SettingsMigrations.Upgrade(json);
            if (!migration.Success)
            {
                error = migration.Problem == SettingsMigrationProblem.NewerVersion
                    ? "That file comes from a newer version of ArenaDesktop. This version can't read it."
                    : "That file couldn't be read as ArenaDesktop settings (it may be damaged or from another app).";
                return false;
            }
            var parsed = JsonSerializer.Deserialize<AppSettings>(migration.UpgradedJson, Options);
            if (parsed is null)
            {
                error = "That file doesn't contain ArenaDesktop settings.";
                return false;
            }
            settings = parsed.Sanitized();
            settings.SchemaVersion = SettingsMigrations.CurrentSchema;
            return true;
        }
        catch (Exception)
        {
            error = "That file couldn't be read as ArenaDesktop settings (it may be damaged or from another app).";
            return false;
        }
    }
}

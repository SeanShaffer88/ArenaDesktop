using System.Windows.Threading;
using ArenaDesktop.Core;
using Forms = System.Windows.Forms;

namespace ArenaDesktop;

/// <summary>
/// The tray icon and everything that hangs off it: the context menu
/// (v0.8.0/S4 #32 — complete enough to run the app hidden: window,
/// downloads, settings, profiles, status, exit), the balloons, the
/// composed icon (profile tint #37 + attention badge #31), single- vs
/// double-click restore (#36), and the suspend timer that puts the
/// WebView2 renderer to sleep after the window has been hidden for the
/// configured timeout (#34), skipping while downloads run or a
/// microphone session may be live (#35). The WebView2 operations
/// themselves stay with the window and arrive as delegates.
/// </summary>
public sealed class TrayController : IDisposable
{
    // How often a blocked suspend (download / possible voice session)
    // re-checks — long enough to be free, short enough to still save
    // memory once the block clears.
    private static readonly TimeSpan BlockedRecheck = TimeSpan.FromMinutes(2);

    private readonly DiagnosticLog _log;
    private readonly Dispatcher _dispatcher;
    private readonly Action _showWindow;
    private readonly Action _reload;
    private readonly Action _exitApp;
    private readonly Func<bool> _suspendEnabled;
    private readonly Func<bool> _webReady;
    private readonly Func<bool> _downloadActive;
    private readonly Func<Task<bool>> _trySuspendAsync;
    private readonly Func<bool> _resume;
    private readonly Func<IReadOnlyList<AccountProfile>> _profiles;
    private readonly Func<string> _activeProfileId;
    private readonly Action<string> _switchProfile;
    private readonly Action _openDownloads;
    private readonly Action _openSettings;
    private readonly Action _openNewWindow;
    private readonly Action<string> _openDownloadFile;
    private readonly Func<IReadOnlyList<DownloadRecord>> _recentDownloads;
    private readonly Func<SuspendTimeout> _suspendTimeout;
    private readonly Func<bool> _microphoneGranted;
    private readonly Func<bool> _singleClickRestore;
    private readonly Func<NotificationSuppression> _notificationGate;
    // App lock (S7 #64): while locked the menu must not leak page
    // titles, unread counts, or download names, and its window actions
    // stay disabled (Open still routes — the window answers with the
    // lock screen). All three are optional: no lock delegates, no lock UI.
    private readonly Func<bool>? _isLocked;
    private readonly Func<bool>? _lockConfigured;
    private readonly Action? _lockNow;
    // Quick ask (S11 #97): optional like the lock delegates.
    private readonly Action? _quickDictate;
    // Arena modes (ArenaDesktop v0.1.0): optional like Quick ask.
    private readonly Action<string>? _openArenaMode;
    // Favorite modes (v0.3.0): the live favorite-id list, read on
    // every menu open like the profiles/downloads delegates.
    private readonly Func<IReadOnlyList<string>>? _favoriteModeIds;
    // Battle Lab (v0.2.0): optional like Quick ask.
    private readonly Action? _openBattleLab;
    // Prompt pad (v0.9.0): optional like the rest of the tool windows.
    private readonly Action? _openPromptPad;
    private Forms.ToolStripMenuItem? _promptPadItem;
    private readonly Action? _openCommandPalette;
    private readonly Func<bool>? _simpleMode;
    private Forms.ContextMenuStrip? _menu;
    private Forms.ToolStripMenuItem? _exitItem;
    private Forms.ToolStripMenuItem? _commandPaletteItem;
    private Forms.ToolStripMenuItem? _battleLabItem;
    private Forms.ToolStripMenuItem? _modesItem;
    private Forms.ToolStripMenuItem? _favoritesItem;

    private Forms.NotifyIcon? _icon;
    private Forms.ToolStripMenuItem? _openItem;
    private Forms.ToolStripMenuItem? _dictateItem;
    private Forms.ToolStripMenuItem? _newWindowItem;
    private Forms.ToolStripMenuItem? _reloadItem;
    private Forms.ToolStripMenuItem? _settingsItem;
    private Forms.ToolStripMenuItem? _lockItem;
    private Forms.ToolStripMenuItem? _switchItem;
    private Forms.ToolStripMenuItem? _downloadsItem;
    private Forms.ToolStripMenuItem? _statusItem;
    private bool _locked;
    private DispatcherTimer? _suspendTimer;
    private DispatcherTimer? _clickTimer;
    private bool _hidden;
    private bool _suspended;
    private bool _balloonShown;
    private bool _micBlockLogged;

    // Icon composition (S4 #31/#37): the extracted app icon plus the
    // Core-planned overlays, painted by TrayIconRenderer.
    private System.Drawing.Icon? _baseIcon;
    private System.Drawing.Icon? _composedIcon;
    private string _baseText = "ArenaDesktop";
    private string? _profileColorHex;
    private AttentionSignal _attention = AttentionSignal.None;

    public TrayController(
        DiagnosticLog log,
        Dispatcher dispatcher,
        Action showWindow,
        Action reload,
        Action exitApp,
        Func<bool> suspendEnabled,
        Func<bool> webReady,
        Func<bool> downloadActive,
        Func<Task<bool>> trySuspendAsync,
        Func<bool> resume,
        Func<IReadOnlyList<AccountProfile>> profiles,
        Func<string> activeProfileId,
        Action<string> switchProfile,
        Action openDownloads,
        Action openSettings,
        Action openNewWindow,
        Action<string> openDownloadFile,
        Func<IReadOnlyList<DownloadRecord>> recentDownloads,
        Func<SuspendTimeout> suspendTimeout,
        Func<bool> microphoneGranted,
        Func<bool> singleClickRestore,
        Func<NotificationSuppression> notificationGate,
        Func<bool>? isLocked = null,
        Func<bool>? lockConfigured = null,
        Action? lockNow = null,
        Action? quickDictate = null,
        Action<string>? openArenaMode = null,
        Action? openBattleLab = null,
        Func<IReadOnlyList<string>>? favoriteModeIds = null,
        Action? openPromptPad = null,
        Action? openCommandPalette = null,
        Func<bool>? simpleMode = null)
    {
        _log = log;
        _dispatcher = dispatcher;
        _showWindow = showWindow;
        _reload = reload;
        _exitApp = exitApp;
        _suspendEnabled = suspendEnabled;
        _webReady = webReady;
        _downloadActive = downloadActive;
        _trySuspendAsync = trySuspendAsync;
        _resume = resume;
        _profiles = profiles;
        _activeProfileId = activeProfileId;
        _switchProfile = switchProfile;
        _openDownloads = openDownloads;
        _openSettings = openSettings;
        _openNewWindow = openNewWindow;
        _openDownloadFile = openDownloadFile;
        _recentDownloads = recentDownloads;
        _suspendTimeout = suspendTimeout;
        _microphoneGranted = microphoneGranted;
        _singleClickRestore = singleClickRestore;
        _notificationGate = notificationGate;
        _isLocked = isLocked;
        _lockConfigured = lockConfigured;
        _lockNow = lockNow;
        _quickDictate = quickDictate;
        _openArenaMode = openArenaMode;
        _openBattleLab = openBattleLab;
        _openPromptPad = openPromptPad;
        _openCommandPalette = openCommandPalette;
        _simpleMode = simpleMode;
        _favoriteModeIds = favoriteModeIds;
    }

    public bool IsSuspended => _suspended;

    /// <summary>Create the icon. Failure is logged, never fatal — the window must still start.</summary>
    public void Build()
    {
        try
        {
            _baseIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "")
                       ?? System.Drawing.SystemIcons.Application;
            _icon = new Forms.NotifyIcon
            {
                Text = _baseText,
                Visible = true,
                Icon = _baseIcon,
            };
            var menu = new Forms.ContextMenuStrip();
            _menu = menu;
            _openItem = new Forms.ToolStripMenuItem(Strings.Get("Open_Arena"));
            _openItem.Click += (_, _) => _dispatcher.Invoke(_showWindow);
            menu.Items.Add(_openItem);
            // Quick ask (S11 #97): one click to a window whose
            // page has focus, ready to type. Gated
            // while locked like the other content actions (its
            // handler answers with the lock screen too, belt and
            // braces — a voice session is content).
            if (_quickDictate is not null)
            {
                _dictateItem = new Forms.ToolStripMenuItem(Strings.Get("Quick_ask"));
                _dictateItem.Click += (_, _) => _dispatcher.Invoke(_quickDictate);
                menu.Items.Add(_dictateItem);
            }
            // Arena modes: one submenu, rebuilt from Core's registry
            // (favorites first — see RebuildModesMenu).
            if (_openArenaMode is not null)
            {
                _modesItem = new Forms.ToolStripMenuItem(Strings.Get("Arena_modes"));
                RebuildModesMenu();
                menu.Items.Add(_modesItem);
                // Favorite modes: a second submenu holding ONLY the
                // favorites, so a favorite is never more than two
                // clicks away even though the full list lives next
                // door. Same delegate, same dispatch (see
                // RebuildFavoritesMenu).
                _favoritesItem = new Forms.ToolStripMenuItem("Favorite modes");
                RebuildFavoritesMenu();
                menu.Items.Add(_favoritesItem);
            }
            _newWindowItem = new Forms.ToolStripMenuItem(Strings.Get("New_window"));
            _newWindowItem.Click += (_, _) => _dispatcher.Invoke(_openNewWindow);
            menu.Items.Add(_newWindowItem);
            _reloadItem = new Forms.ToolStripMenuItem(Strings.Get("Reload"));
            _reloadItem.Click += (_, _) => _dispatcher.Invoke(_reload);
            menu.Items.Add(_reloadItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            // Downloads (S4 #32): the window action plus the newest
            // completed files, rebuilt on every open.
            _downloadsItem = new Forms.ToolStripMenuItem(Strings.Get("Downloads"));
            menu.Items.Add(_downloadsItem);
            // Battle Lab (v0.2.0): present only when the shell wired it.
            if (_openBattleLab is not null)
            {
                // v0.8.0: the Lab is a pane in the main window, not a
                // dialog — no ellipsis, and the tray always shows it
                // rather than toggling what you cannot see from here.
                _battleLabItem = new Forms.ToolStripMenuItem(Strings.Get("Battle_Lab_a59e"));
                _battleLabItem.Click += (_, _) => _dispatcher.Invoke(_openBattleLab);
                menu.Items.Add(_battleLabItem);
            }
            // Prompt pad (v0.9.0): the scratchpad, one click from the tray.
            if (_openPromptPad is not null)
            {
                _promptPadItem = new Forms.ToolStripMenuItem("Prompt pad");
                _promptPadItem.Click += (_, _) => _dispatcher.Invoke(_openPromptPad);
                menu.Items.Add(_promptPadItem);
            }
            // Command palette (v0.10.0): the keyboard launcher, one
            // click from the tray. Everything it lists lives behind the
            // main window, so while locked this item is disabled.
            if (_openCommandPalette is not null)
            {
                _commandPaletteItem = new Forms.ToolStripMenuItem("Command palette");
                _commandPaletteItem.Click += (_, _) => _dispatcher.Invoke(_openCommandPalette);
                menu.Items.Add(_commandPaletteItem);
            }
            _settingsItem = new Forms.ToolStripMenuItem(Strings.Get("Settings"));
            _settingsItem.Click += (_, _) => _dispatcher.Invoke(_openSettings);
            menu.Items.Add(_settingsItem);
            // App lock (S7 #64): visible only while a lock is set and
            // the app isn't already locked (refreshed on every open).
            if (_lockNow is not null)
            {
                _lockItem = new Forms.ToolStripMenuItem(Strings.Get("Lock_now"));
                _lockItem.Click += (_, _) => _dispatcher.Invoke(_lockNow);
                menu.Items.Add(_lockItem);
            }
            // Switch profile (S3 #25): rebuilt on every open so it always
            // reflects the current list/active profile.
            _switchItem = new Forms.ToolStripMenuItem(Strings.Get("Switch_profile"));
            menu.Items.Add(_switchItem);
            // Suspend status (S4 #32): informational, refreshed on open.
            _statusItem = new Forms.ToolStripMenuItem { Enabled = false };
            menu.Items.Add(_statusItem);
            menu.Opening += (_, _) =>
            {
                RebuildDownloadsMenu();
                RebuildSwitchMenu();
                RebuildModesMenu();
                RebuildFavoritesMenu();
                RefreshLockState();
                RefreshStatusItem();
                ApplySimpleModeToMenu();
            };
            menu.Items.Add(new Forms.ToolStripSeparator());
            _exitItem = new Forms.ToolStripMenuItem("Exit");
            _exitItem.Click += (_, _) => _dispatcher.Invoke(_exitApp);
            menu.Items.Add(_exitItem);
            _icon.ContextMenuStrip = menu;
            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left)
                    OnIconLeftClick();
            };
            _icon.DoubleClick += (_, _) =>
            {
                // A double-click always opens — and cancels any pending
                // single-click restore so the window doesn't open twice.
                _clickTimer?.Stop();
                _dispatcher.Invoke(_showWindow);
            };
        }
        catch (Exception ex)
        {
            _log.Warn($"Tray creation failed: {ex.Message}");
            _icon = null;
        }
    }

    /// <summary>
    /// Single-click restore (S4 #36): when the setting is on, a left
    /// click schedules the restore just past the double-click window —
    /// if a second click turns it into a double-click, that handler
    /// cancels the timer and opens immediately. When the setting is
    /// off, clicks do nothing (the double-click handler owns restore),
    /// which is the behavior the app has always had.
    /// </summary>
    private void OnIconLeftClick()
    {
        if (!_singleClickRestore())
            return;
        _clickTimer?.Stop();
        _clickTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Forms.SystemInformation.DoubleClickTime + 80),
        };
        _clickTimer.Tick += (_, _) =>
        {
            _clickTimer?.Stop();
            _dispatcher.Invoke(_showWindow);
        };
        _clickTimer.Start();
    }

    /// <summary>
    /// Simple Mode on the tray menu: Core's policy
    /// (<see cref="SimpleModePolicy.SimpleTrayItemIds"/>) keeps only
    /// Open and Exit; everything else — items and separators alike —
    /// is hidden for this opening. Runs on every menu open like the
    /// other refreshes, so a Settings change applies without a
    /// restart. With no simple-mode delegate wired, nothing changes.
    /// </summary>
    private void ApplySimpleModeToMenu()
    {
        if (_menu is null || _simpleMode is null)
            return;
        var simple = _simpleMode();
        foreach (Forms.ToolStripItem item in _menu.Items)
        {
            // The lock item's visibility in the full menu belongs to
            // RefreshLockState (it appears only when a lock exists and
            // isn't engaged) — Simple Mode may hide it, never show it.
            if (!simple && ReferenceEquals(item, _lockItem))
                continue;
            item.Visible = SimpleModePolicy.IsTrayItemVisible(TrayItemId(item), simple);
        }
    }

    /// <summary>The Core policy id for one tray menu item, matched by the reference the Build method kept. Separators and anything unrecognised map to null, which Simple Mode hides and the full menu shows.</summary>
    private string? TrayItemId(Forms.ToolStripItem item)
    {
        if (ReferenceEquals(item, _openItem)) return "open";
        if (ReferenceEquals(item, _dictateItem)) return "quick-ask";
        if (ReferenceEquals(item, _modesItem)) return "modes";
        if (ReferenceEquals(item, _favoritesItem)) return "favorite-modes";
        if (ReferenceEquals(item, _newWindowItem)) return "new-window";
        if (ReferenceEquals(item, _reloadItem)) return "reload";
        if (ReferenceEquals(item, _downloadsItem)) return "downloads";
        if (ReferenceEquals(item, _battleLabItem)) return "battle-lab";
        if (ReferenceEquals(item, _promptPadItem)) return "prompt-pad";
        if (ReferenceEquals(item, _commandPaletteItem)) return "command-palette";
        if (ReferenceEquals(item, _settingsItem)) return "settings";
        if (ReferenceEquals(item, _lockItem)) return "lock";
        if (ReferenceEquals(item, _switchItem)) return "switch-profile";
        if (ReferenceEquals(item, _statusItem)) return "status";
        if (ReferenceEquals(item, _exitItem)) return "exit";
        return null;
    }

    /// <summary>
    /// (Re)build the Arena modes submenu (v0.3.0): the user's
    /// favorite modes first — starred, in their order, with one
    /// separator before the rest — then the remaining modes in
    /// registry order. No favorites = the registry order the menu
    /// has always had, with no separator. Runs at Build and on every
    /// menu open (like the downloads/profile rebuilds), so a Settings
    /// change shows up without a restart.
    /// </summary>
    private void RebuildModesMenu()
    {
        if (_modesItem is null || _openArenaMode is null)
            return;
        while (_modesItem.DropDownItems.Count > 0)
        {
            var old = _modesItem.DropDownItems[0];
            _modesItem.DropDownItems.RemoveAt(0);
            old.Dispose();
        }
        var favorites = FavoriteModes.Sanitize(_favoriteModeIds?.Invoke());
        var favoriteSet = new HashSet<string>(favorites);
        var separatorAdded = false;
        foreach (var mode in FavoriteModes.Ordered(favorites))
        {
            var isFavorite = favoriteSet.Contains(mode.Id);
            if (!isFavorite && favorites.Count > 0 && !separatorAdded)
            {
                _modesItem.DropDownItems.Add(new Forms.ToolStripSeparator());
                separatorAdded = true;
            }
            var modeId = mode.Id;
            var item = new Forms.ToolStripMenuItem(isFavorite ? $"★ {Strings.Core($"mode.{mode.Id}.label")}" : Strings.Core($"mode.{mode.Id}.label"));
            item.Click += (_, _) => _dispatcher.Invoke(() => _openArenaMode(modeId));
            _modesItem.DropDownItems.Add(item);
        }
    }

    /// <summary>
    /// (Re)build the Favorite modes submenu: one item per favorite,
    /// in the user's order, and nothing else. Clicking one switches
    /// mode through the very same delegate the Arena modes submenu
    /// uses — the main window's NavigateArenaMode, the dispatch the
    /// window's own mode jumps, the keyboard shortcuts and the
    /// arenadesktop:// links all share. With no favorites set, the
    /// submenu holds a single disabled "No favorites yet" item, so
    /// the menu's shape is stable and the feature is discoverable.
    /// Runs at Build and on every menu open (like the other
    /// rebuilds), so a Settings change shows up without a restart.
    /// </summary>
    private void RebuildFavoritesMenu()
    {
        if (_favoritesItem is null || _openArenaMode is null)
            return;
        while (_favoritesItem.DropDownItems.Count > 0)
        {
            var old = _favoritesItem.DropDownItems[0];
            _favoritesItem.DropDownItems.RemoveAt(0);
            old.Dispose();
        }
        var favorites = FavoriteModes.Sanitize(_favoriteModeIds?.Invoke());
        if (favorites.Count == 0)
        {
            _favoritesItem.DropDownItems.Add(
                new Forms.ToolStripMenuItem("No favorites yet") { Enabled = false });
            return;
        }
        foreach (var favoriteId in favorites)
        {
            if (!ArenaModes.TryGet(favoriteId, out var mode))
                continue;
            var modeId = mode.Id;
            var item = new Forms.ToolStripMenuItem(mode.Label);
            item.Click += (_, _) => _dispatcher.Invoke(() => _openArenaMode(modeId));
            _favoritesItem.DropDownItems.Add(item);
        }
    }

    // ───────────────────────── app lock (S7 #64) ─────────────────────────

    /// <summary>
    /// Push the lock state in (the main window owns it): while locked
    /// the tooltip goes plain, the attention badge/suffix clear, and
    /// the menu gates itself on open. Downloads already in flight are
    /// untouched — the lock gates surfaces, not the engine.
    /// </summary>
    public void SetLocked(bool locked)
    {
        _locked = locked;
        if (locked)
        {
            _attention = AttentionSignal.None;
            RefreshIcon();
        }
        ApplyText();
    }

    /// <summary>Re-read the lock delegates and gate the menu (runs on every menu open, after the rebuilds it overrides).</summary>
    private void RefreshLockState()
    {
        var locked = _isLocked?.Invoke() ?? false;
        if (locked != _locked)
            SetLocked(locked);
        if (_lockItem is not null)
            _lockItem.Visible = (_lockConfigured?.Invoke() ?? false) && !locked;
        // While locked: nothing that names content or opens a surface
        // stays enabled. Strings.Get("Open_Arena") remains — the main window
        // answers it with the lock screen. Exit always remains. The
        // switch item's enabled state is the switch rebuild's business
        // except while locked, where it is forced off.
        if (_newWindowItem is not null) _newWindowItem.Enabled = !locked;
        if (_dictateItem is not null) _dictateItem.Enabled = !locked;
        if (_promptPadItem is not null) _promptPadItem.Enabled = !locked;
        if (_commandPaletteItem is not null) _commandPaletteItem.Enabled = !locked;
        if (_reloadItem is not null) _reloadItem.Enabled = !locked;
        if (_downloadsItem is not null) _downloadsItem.Enabled = !locked;
        if (_settingsItem is not null) _settingsItem.Enabled = !locked;
        if (locked && _switchItem is not null) _switchItem.Enabled = false;
    }

    /// <summary>
    /// Rebuild the Downloads submenu (S4 #32): open the manager, then
    /// the newest completed downloads (click = open the file). Failed
    /// records aren't offered — there may be no file to open.
    /// </summary>
    private void RebuildDownloadsMenu()
    {
        if (_downloadsItem is null)
            return;
        try
        {
            foreach (Forms.ToolStripItem old in _downloadsItem.DropDownItems)
                old.Dispose();
            _downloadsItem.DropDownItems.Clear();

            if (_locked)
            {
                // File names are content — behind the lock they don't
                // appear even in a disabled submenu's items.
                _downloadsItem.DropDownItems.Add(
                    new Forms.ToolStripMenuItem(Strings.Get("Locked")) { Enabled = false });
                return;
            }

            _downloadsItem.DropDownItems.Add(Strings.Get("Open_Downloads_window"), null,
                (_, _) => _dispatcher.Invoke(_openDownloads));

            var recent = _recentDownloads()
                .Where(r => r.State == DownloadRecordState.Completed)
                .Take(5)
                .ToList();
            if (recent.Count == 0)
            {
                _downloadsItem.DropDownItems.Add(new Forms.ToolStripMenuItem(Strings.Get("No_downloads_yet")) { Enabled = false });
                return;
            }
            _downloadsItem.DropDownItems.Add(new Forms.ToolStripSeparator());
            foreach (var record in recent)
            {
                var path = record.FullPath;
                var item = new Forms.ToolStripMenuItem(record.FileName)
                {
                    ToolTipText = path,
                };
                item.Click += (_, _) => _dispatcher.Invoke(() => _openDownloadFile(path));
                _downloadsItem.DropDownItems.Add(item);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Tray downloads menu failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Rebuild the Switch-profile submenu (S3 #25): one item per profile,
    /// the active one checked and disabled, a real color swatch as the
    /// item image where the profile has an accent color. The switch
    /// itself is the main window's restart flow, via the delegate.
    /// </summary>
    private void RebuildSwitchMenu()
    {
        if (_switchItem is null)
            return;
        try
        {
            foreach (Forms.ToolStripItem old in _switchItem.DropDownItems)
            {
                old.Image?.Dispose();
                old.Dispose();
            }
            _switchItem.DropDownItems.Clear();

            var profiles = _profiles();
            var activeId = _activeProfileId();
            _switchItem.Enabled = profiles.Count > 1;
            foreach (var p in profiles)
            {
                var id = p.Id;
                var item = new Forms.ToolStripMenuItem(Profiles.MenuLabel(p))
                {
                    Checked = id == activeId,
                    Enabled = id != activeId,
                };
                if (ProfileColors.HexFor(p.DisplayColor) is { } hex)
                    item.Image = ColorSwatch(hex);
                item.Click += (_, _) => _dispatcher.Invoke(() => _switchProfile(id));
                _switchItem.DropDownItems.Add(item);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Tray switch-profile menu failed: {ex.Message}");
        }
    }

    private void RefreshStatusItem()
    {
        if (_statusItem is null)
            return;
        _statusItem.Text = _locked
            ? Strings.Get("Locked_open_Arena_to_unlock")
            : TrayStatusText.SuspendLine(
                _hidden, _suspended, _suspendEnabled(), _suspendTimeout());
    }

    private static System.Drawing.Bitmap ColorSwatch(string hex)
    {
        var bmp = new System.Drawing.Bitmap(12, 12);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var brush = new System.Drawing.SolidBrush(System.Drawing.ColorTranslator.FromHtml(hex));
        g.FillEllipse(brush, 1, 1, 10, 10);
        return bmp;
    }

    // ───────────────────────── notifications (S4 #38) ─────────────────────────

    /// <summary>
    /// The quiet-hours gate every tray surface passes through: a
    /// suppression is always logged with its reason (never silent).
    /// </summary>
    private static string NotificationReason(NotificationSuppression suppression) => suppression switch
    {
        NotificationSuppression.WindowsDoNotDisturb => Strings.Core("notification.reason.do-not-disturb"),
        NotificationSuppression.QuietHours => Strings.Core("notification.reason.quiet-hours"),
        _ => "",
    };

    private bool NotificationAllowed(string what)
    {
        var suppression = _notificationGate();
        if (suppression == NotificationSuppression.None)
            return true;
        _log.Info($"{what} not shown: {NotificationPolicy.ReasonText(suppression)}");
        return false;
    }

    /// <summary>
    /// Download-complete balloon (S2 #18; enhancement pack): shown only
    /// when the caller has checked the opt-in setting and that the
    /// window is hidden, and quiet hours (S4 #38) allow it. The title
    /// names the file and the body says its size and where it landed —
    /// both composed in Core (<see cref="DownloadNotificationText"/>)
    /// so the wiring stays testable. No sound (NotifyIcon balloons are
    /// silent unless the app asks otherwise — it doesn't), and a
    /// failure here is cosmetic.
    /// </summary>
    public void ShowDownloadComplete(string title, string body)
    {
        try
        {
            if (_icon is null) return;
            if (!NotificationAllowed("Download-complete balloon"))
                return;
            _icon.BalloonTipTitle = title;
            _icon.BalloonTipText = body;
            _icon.ShowBalloonTip(4000);
        }
        catch (Exception ex)
        {
            _log.Warn($"Download-complete balloon failed: {ex.Message}");
        }
    }

    /// <summary>
    /// A general notification-centre balloon (completeness slice D3):
    /// same quiet gate and mechanics as the download balloon; the
    /// centre's store is the durable record, this is the glance.
    /// </summary>
    public void ShowNotification(string title, string body) => ShowDownloadComplete(title, body);

    /// <summary>
    /// The Settings test notification (S10 #92): shown even when the
    /// quiet-hours gate would hold back an AUTOMATIC balloon — a test
    /// the user explicitly asked for that silently does nothing
    /// teaches nothing — and the current suppression is returned so
    /// the caller can SAY that automatic notifications are being held
    /// back right now (see Core's GuidedSelfTests.NotificationLine).
    /// </summary>
    public (NotificationSuppression Suppression, bool Shown) ShowTestNotification()
    {
        var suppression = _notificationGate();
        try
        {
            if (_icon is null)
                return (suppression, false);
            _icon.BalloonTipTitle = Strings.Get("ArenaDesktop_test_notification");
            _icon.BalloonTipText = Strings.Get("This_is_the_test_notification_you");
            _icon.ShowBalloonTip(4000);
            _log.Info(suppression == NotificationSuppression.None
                ? Strings.Get("Test_notification_shown_asked_for_in")
                : Strings.Format("Test_notification_shown_asked_for_in", NotificationReason(suppression)));
            return (suppression, true);
        }
        catch (Exception ex)
        {
            _log.Warn($"Test notification failed: {ex.Message}");
            return (suppression, false);
        }
    }

    // ───────────────────────── icon composition (S4 #31/#37) ─────────────────────────

    /// <summary>Tray tooltip base text (the profile indicator when several profiles exist); the attention suffix is composed in.</summary>
    public void SetText(string text)
    {
        _baseText = text;
        ApplyText();
    }

    /// <summary>The active profile's accent color (S4 #37): repaint the tray icon with its dot. Null key = no dot.</summary>
    public void SetProfileColor(string? colorKey)
    {
        var hex = ProfileColors.HexFor(colorKey);
        if (hex == _profileColorHex)
            return;
        _profileColorHex = hex;
        RefreshIcon();
    }

    /// <summary>
    /// The page's attention signal (S4 #31): repaint the tray icon with
    /// (or without) the badge and refresh the tooltip suffix. Driven by
    /// the main window's title watcher — the tray never invents state.
    /// </summary>
    public void SetAttention(AttentionSignal signal)
    {
        // S7 #64: while locked, attention never reaches the tray — no
        // unread-count suffix, no badge (the count is content).
        if (_locked)
            signal = AttentionSignal.None;
        if (signal == _attention)
            return;
        _attention = signal;
        RefreshIcon();
        ApplyText();
    }

    private void ApplyText()
    {
        if (_icon is not null)
            _icon.Text = _locked
                ? Strings.Get("ArenaDesktop_locked")
                : _baseText + TrayIconPlanner.TooltipSuffix(_attention);
    }

    private void RefreshIcon()
    {
        if (_icon is null || _baseIcon is null)
            return;
        try
        {
            var plan = TrayIconPlanner.Plan(_profileColorHex is not null, _attention);
            if (!plan.ShowProfileDot && !plan.ShowBadge)
            {
                _icon.Icon = _baseIcon;
                _composedIcon?.Dispose();
                _composedIcon = null;
                return;
            }
            var composed = TrayIconRenderer.Compose(_baseIcon, plan, _profileColorHex);
            var old = _composedIcon;
            _icon.Icon = composed;
            _composedIcon = composed;
            old?.Dispose();
        }
        catch (Exception ex)
        {
            _log.Warn($"Tray icon compose failed: {ex.Message}");
        }
    }

    /// <summary>The window was hidden to the tray: maybe show the balloon once, and arm the suspend timer.</summary>
    public void OnHidden(bool showBalloon)
    {
        _hidden = true;
        _micBlockLogged = false;
        ArmSuspendTimer();
        if (showBalloon && !_balloonShown && _icon is not null
            && NotificationAllowed("First-hide balloon"))
        {
            _balloonShown = true;
            _icon.BalloonTipTitle = Strings.Get("ArenaDesktop_is_still_running");
            _icon.BalloonTipText = _singleClickRestore()
                ? Strings.Get("Arena_keeps_working_in_the_cloud")
                : Strings.Get("Arena_keeps_working_in_the_cloud_9540");
            _icon.ShowBalloonTip(4000);
        }
    }

    /// <summary>The window is back: stop any pending suspend and wake the renderer if it slept.</summary>
    public void OnShown()
    {
        _hidden = false;
        _suspendTimer?.Stop();
        if (_suspended && _resume())
            _suspended = false;
    }

    /// <summary>Settings turned tray suspend off: drop any pending timer.</summary>
    public void CancelPendingSuspend() => _suspendTimer?.Stop();

    private void ArmSuspendTimer()
    {
        if (!_webReady() || _suspended)
            return;
        // Disabled / Never: no timer at all (S4 #34). The tick handler
        // re-decides anyway, so a setting changed mid-hide still wins.
        var decision = SuspendPolicy.Decide(
            _suspendEnabled(), _suspendTimeout(), _downloadActive(), _microphoneGranted());
        if (decision is SuspendDecision.Disabled or SuspendDecision.NeverSuspend)
            return;
        if (SuspendTimeouts.Delay(_suspendTimeout()) is not { } delay)
            return;
        _suspendTimer?.Stop();
        _suspendTimer = new DispatcherTimer { Interval = delay };
        _suspendTimer.Tick += OnSuspendTimerTick;
        _suspendTimer.Start();
    }

    private async void OnSuspendTimerTick(object? sender, EventArgs e)
    {
        _suspendTimer?.Stop();
        if (!_hidden || !_webReady() || _suspended)
            return;
        switch (SuspendPolicy.Decide(
                    _suspendEnabled(), _suspendTimeout(), _downloadActive(), _microphoneGranted()))
        {
            case SuspendDecision.SuspendNow:
                _suspended = await _trySuspendAsync();
                break;
            case SuspendDecision.BlockedByDownload:
                // Never sleep mid-download; check again shortly.
                RearmBlockedRecheck();
                break;
            case SuspendDecision.BlockedByMicrophone:
                // S4 #35: the mic was granted this session, so a voice
                // session may be live — don't risk suspending under it.
                // Logged once per hide, not on every recheck.
                if (!_micBlockLogged)
                {
                    _micBlockLogged = true;
                    _log.Info("Tray suspend skipped: the microphone was granted to Arena this session, so a voice session may be active");
                }
                RearmBlockedRecheck();
                break;
            // Disabled / NeverSuspend: the setting changed while the
            // timer was armed — let the timer die.
        }
    }

    private void RearmBlockedRecheck()
    {
        _suspendTimer = new DispatcherTimer { Interval = BlockedRecheck };
        _suspendTimer.Tick += OnSuspendTimerTick;
        _suspendTimer.Start();
    }

    public void Dispose()
    {
        _suspendTimer?.Stop();
        _clickTimer?.Stop();
        _icon?.Dispose();
        _icon = null;
        _composedIcon?.Dispose();
        _composedIcon = null;
        _baseIcon?.Dispose();
        _baseIcon = null;
    }
}

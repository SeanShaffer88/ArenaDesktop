using System.Windows;
using System.Windows.Input;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// MainWindow, command-dispatch half (Phase 3 split): the shell side of
/// Core's <see cref="ShortcutCatalog"/>. The catalog is the registry —
/// which commands exist, their titles, gestures, and categories, plus
/// lookup/filter/gesture-resolution logic, all headless-tested in Core.
/// This file keeps only what cannot leave the shell: a delegate map
/// from catalog id to the window method that performs the command, and
/// the WPF key-event translation that feeds it. A Core drift-guard test
/// pins that the ids registered here and the catalog ids are the same
/// set, so the Shortcuts window can never promise a key the shell does
/// not run, or the reverse.
/// </summary>
public partial class MainWindow
{
    private IReadOnlyDictionary<string, Action>? _commandDelegates;

    /// <summary>The delegate map, built once: catalog id → shell action.</summary>
    private IReadOnlyDictionary<string, Action> CommandDelegates =>
        _commandDelegates ??= BuildCommandDelegates();

    private IReadOnlyDictionary<string, Action> BuildCommandDelegates()
    {
        var map = new Dictionary<string, Action>
        {
            [ShortcutCatalog.SettingsId] = () => OnSettings(this, new RoutedEventArgs()),
            [ShortcutCatalog.DownloadsId] = () => OnDownloads(this, new RoutedEventArgs()),
            [ShortcutCatalog.HomeId] = () => OnHome(this, new RoutedEventArgs()),
            ["find"] = ShowFindBar,
            ["shortcuts"] = () => OnShortcuts(this, new RoutedEventArgs()),
            ["print"] = () => OnPrint(this, new RoutedEventArgs()),
            ["reload"] = () => OnReload(this, new RoutedEventArgs()),
            ["restore-closed"] = () => OnRestoreClosedPage(this, new RoutedEventArgs()),
            ["back"] = () => OnBack(this, new RoutedEventArgs()),
            ["forward"] = () => OnForward(this, new RoutedEventArgs()),
            ["zoom-in"] = () => OnZoomIn(this, new RoutedEventArgs()),
            ["zoom-out"] = () => OnZoomOut(this, new RoutedEventArgs()),
            ["zoom-reset"] = () => { if (_webReady) Browser.ZoomFactor = 1.0; },
            ["focus-mode"] = () => SetFocusMode(!_focusMode),
            ["fullscreen"] = () => SetFullScreen(!_isFullScreen),
            ["escape"] = HandleEscapeCommand,
        };
        // Arena modes: one delegate per mode in Core's mode catalog,
        // under the shortcut catalog's "mode-<id>" ids.
        foreach (var mode in ArenaModes.All)
            map[$"mode-{mode.Id}"] = () => NavigateArenaMode(mode.Id);
        return map;
    }

    /// <summary>Run the command registered under a catalog id; an unknown id does nothing.</summary>
    private void ExecuteCommand(string id)
    {
        if (CommandDelegates.TryGetValue(id, out var action))
            action();
    }

    /// <summary>
    /// The Escape command is contextual, in the order the key handler
    /// has always applied it: close the find bar first, then leave
    /// focus mode, then leave full screen.
    /// </summary>
    private void HandleEscapeCommand()
    {
        if (FindBar.Visibility == Visibility.Visible)
            CloseFindBar();
        else if (_focusMode)
            SetFocusMode(false);
        else if (_isFullScreen)
            SetFullScreen(false);
    }

    /// <summary>
    /// Run a remappable action (S6 #53): Core's registry resolves the
    /// pressed gesture against the actions' effective gestures (the
    /// user's override or the default), and the delegate map runs it.
    /// </summary>
    private bool TryRemappedShortcut(Key key, ModifierKeys modifiers)
    {
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
            return false;
        var gesture = new ShortcutGesture(ToGestureModifiers(modifiers), key.ToString());
        var action = ShortcutCatalog.ResolveGesture(gesture, _settings.ShortcutOverrides);
        if (action is not { Remappable: true })
            return false;
        ExecuteCommand(action.Id);
        return true;
    }

    private static GestureModifiers ToGestureModifiers(ModifierKeys modifiers)
    {
        var result = GestureModifiers.None;
        if (modifiers.HasFlag(ModifierKeys.Control)) result |= GestureModifiers.Control;
        if (modifiers.HasFlag(ModifierKeys.Alt)) result |= GestureModifiers.Alt;
        if (modifiers.HasFlag(ModifierKeys.Shift)) result |= GestureModifiers.Shift;
        return result;
    }

    // Fixed Ctrl+key bindings, translated from WPF keys to catalog ids.
    // The numpad aliases (Add / Subtract / NumPad0) are shell-only
    // extras on the same commands, as they have always been.
    private static readonly IReadOnlyDictionary<Key, string> CtrlKeyCommands =
        new Dictionary<Key, string>
        {
            [Key.R] = "reload",
            [Key.F] = "find",
            [Key.P] = "print",
            [Key.OemQuestion] = "shortcuts",
            [Key.D1] = "mode-battle",
            [Key.D2] = "mode-direct",
            [Key.D3] = "mode-side-by-side",
            [Key.D4] = "mode-leaderboard",
            [Key.D5] = "mode-agent",
            [Key.D6] = "mode-image",
            [Key.D7] = "mode-code",
            [Key.D8] = "mode-video",
            [Key.D9] = "mode-search",
            [Key.OemPlus] = "zoom-in",
            [Key.Add] = "zoom-in",
            [Key.OemMinus] = "zoom-out",
            [Key.Subtract] = "zoom-out",
            [Key.D0] = "zoom-reset",
            [Key.NumPad0] = "zoom-reset",
        };

    // ───────────────────────── keyboard & full screen ─────────────────────────

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (FindBar.Visibility == Visibility.Visible || _focusMode || _isFullScreen))
        {
            ExecuteCommand("escape");
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F8)
        {
            ExecuteCommand("focus-mode");
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F11)
        {
            ExecuteCommand("fullscreen");
            e.Handled = true;
            return;
        }
        // S6 #52/#53: normalized key (Alt-held keys arrive as Key.System
        // with the real key in SystemKey) and the remappable actions.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        // "?" alone opens the shortcuts list too — but never while the
        // user is typing (in the page or in a shell text box).
        if (key == Key.OemQuestion && modifiers == ModifierKeys.Shift
            && !Browser.IsKeyboardFocusWithin
            && Keyboard.FocusedElement is not System.Windows.Controls.TextBox)
        {
            OnShortcuts(this, e);
            e.Handled = true;
            return;
        }
        // Remappable actions dispatch on their EFFECTIVE gesture before
        // the fixed bindings. Core guarantees an override can never
        // equal a fixed gesture, so this cannot shadow a built-in; and
        // every effective gesture carries Ctrl or Alt, so plain typing
        // in the find box can't trigger one.
        if (TryRemappedShortcut(key, modifiers))
        {
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            // Ctrl+Shift+T is its own command; plain Ctrl+T is unbound.
            if (e.Key == Key.T)
            {
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    ExecuteCommand("restore-closed");
                    e.Handled = true;
                }
            }
            else if (CtrlKeyCommands.TryGetValue(e.Key, out var id))
            {
                ExecuteCommand(id);
                e.Handled = true;
            }
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            if (e.Key == Key.Left) { ExecuteCommand("back"); e.Handled = true; }
            if (e.Key == Key.Right) { ExecuteCommand("forward"); e.Handled = true; }
        }
        if (e.Key == Key.F5) { ExecuteCommand("reload"); e.Handled = true; }
    }
}

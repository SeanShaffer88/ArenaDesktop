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
///
/// Adaptation (maturity merge onto real v0.22.2): the old split's
/// OnPreviewKeyDown and its CtrlKeyCommands table are NOT carried
/// here — the real tree's key handler in MainWindow.xaml.cs is a
/// superset (Battle Lab pane, command palette, prompt pad, tab keys,
/// F6 focus, status copy) and stays the single dispatch. It calls
/// this file's TryRemappedShortcut, and the delegate map above is
/// kept for ExecuteCommand / remappable-gesture dispatch.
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
            // The five fixed-gesture commands the key handler dispatches
            // itself (F6, Ctrl+Shift+S, Ctrl+Shift+B, Ctrl+Shift+P,
            // Ctrl+K): registered here too so the delegate map covers
            // exactly the Core catalog — the drift guard pins that.
            ["focus-page"] = FocusArenaPage,
            ["status-line"] = CopyStatusLine,
            ["side-pane"] = () => { if (SidePaneShowing) HideSidePane(); else OpenBattleLabPane(); },
            ["prompt-pad"] = OpenPromptPadWindow,
            ["command-palette"] = OpenCommandPaletteWindow,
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

}

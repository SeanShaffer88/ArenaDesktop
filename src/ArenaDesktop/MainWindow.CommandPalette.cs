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
/// MainWindow, command palette half, split out of MainWindow.xaml.cs:
/// the palette window, the availability rule, the argumented queries,
/// and the command dispatch. Pure move from MainWindow.xaml.cs — no
/// logic changed.
/// </summary>
public partial class MainWindow
{
    private void OnCommandPalette(object sender, RoutedEventArgs e) => OpenCommandPaletteWindow();

    /// <summary>
    /// The command palette (v0.10.0). Ctrl+K, the ⋯ menu, the tray,
    /// <c>--palette</c> and an <c>arenadesktop://palette</c> link all land
    /// here. Behind the app lock like every other surface (S7 #64), and it
    /// runs nothing itself: the chosen id comes back and goes through
    /// <see cref="ExecutePaletteCommand"/> once the dialog has closed, so a
    /// command that opens another window cannot do it while this one is
    /// still modal.
    /// </summary>
    public void OpenCommandPaletteWindow()
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        // Simple Mode disables the palette entirely — Ctrl+K, the ⋯
        // menu, the tray, --palette and arenadesktop://palette all
        // land here, so this one check covers every door. Unlike the
        // Lab and the pad there is no status line: the palette is a
        // transient launcher, and silence is the honest "off".
        if (!SimpleModePolicy.AllowsCommandPalette(_settings.SimpleMode))
            return;
        ShowFromTray();
        var dialog = new CommandPaletteWindow(_settings, IsPaletteCommandAvailable, ScriptCommandCatalog.ToPaletteCommands(_settings.ScriptCommands)) { Owner = this };
        dialog.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(dialog);
        // S5: transient shell windows follow the text scale too.
        ShellTextScaling.Apply(dialog, _settings.ShellFontScale);
        // S6 #56: focus returns to the invoker when the palette closes.
        FocusReturn.ShowDialog(dialog);
        if (dialog.SelectedCommandId is { } id)
            ExecutePaletteCommand(id);
    }

    /// <summary>
    /// Run an argumented palette query (v0.14.0). Every branch goes through the
    /// same door the equivalent menu item uses — the zoom goes through the web
    /// view's zoom, the profile through the existing switch-and-restart, the
    /// mode through the mode registry — so the palette is still only a second
    /// way to do things the app already does. The argument is never logged:
    /// "find cables" is the user's text, not the app's business.
    /// </summary>
    private void RunPaletteArgument(PaletteQuery query)
    {
        switch (query.Kind)
        {
            case PaletteArgumentKind.Zoom:
                if (!_webReady)
                {
                    SetStatus("The page isn't ready yet — zoom applies once it has loaded.");
                    return;
                }
                if (!int.TryParse(query.Argument, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var percent))
                    return;
                Browser.ZoomFactor = Math.Clamp(
                    percent / 100.0,
                    ZoomMath.MinFor(_settings.ExtendedZoomRange),
                    ZoomMath.MaxFor(_settings.ExtendedZoomRange));
                SetStatus(ZoomMath.Report(Browser.ZoomFactor, atLimit: false, _settings.ExtendedZoomRange));
                break;
            case PaletteArgumentKind.Find:
                ShowFindBar();
                FindTextBox.Text = query.Argument;
                FindTextBox.SelectAll();
                break;
            case PaletteArgumentKind.Profile:
                // The menu's own path: it clones, flushes and restarts.
                SwitchToProfileFromMenu(query.Argument);
                break;
            case PaletteArgumentKind.Mode:
                NavigateArenaMode(query.Argument);
                break;
            case PaletteArgumentKind.Prompt:
                RunSavedPrompt(query.Argument);
                break;
        }
        _log.Info($"Palette argument: {query.Kind}");
    }

    /// <summary>
    /// Which palette commands apply right now (v0.11.0). Two do not always:
    /// a named zoom level that the active range cannot hold, and "Lock
    /// ArenaDesktop" before there is a lock to open. Hiding them is better
    /// than offering a command whose only outcome is a refusal.
    /// </summary>
    private bool IsPaletteCommandAvailable(PaletteCommand command)
    {
        if (!SimpleModePolicy.AllowsPaletteCommand(command.Id, _settings.SimpleMode))
            return false;
        if (CommandPalette.ZoomPresetFor(command.Id) is { } preset)
            return ZoomPresets.IsAvailable(preset, _settings.ExtendedZoomRange);
        return command.Id switch
        {
            "lock-now" => AppLock.IsLockActive(_settings),
            _ => true,
        };
    }

    /// <summary>
    /// Run one palette command by id. Every branch mirrors a menu item or
    /// a key handler that already existed — the palette is a second door
    /// onto those, never a second implementation, which is why nothing
    /// here reaches the page directly. <c>mode:</c> ids carry the mode to
    /// navigate to. An id nobody recognises is logged and ignored: a
    /// stale catalog entry must not close a window or move the page.
    /// </summary>
    private void ExecutePaletteCommand(string id)
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        // v0.14.0: an argumented palette row ("zoom 125", "find cables",
        // "profile Work", "mode side") — the palette reports an id, this runs it.
        if (PaletteArguments.FromId(id) is { } argumented)
        {
            RunPaletteArgument(argumented);
            return;
        }
        if (id.StartsWith(ScriptCommandCatalog.Prefix, StringComparison.Ordinal))
        {
            RunScriptCommand(id);
            return;
        }
        if (id.StartsWith(CommandPalette.ModePrefix, StringComparison.Ordinal))
        {
            NavigateArenaMode(id[CommandPalette.ModePrefix.Length..]);
            return;
        }
        if (CommandPalette.ZoomPresetFor(id) is { } preset)
        {
            ApplyZoomPreset(preset);
            return;
        }
        switch (id)
        {
            case "settings": OpenSettingsWindow(); break;
            case "downloads": OnDownloads(this, new RoutedEventArgs()); break;
            case "battle-lab-pane":
                if (SidePaneShowing)
                    HideSidePane();
                else
                    OpenBattleLabPane();
                break;
            case "prompt-pad": OpenPromptPadWindow(); break;
            case "battle-next-queue": RunNextQueuedPrompt(); break;
            case "field-pass": OpenFieldPassWindow(); break;
            case "providers": OpenProvidersWindow(); break;
            case "scratch-compare": OpenCompareWindow(); break;
            case "git-panel": OpenGitWindow(); break;
            case "library": OpenLibraryWindow(); break;
            case "notifications": OpenNotificationsWindow(); break;
            case "script-commands": OpenScriptsWindow(); break;
            case "profile-backup": CreateProfileBackup(); break;
            case "profile-restore": RestoreProfileBackup(); break;
            case "terminal": OpenTerminalWindow(); break;
            case "shortcuts": OnShortcuts(this, new RoutedEventArgs()); break;
            case "diagnostics": OnDiagnostics(this, new RoutedEventArgs()); break;
            case "session": OnSessionWindow(this, new RoutedEventArgs()); break;
            case "help": OnHelp(this, new RoutedEventArgs()); break;
            case "check-updates": OnCheckForUpdates(this, new RoutedEventArgs()); break;
            case "focus-mode": SetFocusMode(!_focusMode); break;
            case "always-on-top": OnTogglePin(this, new RoutedEventArgs()); break;
            case "layout-standard": SetShellLayout(ShellLayout.Standard); break;
            case "layout-compact": SetShellLayout(ShellLayout.CompactFocus); break;
            case "layout-left-rail": SetShellLayout(ShellLayout.LeftRail); break;
            case "layout-cycle": CycleShellLayout(); break;
            case "find": ShowFindBar(); break;
            case "back": OnBack(this, new RoutedEventArgs()); break;
            case "forward": OnForward(this, new RoutedEventArgs()); break;
            case "home": OnHome(this, new RoutedEventArgs()); break;
            case "reload": OnReload(this, new RoutedEventArgs()); break;
            case "restore-closed": OnRestoreClosedPage(this, new RoutedEventArgs()); break;
            case "zoom-in": StepZoom(up: true); break;
            case "zoom-out": StepZoom(up: false); break;
            case "print": OnPrint(this, new RoutedEventArgs()); break;
            case "save-as-pdf": OnSaveAsPdf(this, new RoutedEventArgs()); break;
            case "copy-address": OnCopyPageAddress(this, new RoutedEventArgs()); break;
            case "open-in-browser": OnOpenInBrowser(this, new RoutedEventArgs()); break;
            case "open-in-new-window": OnOpenInNewWindow(this, new RoutedEventArgs()); break;
            // v0.11.0: the rest of the ⋯ menu, which the palette had not
            // reached yet.
            case "quick-ask": QuickDictate(); break;
            case "connection-security": OnConnectionSecurity(this, new RoutedEventArgs()); break;
            case "view-log": OnViewLog(this, new RoutedEventArgs()); break;
            case "open-log-folder": OnOpenLogFolder(this, new RoutedEventArgs()); break;
            case "export-support-bundle": OnExportSupportBundle(this, new RoutedEventArgs()); break;
            case "about": OnAbout(this, new RoutedEventArgs()); break;
            case "lock-now": OnLockNow(this, new RoutedEventArgs()); break;
            default:
                _log.Warn($"Palette command '{id}' has no handler — ignoring it");
                break;
        }
    }
}

using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// MainWindow, prompt-pad clipboard half: the opt-in clipboard clear for
/// a pad copy (v0.9.0), split out of MainWindow.xaml.cs.
///
/// Battle Lab arms its own clear, but the pad closes the moment it
/// copies, so the clear is armed HERE, on the window that outlives it —
/// otherwise the opt-in "clear copied prompts" setting would quietly
/// stop applying to pad copies. The mechanism is the shell's one shared
/// <see cref="ClipboardClearPoller"/> (Battle Lab uses the same class);
/// this file keeps only the pad's wording and the lock check. The rules
/// are Core's, not a timer's: nothing runs when the setting is off, and
/// only text this app put there is ever cleared.
/// </summary>
public partial class MainWindow
{
    private ClipboardClearPoller? _padClipboardPoller;

    /// <summary>The pad's poller, built once: pad wording, main-window lock.</summary>
    private ClipboardClearPoller PadClipboardPoller =>
        _padClipboardPoller ??= new ClipboardClearPoller(
            isLocked: () => _isLocked,
            onCleared: () =>
            {
                SetStatus("Copied prompt cleared from the clipboard.");
                _log.Info("Prompt pad: copied prompt cleared from the clipboard on schedule");
            },
            onClearFailed: ex => _log.Warn($"Prompt pad: clipboard clear failed: {ex.Message}"));

    /// <summary>Arm the opt-in clipboard clear for a pad copy (v0.9.0).</summary>
    private void ArmPadClipboardClear(string copiedText) =>
        PadClipboardPoller.Arm(copiedText, _settings.ClipboardClearMinutes);
}

using System.Windows.Threading;
using ArenaDesktop.Core;
using Clipboard = System.Windows.Clipboard;

namespace ArenaDesktop;

/// <summary>
/// The one shared clipboard-clear mechanism for the shell.
///
/// Why a timer at all: Windows offers no "this deadline arrived" event for
/// an app-owned clipboard deadline, and the clipboard itself only raises a
/// change notification — not a time-based one — so a short poll is the
/// substitute. The poll is cheap and bounded: it runs ONLY while a clear
/// is armed (the opt-in setting is off by default, and then no timer ever
/// starts), and it stops the moment the clear fires, expires, or is
/// disarmed. The decision logic is Core's <see cref="ClipboardClearWatch"/>;
/// this class owns only the DispatcherTimer and the real clipboard.
///
/// Both copy surfaces use this class — Battle Lab directly, and the main
/// window for prompt-pad copies (the pad closes the moment it copies, so
/// its clear is armed on the window that outlives it). They pass their own
/// wording in through the callbacks; behaviour, the 5-second interval and
/// the lifecycle are identical by construction.
/// </summary>
internal sealed class ClipboardClearPoller
{
    /// <summary>The tick interval both surfaces have always used.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly ClipboardClearWatch _watch = new();
    private readonly Func<bool> _isLocked;
    private readonly Action _onCleared;
    private readonly Action<Exception> _onClearFailed;
    private DispatcherTimer? _timer;

    /// <param name="isLocked">Lock check, consulted at clear time (never clear behind a lock screen).</param>
    /// <param name="onCleared">Status/log wording for a successful clear, run inside the clear attempt.</param>
    /// <param name="onClearFailed">Warning wording when clearing (or reporting it) throws.</param>
    public ClipboardClearPoller(Func<bool> isLocked, Action onCleared, Action<Exception> onClearFailed)
    {
        _isLocked = isLocked;
        _onCleared = onCleared;
        _onClearFailed = onClearFailed;
    }

    /// <summary>
    /// Arm the opt-in clear for a fresh copy. Nothing runs when the
    /// setting is off — any previous arm is dropped and the timer stops.
    /// </summary>
    public void Arm(string copiedText, int clipboardClearMinutes)
    {
        _timer?.Stop();
        if (!_watch.Arm(copiedText, clipboardClearMinutes, DateTimeOffset.UtcNow))
            return;
        _timer ??= new DispatcherTimer { Interval = PollInterval };
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    /// <summary>Stop polling (the clipboard itself is the user's business after that).</summary>
    public void Stop() => _timer?.Stop();

    private void OnTick(object? sender, EventArgs e)
    {
        string? current = null;
        var readFailed = false;
        try
        {
            current = Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch
        {
            // The clipboard can be held by another app for a moment: try
            // again on the next tick rather than guessing.
            readFailed = true;
        }

        switch (_watch.Evaluate(DateTimeOffset.UtcNow, current, readFailed, _isLocked()))
        {
            case ClipboardClearAction.StopTimer:
                _timer?.Stop();
                break;
            case ClipboardClearAction.Wait:
                break;
            case ClipboardClearAction.ClearClipboard:
                try
                {
                    Clipboard.Clear();
                    _onCleared();
                }
                catch (Exception ex)
                {
                    _onClearFailed(ex);
                }
                _watch.CompleteClear();
                _timer?.Stop();
                break;
        }
    }
}

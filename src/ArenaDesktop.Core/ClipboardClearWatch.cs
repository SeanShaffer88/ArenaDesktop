namespace ArenaDesktop.Core;

/// <summary>What a clipboard-clear watch wants its host to do after one evaluation.</summary>
public enum ClipboardClearAction
{
    /// <summary>Nothing is armed (any more): the host should stop its timer.</summary>
    StopTimer,

    /// <summary>Still waiting — deadline not reached, clipboard unreadable this
    /// time, or the app is locked: leave everything as it is and check again
    /// on the next tick.</summary>
    Wait,

    /// <summary>The deadline has passed and the clipboard still holds exactly
    /// the copied text: the host should clear it, then call
    /// <see cref="ClipboardClearWatch.CompleteClear"/>.</summary>
    ClearClipboard,
}

/// <summary>
/// The state machine behind the opt-in "clear copied prompts" lifetime
/// (see <see cref="ClipboardLifetime"/> for the rules themselves).
///
/// Two shell surfaces used to carry a private copy of this exact logic —
/// the prompt pad's clear, armed on the main window because the pad closes
/// the moment it copies, and Battle Lab's clear, armed on the Lab itself.
/// They differed only in wording and in the pad's extra lock check, so the
/// decision logic now lives here, headless-tested, and the shell keeps a
/// single shared poller (<c>ClipboardClearPoller</c>) that owns the timer
/// and the real clipboard. No Windows APIs in this class: the host reads
/// the clipboard and hands the text in.
/// </summary>
public sealed class ClipboardClearWatch
{
    /// <summary>The text this watch put on the clipboard, or null when disarmed.</summary>
    public string? CopiedText { get; private set; }

    /// <summary>When the copied text should be cleared, or null when disarmed/expired.</summary>
    public DateTimeOffset? ClearAtUtc { get; private set; }

    /// <summary>True while a clear is armed and has not expired.</summary>
    public bool IsArmed => ClearAtUtc is not null;

    /// <summary>
    /// Arm a clear for <paramref name="copiedText"/> using the raw setting
    /// value (sanitized here, exactly as the shell used to). Returns true
    /// when a clear was armed; false means the setting is off and the host
    /// should not run a timer at all.
    /// </summary>
    public bool Arm(string copiedText, int clipboardClearMinutes, DateTimeOffset nowUtc)
    {
        Reset();
        var minutes = ClipboardLifetime.Sanitize(clipboardClearMinutes);
        if (!ClipboardLifetime.ShouldArm(minutes))
            return false;
        CopiedText = copiedText;
        ClearAtUtc = ClipboardLifetime.ClearAt(nowUtc, minutes);
        return ClearAtUtc is not null;
    }

    /// <summary>Disarm without clearing anything (the host stops its timer).</summary>
    public void Reset()
    {
        CopiedText = null;
        ClearAtUtc = null;
    }

    /// <summary>The host cleared the clipboard (or tried to): the watch is done.</summary>
    public void CompleteClear() => Reset();

    /// <summary>
    /// Decide one tick. <paramref name="clipboardText"/> is what the host
    /// just read; <paramref name="clipboardReadFailed"/> says the read threw
    /// (another app held the clipboard — wait for the next tick rather than
    /// guessing); <paramref name="isLocked"/> mirrors the setting's promise
    /// to never clear behind a lock screen.
    /// </summary>
    public ClipboardClearAction Evaluate(
        DateTimeOffset nowUtc, string? clipboardText, bool clipboardReadFailed, bool isLocked = false)
    {
        if (ClearAtUtc is not { } clearAt)
            return ClipboardClearAction.StopTimer;
        if (clipboardReadFailed)
            return ClipboardClearAction.Wait;
        if (!ClipboardLifetime.ShouldClear(nowUtc, clearAt, CopiedText, clipboardText))
        {
            // The deadline passed but the clipboard holds something else:
            // the user's own copy wins, and this watch is over — the host
            // is told to wait this tick and stops on the next one, exactly
            // as the two shell copies behaved.
            if (nowUtc >= clearAt)
                ClearAtUtc = null;
            return ClipboardClearAction.Wait;
        }
        // The setting promises never to clear behind a lock screen.
        if (isLocked)
            return ClipboardClearAction.Wait;
        return ClipboardClearAction.ClearClipboard;
    }
}

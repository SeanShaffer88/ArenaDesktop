namespace ArenaDesktop.Core;

/// <summary>
/// The session log (Phase 5): a per-run trail of what the user DID —
/// window opens, mode jumps, downloads, settings changes — plus the
/// errors that interrupted it, written to <see cref="AppPaths.RunLogPath"/>
/// (run.log beside arenadesktop.log).
///
/// One redactor, two moments: lines are written through
/// <see cref="DiagnosticLog"/>, which redacts every line with
/// <see cref="RedactionAudit.Redact"/> before it reaches disk — the
/// same redactor the log viewer's share-time "copy redacted" uses, so
/// a secret masked at write time is masked identically at share time.
/// Callers pass ids and file names, never page content, prompt text,
/// or URLs; the redactor is the backstop for the day a caller slips.
///
/// Static, following the repo's AuditLog.Record pattern: any surface
/// can record without threading a logger through its constructor.
/// Recording never throws — a full disk must not take the app down.
/// </summary>
public static class SessionLog
{
    private static readonly object Gate = new();
    private static DiagnosticLog? _log;
    private static string? _logPath;

    /// <summary>Record one session event: a short kind ("mode-jump") plus an id-only detail.</summary>
    public static void Record(string path, string kind, string detail = "")
    {
        try
        {
            lock (Gate)
            {
                if (_log is null || !string.Equals(_logPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    _log = new DiagnosticLog(path);
                    _logPath = path;
                }
                _log.Info(detail.Length == 0 ? $"[{kind}]" : $"[{kind}] {detail}");
            }
        }
        catch
        {
            // Recording must never take the app down.
        }
    }
}

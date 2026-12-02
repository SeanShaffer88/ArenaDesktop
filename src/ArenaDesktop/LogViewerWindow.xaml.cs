using System.Diagnostics;
using System.IO;
using System.Windows;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// The in-app log viewer (v0.11.0, S7 #66): a read-only tail of the
/// diagnostic log plus the redaction audit run over exactly what's on
/// screen. The audit is the honest part — the app's logging rules say
/// addresses are host+path only and no tokens are ever written, and
/// this window PROVES it on the real file (or says plainly that it
/// found something, by line number). "Copy redacted log" copies the
/// text with flagged spans removed, so a log can be pasted into a bug
/// report without hand-scrubbing.
/// </summary>
public partial class LogViewerWindow : Window
{
    private string _logText = "";

    public LogViewerWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        Loaded += (_, _) => Reload();
    }

    private void Reload()
    {
        CopyNote.Text = "";
        try
        {
            _logText = File.Exists(AppPaths.LogPath)
                ? File.ReadAllText(AppPaths.LogPath)
                : "";
        }
        catch (Exception ex)
        {
            _logText = "";
            AuditText.Text = Strings.Format("Couldn_t_read_the_log_file", ex.Message, AppPaths.LogPath);
            FindingsText.Text = "";
            LogText.Text = "";
            return;
        }
        if (_logText.Length == 0)
        {
            AuditText.Text = Strings.Get("The_log_is_empty_right_now");
            FindingsText.Text = "";
            LogText.Text = "";
            return;
        }
        LogText.Text = _logText;
        LogText.ScrollToEnd();
        var lineCount = _logText.Split('\n').Length;
        var findings = RedactionAudit.Scan(_logText);
        AuditText.Text = RedactionAudit.Summarize(findings, lineCount);
        FindingsText.Text = findings.Count == 0
            ? ""
            : string.Join("\n", findings.Take(30).Select(f => Strings.Format("Line_arg0_arg1", f.LineNumber, f.Description))) +
              (findings.Count > 30 ? Strings.Format("and_arg0_more", findings.Count - 30) : "");
    }

    private void OnCopyRedacted(object sender, RoutedEventArgs e)
    {
        if (_logText.Length == 0)
            return;
        try
        {
            System.Windows.Clipboard.SetText(RedactionAudit.Redact(_logText));
            CopyNote.Text = Strings.Get("Copied_anything_the_check_flagged_was");
        }
        catch
        {
            CopyNote.Text = Strings.Get("Couldn_t_copy_the_clipboard_is_b26d");
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Reload();

    /// <summary>Copy just the newest error, redacted (S10 #93) — the one line a bug report usually needs.</summary>
    private void OnCopyLastError(object sender, RoutedEventArgs e)
    {
        var last = LogReading.LastError(_logText);
        if (last is null)
        {
            CopyNote.Text = Strings.Get("No_errors_in_the_current_log");
            return;
        }
        try
        {
            System.Windows.Clipboard.SetText(last);
            CopyNote.Text = Strings.Get("Copied_the_most_recent_error_redacted");
        }
        catch
        {
            CopyNote.Text = Strings.Get("Couldn_t_copy_the_clipboard_is_b26d");
        }
    }

    /// <summary>Open the log file itself in the default text editor (S10 #93).</summary>
    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(AppPaths.LogPath))
            {
                CopyNote.Text = Strings.Get("There_s_no_log_file_yet");
                return;
            }
            Process.Start(new ProcessStartInfo(AppPaths.LogPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            CopyNote.Text = Strings.Format("Couldn_t_open_the_log_file", ex.Message, AppPaths.LogPath);
        }
    }
}

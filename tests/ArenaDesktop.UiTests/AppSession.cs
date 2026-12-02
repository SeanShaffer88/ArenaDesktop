using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;
using FlaUI.UIA3;

namespace ArenaDesktop.UiTests;

/// <summary>
/// One launched ArenaDesktop instance, isolated from the developer's real
/// profile, plus the UIA plumbing every test shares.
///
/// Isolation, honestly stated:
/// - Settings, download history, Battle Lab data and logs are redirected
///   to a fresh temp folder through the app's own test hook,
///   ARENADESKTOP_HOME (see Core's AppPaths — the env override outranks
///   even the portable marker, precisely so tests can do this).
/// - The temp folder is pre-seeded with a settings.json that marks the
///   first-run wizard completed and What's New off, so no modal first-run
///   dialog can block automation.
/// - What is NOT isolated: the WebView2 profile stays under
///   %LOCALAPPDATA%\ArenaDesktop (AppPaths does not redirect it). The
///   tests never sign in and never read page content, so the shared
///   profile is only ever an anonymous, not-signed-in browser profile —
///   but a test run can create/refresh those anonymous profile files.
/// - The app is single-instance (a named mutex): tests run sequentially
///   (see AssemblyInfo) and each test kills only the process it started.
///   A second launch while one is running is not a new instance at all —
///   it hands a "show the window" intent to the running one and exits;
///   the tray test uses exactly that as its show/hide mechanism.
/// </summary>
internal sealed class AppSession : IDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    public required Application App { get; init; }
    public required UIA3Automation Automation { get; init; }
    public required string HomeDir { get; init; }
    public required string ExePath { get; init; }

    public Window MainWindow => App.GetMainWindow(Automation, DefaultTimeout)
        ?? throw new TimeoutException($"The main window did not appear. App log tail: {LogTail()}");

    /// <summary>
    /// Finds the app executable: ARENADESKTOP_EXE wins; otherwise the
    /// published output the ui-tests CI job stages at publish/win-x64
    /// (relative to the repo root), then the shell's own Release build.
    /// </summary>
    public static string ResolveExePath()
    {
        var fromEnv = Environment.GetEnvironmentVariable("ARENADESKTOP_EXE");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv))
            return Path.GetFullPath(fromEnv);

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var published = Path.Combine(dir.FullName, "publish", "win-x64", "ArenaDesktop.exe");
            if (File.Exists(published))
                return published;
            var built = Path.Combine(dir.FullName, "src", "ArenaDesktop", "bin", "Release",
                "net10.0-windows", "win-x64", "ArenaDesktop.exe");
            if (File.Exists(built))
                return built;
            var builtAny = Path.Combine(dir.FullName, "src", "ArenaDesktop", "bin", "Release",
                "net10.0-windows", "ArenaDesktop.exe");
            if (File.Exists(builtAny))
                return builtAny;
            dir = dir.Parent;
        }
        throw new FileNotFoundException(
            "ArenaDesktop.exe not found. Publish first " +
            "(dotnet publish src/ArenaDesktop -c Release -r win-x64 -o publish/win-x64) " +
            "or set ARENADESKTOP_EXE to the executable path.");
    }

    /// <summary>Launches the app with an isolated ARENADESKTOP_HOME and any extra CLI flags.</summary>
    public static AppSession Launch(params string[] args)
    {
        var exe = ResolveExePath();
        var home = Path.Combine(Path.GetTempPath(), "ArenaDesktop.UiTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);

        // Pre-seed settings: first-run wizard completed (no modal on
        // startup) and What's New suppressed (same reason). Schema 2 is
        // the current settings schema the app upgrades to on load.
        // Language is pinned to English: window titles and shell text
        // are localized, and a CI runner's Windows culture is whatever
        // the image defaults to — the tests must not depend on it.
        File.WriteAllText(Path.Combine(home, "settings.json"),
            """{"schemaVersion":2,"firstRunCompleted":true,"showWhatsNew":false,"language":"en"}""");

        var startInfo = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);
        startInfo.Environment["ARENADESKTOP_HOME"] = home;

        var automation = new UIA3Automation();
        var app = Application.Launch(startInfo);
        app.WaitWhileMainHandleIsMissing(DefaultTimeout);
        return new AppSession { App = app, Automation = automation, HomeDir = home, ExePath = exe };
    }

    /// <summary>
    /// Starts a second process for the same exe: the app's single-instance
    /// contract turns this into a "show the window" hand-off to the
    /// running instance (the same route a tray double-click or the global
    /// hotkey takes). The second process exits on its own.
    /// </summary>
    public void RelaunchToShowWindow() => RelaunchWith();

    /// <summary>
    /// Starts a second process carrying launch flags: the running
    /// instance applies them as a launch intent — the exact route the
    /// Jump List tasks take (--settings, --palette, --downloads are how
    /// Windows itself asks the running app to open those windows).
    /// Tests open secondary windows this way rather than with synthetic
    /// key chords: after startup the keyboard focus lives inside the
    /// WebView2 child window, whose input never reaches the shell's
    /// PreviewKeyDown dispatch, so a chord sent to the "foreground
    /// window" is not a reliable way to drive the shell (and on a
    /// headless CI runner there is no reliable foreground at all).
    /// </summary>
    public void RelaunchWith(params string[] args)
    {
        var startInfo = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(ExePath)!,
        };
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);
        startInfo.Environment["ARENADESKTOP_HOME"] = HomeDir;
        using var second = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Second launch did not start.");
        second.WaitForExit((int)DefaultTimeout.TotalMilliseconds);
    }

    /// <summary>Finds a top-level window of this app by title, waiting for it.</summary>
    public Window WaitForWindow(string title) =>
        Retry.WhileNull(
            () => App.GetAllTopLevelWindows(Automation).FirstOrDefault(w => w.Title == title),
            DefaultTimeout).Result
        ?? throw new TimeoutException($"Window '{title}' did not appear. App log tail: {LogTail()}");

    /// <summary>
    /// Finds a top-level window of this app by its AutomationId, waiting
    /// for it. Preferred over title matching: every shell window exposes
    /// a stable AutomationId (MainWindow, SettingsWindow, DownloadsWindow,
    /// CommandPaletteWindow), while titles are localized display text —
    /// a title-based wait fails as a bare 30-second timeout the moment
    /// the two drift apart, with nothing in the failure to say why.
    /// </summary>
    public Window WaitForWindowById(string automationId) =>
        Retry.WhileNull(() => FindWindowById(automationId), DefaultTimeout).Result
        ?? throw new TimeoutException(
            $"Window with AutomationId '{automationId}' did not appear. " +
            $"Windows this app has: {DescribeWindows()}. App log tail: {LogTail()}");

    /// <summary>
    /// Finds a window of this app by AutomationId, wherever UIA put it.
    /// The shell's secondary windows (Settings, command palette,
    /// Downloads) are MODAL dialogs owned by the main window
    /// (FocusReturn.ShowDialog with Owner = main window). An owned
    /// dialog can surface in the UIA tree nested under its owner
    /// instead of as a desktop-level window, so scanning only
    /// GetAllTopLevelWindows misses it while it sits open — the
    /// failure mode behind the palette/Downloads CI timeouts, where
    /// the app log showed a clean startup and no error because the
    /// dialog HAD opened. Search both levels: top-level first, then
    /// each top-level window's descendant tree.
    /// </summary>
    private Window? FindWindowById(string automationId)
    {
        var tops = App.GetAllTopLevelWindows(Automation);
        var hit = tops.FirstOrDefault(w => SafeAutomationId(w) == automationId);
        if (hit is not null)
            return hit;
        foreach (var top in tops)
        {
            try
            {
                var nested = top.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
                if (nested is not null)
                    return nested.AsWindow();
            }
            catch { /* a window mid-teardown must not fail the search */ }
        }
        return null;
    }

    /// <summary>Every window this app currently shows, for wait-timeout failure messages.</summary>
    private string DescribeWindows()
    {
        try
        {
            var tops = App.GetAllTopLevelWindows(Automation);
            if (tops.Length == 0)
                return "(none — the app has no top-level windows)";
            return string.Join(", ", tops.Select(w =>
                $"[id={SafeAutomationId(w)} name='{SafeName(w)}']"));
        }
        catch (Exception ex)
        {
            return $"(window list unreadable: {ex.Message})";
        }
    }

    private static string SafeName(AutomationElement element)
    {
        try { return element.Name ?? ""; }
        catch { return ""; }
    }

    /// <summary>True when a top-level window carries this AutomationId (never throws).</summary>
    public static bool HasAutomationId(AutomationElement window, string automationId) =>
        SafeAutomationId(window) == automationId;

    private static string SafeAutomationId(AutomationElement element)
    {
        try { return element.AutomationId ?? ""; }
        catch { return ""; }
    }

    /// <summary>
    /// The tail of the app's own diagnostic log for this session, folded
    /// into wait-timeout failures: a window that never appeared usually
    /// left its reason in the log (a startup failure, a queued intent),
    /// and the isolated home folder is deleted on Dispose — without
    /// this, a CI failure is a bare timeout with no evidence at all.
    /// </summary>
    private string LogTail()
    {
        try
        {
            var log = Path.Combine(HomeDir, "logs", "arenadesktop.log");
            if (!File.Exists(log))
                return "(no app log was written)";
            var lines = File.ReadAllLines(log);
            return string.Join(" | ", lines.TakeLast(10));
        }
        catch (Exception ex)
        {
            return $"(app log unreadable: {ex.Message})";
        }
    }

    /// <summary>
    /// Finds a descendant by AutomationId within a root element, waiting
    /// for it. On timeout the message lists every descendant AutomationId
    /// that IS in the tree: a bare "did not appear" cannot distinguish
    /// "the content never loaded" from "the element exists but UIA does
    /// not expose it" (layout panels and Borders carry AutomationIds in
    /// XAML yet never enter the control view — the Settings sections
    /// panel taught us that), and the dump settles it in one run.
    /// </summary>
    public static AutomationElement WaitForById(AutomationElement root, string automationId)
    {
        var found = Retry.WhileNull(
            () => root.FindFirstDescendant(cf => cf.ByAutomationId(automationId)),
            DefaultTimeout).Result;
        return found ?? throw new TimeoutException(
            $"Element with AutomationId '{automationId}' did not appear. " +
            $"Descendant AutomationIds present under the root: {DescribeDescendantIds(root)}");
    }

    /// <summary>Every distinct non-empty descendant AutomationId under a root (never throws).</summary>
    private static string DescribeDescendantIds(AutomationElement root)
    {
        try
        {
            var ids = root.FindAllDescendants()
                .Select(e => SafeAutomationId(e))
                .Where(id => id.Length > 0)
                .Distinct()
                .Take(80)
                .ToList();
            return ids.Count == 0 ? "(none)" : string.Join(", ", ids);
        }
        catch (Exception ex)
        {
            return $"(descendant scan failed: {ex.Message})";
        }
    }

    public void Dispose()
    {
        try { App.Close(); } catch { /* already gone — Kill below is the backstop */ }
        try
        {
            if (!App.HasExited)
                App.Kill();
            // Wait for the exit to actually land. The app is
            // single-instance behind a SESSION-GLOBAL mutex
            // (Local\ArenaDesktop.SingleInstance) while the launch
            // intent file is per-home: if this process were still
            // shutting down when the next test launches, that launch
            // would hand its intent to this dying instance (which
            // reads a different home's intent file — i.e. nobody's)
            // and exit, leaving the next test talking to a dead
            // process. Close-to-tray makes a graceful Close() a hide,
            // not an exit, so the kill + wait is the real guarantee.
            Retry.WhileFalse(() => App.HasExited, TimeSpan.FromSeconds(10));
        }
        catch { /* the process this test started is gone; nothing else is ever killed */ }
        Automation.Dispose();
        try { Directory.Delete(HomeDir, recursive: true); } catch { /* temp litter is harmless */ }
    }
}

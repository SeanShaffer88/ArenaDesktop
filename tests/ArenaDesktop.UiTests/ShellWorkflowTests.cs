using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.Core.WindowsAPI;
using Xunit;

namespace ArenaDesktop.UiTests;

/// <summary>
/// Critical shell workflows, driven through the real published app over
/// UI Automation (FlaUI/UIA3). Every test is Category=UI: the headless
/// Core gate never runs them; the dedicated ui-tests CI job (and a
/// developer's Windows PC) does. See docs/UI_TESTS.md for how to run
/// them and — just as important — what they cannot prove.
///
/// HONEST SCOPE NOTE (applies to the whole file): UIA exposes the
/// automation tree — names, values, selection state, visibility. It does
/// not expose pixels. No test here asserts colour, contrast, or anything
/// a screenshot would show; where the historical bug was visual, the
/// test pins the closest UIA-observable contract and says so.
/// </summary>
[Trait("Category", "UI")]
public sealed class ShellWorkflowTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // ── Settings ────────────────────────────────────────────────────────

    /// <summary>
    /// Ctrl+, opens Settings; the sections panel is populated and no
    /// section load-failure banner is showing. (In v0.22.0 a clipped
    /// "Some settings could not be shown…" banner appeared on SEAN's PC;
    /// a banner like that is plain text in the automation tree, so its
    /// ABSENCE on a healthy load is exactly what UIA can assert.)
    /// Settings in this app are one scrolling panel of sections, not a
    /// list control — the "sections list" is the section registry the
    /// window builds (Behavior … Privacy &amp; security).
    /// </summary>
    [Fact]
    public void SettingsOpensAndSectionsLoad()
    {
        using var session = AppSession.Launch();
        var settings = OpenSettings(session);

        var panel = AppSession.WaitForById(settings, "SettingsSectionsPanel");
        Assert.False(panel.IsOffscreen);

        // The registry's first and a later section both made it into the
        // tree — the panel really loaded, not just the window frame.
        AppSession.WaitForById(settings, "SettingsSectionBehavior");
        AppSession.WaitForById(settings, "SettingsSectionAppearance");
        AppSession.WaitForById(settings, "SettingsHeaderBehavior");
        AppSession.WaitForById(settings, "SettingsSearchBox");

        // No load-failure banner anywhere in the window.
        var texts = settings.FindAllDescendants(cf =>
            cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text));
        Assert.DoesNotContain(texts, t =>
            t.Name?.Contains("could not be shown", StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>
    /// THE ComboBox regression test.
    ///
    /// The v0.22.0 bug: Settings ComboBoxes painted their closed face
    /// from the default WPF template, which ignores the shell's theme
    /// brushes — the selected text rendered near-invisible (pale box,
    /// near-white text). v0.22.1 fixed it with a shell-owned ComboBox
    /// template painted from theme tokens.
    ///
    /// What UIA can prove, and what this test asserts: the ComboBox's
    /// selection contract — after choosing an item, the control's
    /// selected item (Selection pattern) and its exposed Name are the
    /// chosen item's text, non-empty. A ComboBox whose selection never
    /// surfaces through its automation peer — the class of failure the
    /// broken template produced for assistive tech as well as for eyes —
    /// fails here.
    ///
    /// What UIA CANNOT prove: that the text is painted in a readable
    /// colour. Pixel contrast is not observable through UIA, and this
    /// test does not pretend otherwise — that half of the v0.22.1 fix
    /// was verified by SEAN's field check on the real PC, and a future
    /// template regression that kept the selection pattern intact while
    /// breaking only the paint would NOT be caught here. Documented in
    /// docs/UI_TESTS.md.
    /// </summary>
    [Fact]
    public void SettingsComboBoxSelectionIsVisibleText()
    {
        using var session = AppSession.Launch();
        var settings = OpenSettings(session);

        var theme = AppSession.WaitForById(settings, "SettingsThemeCombo").AsComboBox();

        // The seeded profile's theme surfaces as a real selection.
        var initial = Retry.WhileNull(() => theme.SelectedItem, Timeout).Result;
        Assert.NotNull(initial);
        Assert.False(string.IsNullOrWhiteSpace(initial!.Name));

        // Choose a different item and read the selection back.
        var target = initial.Name == "Light" ? "Dark" : "Light";
        theme.Select(target);

        var chosen = Retry.WhileException(() =>
        {
            var item = theme.SelectedItem;
            if (item is null || item.Name != target)
                throw new InvalidOperationException("Selection has not settled yet.");
            return item;
        }, Timeout).Result;

        Assert.Equal(target, chosen!.Name);
        Assert.False(string.IsNullOrWhiteSpace(theme.Name) && string.IsNullOrWhiteSpace(chosen.Name),
            "ComboBox exposes no selected-item text through UIA — the v0.22.0 failure pattern.");
    }

    // ── "Command palette" ───────────────────────────────────────────────

    /// <summary>
    /// The searchable command list this shell actually has: the Keyboard
    /// shortcuts window (Ctrl+/). ArenaDesktop has no Ctrl+K command
    /// palette — the ⋯ menu, Ctrl+1…9 mode keys, tray and CLI are its
    /// command surfaces, and this window is the one type-to-filter list
    /// over them. The test opens it, types a query, and asserts the list
    /// filters (fewer rows, and the summary line reports the match).
    /// </summary>
    [Fact]
    public void CommandPaletteOpensAndFilters()
    {
        using var session = AppSession.Launch();
        var main = session.MainWindow;
        main.SetForeground();

        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.OEM_2);
        var palette = session.WaitForWindow("Keyboard shortcuts");

        var list = AppSession.WaitForById(palette, "ShortcutsList").AsListBox();
        var total = Retry.WhileException(() =>
        {
            var count = list.Items.Length;
            if (count < 5)
                throw new InvalidOperationException("Shortcut list has not populated yet.");
            return count;
        }, Timeout).Result;

        AppSession.WaitForById(palette, "ShortcutsSearchBox").AsTextBox().Enter("Downloads");

        var filtered = Retry.WhileException(() =>
        {
            var count = list.Items.Length;
            if (count < 1 || count >= total)
                throw new InvalidOperationException("List has not filtered yet.");
            return count;
        }, Timeout).Result;
        Assert.InRange(filtered, 1, total - 1);

        var summary = AppSession.WaitForById(palette, "ShortcutsSummary");
        Assert.Contains("match", summary.Name, StringComparison.OrdinalIgnoreCase);
    }

    // ── Downloads ───────────────────────────────────────────────────────

    /// <summary>
    /// Downloads opens (via the app's own --downloads launch route, the
    /// same one the Jump List uses) with its active list and searchable
    /// history list present. A fresh isolated profile has an empty
    /// history — the test asserts the lists exist, not that they hold
    /// downloads the test never made.
    /// </summary>
    [Fact]
    public void DownloadsWindowOpens()
    {
        using var session = AppSession.Launch("--downloads");
        var downloads = session.WaitForWindow("Downloads");

        var history = AppSession.WaitForById(downloads, "DownloadsHistoryList").AsListBox();
        AppSession.WaitForById(downloads, "DownloadsActiveList");
        AppSession.WaitForById(downloads, "DownloadsSearchBox");
        Assert.NotNull(history);
    }

    // ── Battle Lab ──────────────────────────────────────────────────────

    /// <summary>
    /// Battle Lab opens (via --battle-lab) and its prompt library is
    /// populated — a first run seeds sample prompts, so the list must
    /// hold at least one entry.
    /// </summary>
    [Fact]
    public void BattleLabOpens()
    {
        using var session = AppSession.Launch("--battle-lab");
        var lab = session.WaitForWindow("Battle Lab");

        var prompts = AppSession.WaitForById(lab, "BattleLabPromptList").AsListBox();
        AppSession.WaitForById(lab, "BattleLabSearchBox");
        var count = Retry.WhileException(() =>
        {
            var n = prompts.Items.Length;
            if (n < 1)
                throw new InvalidOperationException("Prompt library has not populated yet.");
            return n;
        }, Timeout).Result;
        Assert.True(count >= 1);
    }

    // ── Tray / show-hide ────────────────────────────────────────────────

    /// <summary>
    /// Tray show/hide cycle, as far as UIA allows.
    ///
    /// HONEST LIMIT: the tray icon itself is a WinForms NotifyIcon in the
    /// Windows notification area. Reaching it through UIA means driving
    /// the shell's tray overflow UI, whose tree is owned by Explorer,
    /// differs between Windows 10 and 11, and is not a stable automation
    /// target — this test does not attempt it, and no test here proves
    /// the icon renders (that stays a field observation).
    ///
    /// What IS asserted is the cycle the tray drives: with the default
    /// close-to-tray setting, closing the main window hides it while the
    /// process stays alive (it is in the tray, not exited), and the
    /// show-the-window route the tray double-click and global hotkey
    /// share — a second launch handing a ShowWindow intent to the
    /// running instance — brings the window back.
    /// </summary>
    [Fact]
    public void TrayIconPresent()
    {
        using var session = AppSession.Launch();
        var main = session.MainWindow;
        Assert.NotNull(main);
        Assert.False(main.IsOffscreen, "Main window should start on screen.");

        // Close = hide to tray (the seeded settings keep the default,
        // CloseToTray on). The window goes offscreen/gone; the process
        // must NOT exit.
        main.Close();
        var hidden = Retry.WhileFalse(() =>
            session.App.HasExited == false &&
            session.App.GetAllTopLevelWindows(session.Automation)
                .All(w => w.Title != "Arena" || w.IsOffscreen),
            Timeout).Result;
        Assert.True(hidden, "Closing the window did not hide it to the tray.");
        Assert.False(session.App.HasExited, "The app exited instead of staying in the tray.");

        // Show again through the second-launch hand-off (the tray/hotkey
        // route), then the main window must be back and on screen.
        session.RelaunchToShowWindow();
        var back = Retry.WhileNull(() =>
            session.App.GetAllTopLevelWindows(session.Automation)
                .FirstOrDefault(w => w.Title == "Arena" && !w.IsOffscreen),
            Timeout).Result;
        Assert.NotNull(back);
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    /// <summary>Opens Settings the way the task requires: Ctrl+, on the focused main window.</summary>
    private static Window OpenSettings(AppSession session)
    {
        var main = session.MainWindow;
        main.SetForeground();
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.OEM_COMMA);
        return session.WaitForWindow("ArenaDesktop Settings");
    }
}

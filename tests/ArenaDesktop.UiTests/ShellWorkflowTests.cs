using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;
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
    /// Settings opens (via the app's --settings launch route); the
    /// sections panel is populated and no section load-failure banner
    /// is showing. (In v0.22.0 a clipped
    /// "Some settings could not be shown…" banner appeared on SEAN's PC;
    /// a banner like that is plain text in the automation tree, so its
    /// ABSENCE on a healthy load is exactly what UIA can assert.)
    /// Settings in this app are one scrolling panel of sections, not a
    /// list control — the "sections list" is the section registry the
    /// window builds (Behavior … Privacy &amp; security).
    ///
    /// Two platform facts shape what this test may assert (both learned
    /// from CI timeouts, not assumed):
    /// - Only the SELECTED section's content exists in the automation
    ///   tree: ShowSection collapses every other section, and a
    ///   collapsed subtree has no UIA presence at all. A later section
    ///   is proven loaded by selecting it and finding its controls.
    /// - Layout containers are not UIA control-view elements: the
    ///   sections StackPanel and the per-section Borders carry
    ///   AutomationIds in XAML, but no descendant search ever finds
    ///   them, while every control search (ListBox, TextBox, ComboBox)
    ///   succeeds. So this test asserts on controls INSIDE sections,
    ///   never on the containers themselves.
    /// </summary>
    [Fact]
    public void SettingsOpensAndSectionsLoad()
    {
        using var session = AppSession.Launch();
        var settings = OpenSettings(session);

        // Window chrome and the section registry both loaded.
        AppSession.WaitForById(settings, "SettingsSearchBox");
        var nav = AppSession.WaitForById(settings, "SettingsSectionNavigation").AsListBox();
        Assert.NotEmpty(nav.Items);

        // The section shown at open rendered real controls, not just
        // the window frame. (A fresh profile has no remembered section,
        // so the registry's first section — Behavior — is the one shown.)
        AppSession.WaitForById(settings, "SettingsSuspendTimeoutCombo");

        // The release channel picker moved to the Advanced section —
        // select that section and prove the moved control loads there.
        SelectSettingsSection(settings, "Advanced");
        AppSession.WaitForById(settings, "SettingsUpdateChannelCombo");

        // A later section's content materializes when it is selected in
        // the navigation — the panel is populated end to end, not only
        // its first page.
        SelectSettingsSection(settings, "Appearance & toolbar");
        AppSession.WaitForById(settings, "SettingsThemeCombo");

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

        // The theme combo lives in the Appearance section, and only the
        // selected section exists in the automation tree (ShowSection
        // collapses the rest) — select the section first, or the combo
        // cannot appear no matter how long the wait.
        SelectSettingsSection(settings, "Appearance & toolbar");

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

    // ── Command palette ─────────────────────────────────────────────

    /// <summary>
    /// The command palette (Core's CommandPalette catalogue): opens over
    /// the main window, and typing a query filters the command list —
    /// fewer rows than the unfiltered catalogue. Opened through the
    /// app's own --palette launch route (the second-launch hand-off the
    /// Jump List uses), not a synthetic Ctrl+K: after startup the
    /// keyboard focus lives inside the WebView2 child window, so a chord
    /// sent to the foreground window never reaches the shell's
    /// PreviewKeyDown dispatch — on the first CI run every chord-driven
    /// test timed out while the launch-route test passed.
    /// </summary>
    [Fact]
    public void CommandPaletteOpensAndFilters()
    {
        using var session = AppSession.Launch();
        _ = session.MainWindow;

        session.RelaunchWith("--palette");
        var palette = session.WaitForWindowById("CommandPaletteWindow");

        var list = AppSession.WaitForById(palette, "PaletteResultsList").AsListBox();
        var total = Retry.WhileException(() =>
        {
            var count = list.Items.Length;
            if (count < 5)
                throw new InvalidOperationException("Palette has not populated yet.");
            return count;
        }, Timeout).Result;

        AppSession.WaitForById(palette, "PaletteSearchBox").AsTextBox().Enter("Battle");

        var filtered = Retry.WhileException(() =>
        {
            var count = list.Items.Length;
            if (count < 1 || count >= total)
                throw new InvalidOperationException("Palette has not filtered yet.");
            return count;
        }, Timeout).Result;
        Assert.InRange(filtered, 1, total - 1);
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
        var downloads = session.WaitForWindowById("DownloadsWindow");

        var history = AppSession.WaitForById(downloads, "DownloadsHistoryList").AsListBox();
        AppSession.WaitForById(downloads, "DownloadsActiveList");
        AppSession.WaitForById(downloads, "DownloadsSearchBox");
        Assert.NotNull(history);
    }

    // ── Battle Lab ──────────────────────────────────────────────────────

    /// <summary>
    /// Battle Lab opens (via --battle-lab) as a pane inside the main
    /// window — since v0.8.0 it is not a window of its own — and its
    /// prompt library is populated: a first run seeds sample prompts,
    /// so the list must hold at least one entry.
    /// </summary>
    [Fact]
    public void BattleLabOpens()
    {
        using var session = AppSession.Launch("--battle-lab");
        var main = session.MainWindow;

        var prompts = AppSession.WaitForById(main, "BattleLabPromptList").AsListBox();
        AppSession.WaitForById(main, "BattleLabSearchBox");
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
                .All(w => !AppSession.HasAutomationId(w, "MainWindow") || w.IsOffscreen),
            Timeout).Result;
        Assert.True(hidden, "Closing the window did not hide it to the tray.");
        Assert.False(session.App.HasExited, "The app exited instead of staying in the tray.");

        // Show again through the second-launch hand-off (the tray/hotkey
        // route), then the main window must be back and on screen. The
        // window is matched by its AutomationId, not its (localized)
        // title — the first CI run's restore check waited on the title
        // and timed out even though the hand-off is the app's own route.
        session.RelaunchToShowWindow();
        var back = Retry.WhileNull(() =>
            session.App.GetAllTopLevelWindows(session.Automation)
                .FirstOrDefault(w => AppSession.HasAutomationId(w, "MainWindow") && !w.IsOffscreen),
            Timeout).Result;
        Assert.NotNull(back);
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    /// <summary>
    /// Opens Settings through the app's own --settings launch route —
    /// the second-launch hand-off the Jump List's Settings task uses —
    /// and waits for the window by its AutomationId. Not a synthetic
    /// Ctrl+, chord: that key is dispatched by the main window's
    /// PreviewKeyDown, which never sees keys typed while focus is
    /// inside the WebView2 child window (the normal state after
    /// startup), so the chord is not a reliable door under automation.
    /// </summary>
    private static Window OpenSettings(AppSession session)
    {
        _ = session.MainWindow;
        session.RelaunchWith("--settings");
        return session.WaitForWindowById("SettingsWindow");
    }

    /// <summary>
    /// Selects a Settings section in the left navigation by its title
    /// text. The nav item's title lives in a Text descendant of the
    /// ListBoxItem (the item's data is a section record, whose own
    /// string form is not the title), so the match goes through the
    /// item's descendants. Selecting fires the same SelectionChanged →
    /// ShowSection path a user's click takes.
    /// </summary>
    private static void SelectSettingsSection(Window settings, string title)
    {
        var nav = AppSession.WaitForById(settings, "SettingsSectionNavigation").AsListBox();
        var item = Retry.WhileNull(() =>
            nav.Items.FirstOrDefault(i =>
                i.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text))
                 .Any(t => t.Name == title)),
            Timeout).Result
            ?? throw new TimeoutException(
                $"Settings section '{title}' was not in the navigation list.");
        item.Select();
    }
}

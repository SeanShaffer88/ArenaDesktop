using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// Field fix from SEAN's v0.22.0 screenshots (2026-12-01, the app's first
/// field evidence): in Settings, every ComboBox showed a pale box with its
/// selected value effectively invisible, the load-failure banner clipped
/// mid-sentence, the muted notes read as dim grey, and the sections list
/// clipped its labels behind a horizontal scrollbar. The WPF half is
/// pinned by source inspection (the suite cannot reference the shell
/// project), the palette half by the contrast math itself.
/// </summary>
public class SettingsReadabilityTests
{
    // ── the palette half: muted notes must be unmistakably readable ──

    [Fact]
    public void DarkPalette_MutedAndFaintAreBrightEnoughForBodyCopy()
    {
        // The pre-fix Dark Muted (#A7A7AD) computed to ~7:1 yet still read
        // as dim grey at note size on the near-black cards in the field
        // screenshot. The brightened values must clear 8:1 (Muted) and
        // AA 4.5:1 (Faint) on EVERY dark surface, while staying below
        // Text so notes still read as secondary.
        var dark = ShellPalettes.Dark;
        foreach (var surface in new[] { dark.Bg, dark.Surface, dark.Raised })
        {
            Assert.True(ColorContrast.Ratio(dark.Muted, surface) >= 8.0,
                $"Muted {dark.Muted} on {surface}: {ColorContrast.Ratio(dark.Muted, surface):0.00}");
            Assert.True(ColorContrast.Ratio(dark.Faint, surface) >= 4.5,
                $"Faint {dark.Faint} on {surface}: {ColorContrast.Ratio(dark.Faint, surface):0.00}");
            Assert.True(ColorContrast.Ratio(dark.Muted, surface) < ColorContrast.Ratio(dark.Text, surface),
                "Muted must stay dimmer than Text — the hierarchy is the point of the token");
        }
    }

    [Fact]
    public void AppXamlTokens_MatchTheCorePalettes()
    {
        // ThemeManager mutates the App.xaml brushes to the Core palette
        // at startup, but the XAML defaults are what a window parses
        // before that — they must not drift back to the dim values.
        var app = Source("src/ArenaDesktop/App.xaml");
        Assert.Contains($"x:Key=\"MutedBrush\" Color=\"{ShellPalettes.Dark.Muted}\"", app);
        Assert.Contains($"x:Key=\"FaintBrush\" Color=\"{ShellPalettes.Dark.Faint}\"", app);
        Assert.Contains($"x:Key=\"TextBrush\" Color=\"{ShellPalettes.Dark.Text}\"", app);
    }

    // ── the ComboBox half: a shell template, not the Windows theme ──

    [Fact]
    public void ComboBoxes_PaintFromShellTokens_NotTheWindowsThemeTemplate()
    {
        var app = Source("src/ArenaDesktop/App.xaml");
        // The named template exists and paints its face and dropdown
        // from the shared tokens…
        Assert.Contains("x:Key=\"ShellComboBoxTemplate\"", app);
        Assert.Contains("Background=\"{TemplateBinding Background}\"", app);
        Assert.Contains("x:Name=\"PART_Popup\"", app);
        Assert.Contains("x:Name=\"PART_EditableTextBox\"", app);
        // …the app-wide implicit style applies it…
        var comboStyle = Slice(app, "<Style TargetType=\"ComboBox\">", "</Style>");
        Assert.Contains("Value=\"{StaticResource ShellComboBoxTemplate}\"", comboStyle);
        // …dropdown items are themed too (highlight + selection)…
        Assert.Contains("<Style TargetType=\"ComboBoxItem\">", app);
        // …and Settings, whose window-local implicit ComboBox style
        // shadows the app one, names the same template — without this,
        // Settings alone falls back to the pale theme template.
        var settings = Source("src/ArenaDesktop/SettingsWindow.xaml");
        var settingsComboStyle = Slice(settings, "<Style TargetType=\"ComboBox\">", "</Style>");
        Assert.Contains("Value=\"{StaticResource ShellComboBoxTemplate}\"", settingsComboStyle);
    }

    // ── the banner half: bounded width so the message wraps whole ──

    [Fact]
    public void LoadFailureBanner_BoundsItsDetailText_AndSpeaksInWholeSentences()
    {
        var xaml = Source("src/ArenaDesktop/SettingsWindow.xaml");
        var banner = Slice(xaml, "x:Name=\"LoadFailureBanner\"", "</Border>");
        // The detail must sit in a width-bounded column; a horizontal
        // StackPanel around it hands out unbounded width and the text
        // clips instead of wrapping.
        Assert.Contains("<Grid>", banner);
        Assert.DoesNotContain("<StackPanel Orientation=\"Horizontal\">", banner);

        var code = Source("src/ArenaDesktop/SettingsWindow.xaml.cs");
        Assert.Contains("Could not show: ", code);
        Assert.Contains("Everything else in this window works as normal.", code);
        Assert.Contains("Help → View log.", code);
        // The fragment wording is gone.
        Assert.DoesNotContain("The rest of this window works, and the log has the details", code);
    }

    // ── the sections list: no horizontal scrollbar, wrapping labels ──

    [Fact]
    public void SectionNavigation_WrapsLabelsInsteadOfClippingThem()
    {
        var xaml = Source("src/ArenaDesktop/SettingsWindow.xaml");
        var nav = Slice(xaml, "x:Name=\"SectionNavigation\"", "</ListBox>");
        Assert.Contains("ScrollViewer.HorizontalScrollBarVisibility=\"Disabled\"", nav);
        Assert.Contains("TextWrapping=\"Wrap\"", nav);
    }

    private static string Slice(string text, string startMarker, string endMarker)
    {
        var start = text.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"marker not found: {startMarker}");
        var end = text.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.True(end > start, $"end marker not found after: {startMarker}");
        return text[start..(end + endMarker.Length)];
    }

    private static string Source(string relativePath) =>
        File.ReadAllText(Path.Combine(RepoRoot(), relativePath)).Replace("\r\n", "\n");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(SettingsReadabilityTests).Assembly.Location)!);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ArenaDesktop.sln"))
                && Directory.Exists(Path.Combine(dir.FullName, "src", "ArenaDesktop")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repo root not found above the test assembly.");
    }
}

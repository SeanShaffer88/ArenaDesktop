using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// Phase 4 localization guards. Three promises, pinned headlessly:
///  1. Culture resolution + the Language setting behave (fallback to
///     neutral English, unsupported values sanitize to System default,
///     pre-localization settings files load with the default).
///  2. The resource sets are complete and in lockstep: every key the
///     shell references (XAML {loc:Loc}, Strings.Get/Format, Core
///     catalog literals) exists, and the Spanish resx / Core catalog
///     carry EXACTLY the neutral key set — no missing, no extra.
///  3. No converted window backslides: no hardcoded display strings
///     remain in any shell XAML file.
/// Source-reading, following the repo's established guard pattern
/// (DocsWordingTests / ShellCommandRegistryTests).
/// </summary>
public class LocalizationTests
{
    // ── culture resolution ──────────────────────────────────────────

    [Theory]
    [InlineData("es", "en-US", "es")]       // explicit setting wins
    [InlineData("es-ES", "en-US", "es")]    // region never blocks
    [InlineData("", "es-MX", "es")]         // system default follows Windows
    [InlineData(null, "fr-FR", "en")]       // unsupported system → neutral
    [InlineData("fr", "de-DE", "en")]       // unsupported setting → system → neutral
    [InlineData("", null, "en")]
    [InlineData("en", "es-ES", "en")]
    public void UiCulture_ResolvesSettingThenSystemThenNeutral(string? setting, string? system, string expected) =>
        Assert.Equal(expected, UiCulture.ResolveLanguage(setting, system));

    [Theory]
    [InlineData("es", "es")]
    [InlineData("es-ES", "es")]
    [InlineData("EN", "en")]
    [InlineData("fr", "")]
    [InlineData("english", "")]
    [InlineData(null, "")]
    [InlineData("", "")]
    public void UiCulture_SanitizesSettingsValues(string? setting, string expected) =>
        Assert.Equal(expected, UiCulture.SanitizeSetting(setting));

    [Fact]
    public void AppSettings_LanguageDefaultsToSystemAndSanitizes()
    {
        var settings = new AppSettings();
        Assert.Equal(UiCulture.SystemDefault, settings.Language);
        settings.Language = "klingon";
        Assert.Equal(UiCulture.SystemDefault, settings.Sanitized().Language);
        settings.Language = "es-ES";
        Assert.Equal("es", settings.Sanitized().Language);
    }

    [Fact]
    public void AppSettings_PreLocalizationFileLoadsWithSystemDefaultLanguage()
    {
        // A settings file written before the Language field existed:
        // additive-field migration — it loads, language = System default.
        var dir = Path.Combine(Path.GetTempPath(), "ArenaDesktop-Loc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, """{ "schemaVersion": 1, "closeToTray": false }""");
            var loaded = SettingsStore.Load(path);
            Assert.Equal(UiCulture.SystemDefault, loaded.Language);
            Assert.False(loaded.CloseToTray);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ── Core catalog ────────────────────────────────────────────────

    [Fact]
    public void CoreCatalog_SpanishHasExactlyTheNeutralKeySet()
    {
        Assert.Equal(
            CoreUiStrings.NeutralKeys.OrderBy(k => k),
            CoreUiStrings.KeysFor("es").OrderBy(k => k));
    }

    [Fact]
    public void CoreCatalog_CoversModesShortcutsSectionsAndFieldPass()
    {
        foreach (var mode in ArenaModes.All)
        {
            Assert.True(CoreUiStrings.NeutralKeys.Contains($"mode.{mode.Id}.label"), mode.Id);
            Assert.True(CoreUiStrings.NeutralKeys.Contains($"mode.{mode.Id}.note"), mode.Id);
            // The neutral catalog IS the source text — no silent rewording.
            Assert.Equal(mode.Label, CoreUiStrings.Get($"mode.{mode.Id}.label", "en"));
            Assert.Equal(mode.Note, CoreUiStrings.Get($"mode.{mode.Id}.note", "en"));
        }
        foreach (var action in ShortcutCatalog.All)
        {
            Assert.True(CoreUiStrings.NeutralKeys.Contains($"shortcut.{action.Id}.name"), action.Id);
            Assert.Equal(action.Name, CoreUiStrings.Get($"shortcut.{action.Id}.name", "en"));
        }
        foreach (var section in SettingsSearch.Sections)
        {
            Assert.True(CoreUiStrings.NeutralKeys.Contains($"section.{section.Id}.title"), section.Id);
            Assert.Equal(section.Title, CoreUiStrings.Get($"section.{section.Id}.title", "en"));
        }
        foreach (var step in FieldPassCatalog.Steps)
        {
            Assert.Equal(step.Title, CoreUiStrings.Get($"fieldpass.step.{step.Id}.title", "en"));
            Assert.Equal(step.Instructions, CoreUiStrings.Get($"fieldpass.step.{step.Id}.instructions", "en"));
            Assert.Equal(step.SuccessLine, CoreUiStrings.Get($"fieldpass.step.{step.Id}.success", "en"));
        }
    }

    [Fact]
    public void CoreCatalog_FallsBackToNeutralThenKey()
    {
        Assert.Equal("Battle", CoreUiStrings.Get("mode.battle.label", "en"));
        Assert.Equal("Batalla", CoreUiStrings.Get("mode.battle.label", "es"));
        Assert.Equal("Battle", CoreUiStrings.Get("mode.battle.label", "fr")); // unsupported → neutral fallback
        Assert.Equal("no.such.key", CoreUiStrings.Get("no.such.key", "es"));
    }

    // ── shell resources ─────────────────────────────────────────────

    private static Dictionary<string, string> ReadResx(string fileName)
    {
        var doc = XDocument.Load(Path.Combine(RepoRoot(), "src", "ArenaDesktop", fileName));
        return doc.Root!.Elements("data")
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value);
    }

    [Fact]
    public void ShellResx_SpanishHasExactlyTheNeutralKeySet()
    {
        var neutral = ReadResx("Strings.resx");
        var spanish = ReadResx("Strings.es.resx");
        Assert.Equal(neutral.Keys.OrderBy(k => k), spanish.Keys.OrderBy(k => k));
        Assert.All(spanish, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), kv.Key));
    }

    [Fact]
    public void ShellResx_EveryReferencedKeyExists()
    {
        var neutral = ReadResx("Strings.resx");
        var shellDir = Path.Combine(RepoRoot(), "src", "ArenaDesktop");
        var referenced = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(shellDir, "*.xaml"))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"\{loc:Loc ([A-Za-z0-9_]+)\}"))
                referenced.Add(m.Groups[1].Value);
        foreach (var file in Directory.EnumerateFiles(shellDir, "*.cs"))
        {
            if (Path.GetFileName(file) == "Strings.Designer.cs")
                continue;
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"Strings\.(?:Get|Format)\(""([A-Za-z0-9_]+)"""))
                referenced.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(text, @"StringsRes\.([A-Za-z0-9_]+)"))
                referenced.Add(m.Groups[1].Value);
        }
        Assert.NotEmpty(referenced);
        var missing = referenced.Where(k => !neutral.ContainsKey(k)).OrderBy(k => k).ToList();
        Assert.True(missing.Count == 0, "Referenced but missing from Strings.resx: " + string.Join(", ", missing));
    }

    [Fact]
    public void ShellResx_DesignerCoversEveryKey()
    {
        var neutral = ReadResx("Strings.resx");
        var designer = File.ReadAllText(Path.Combine(RepoRoot(), "src", "ArenaDesktop", "Strings.Designer.cs"));
        var missing = neutral.Keys.Where(k => !designer.Contains($"string {k} =>")).ToList();
        Assert.True(missing.Count == 0, "Keys without a designer accessor: " + string.Join(", ", missing));
    }

    [Fact]
    public void CoreCatalog_EveryLiteralKeyReferencedFromTheShellExists()
    {
        var shellDir = Path.Combine(RepoRoot(), "src", "ArenaDesktop");
        var referenced = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(shellDir, "*.cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(file),
                         @"Strings\.Core(?:Format)?\(""([a-z0-9.\-]+)"""))
                referenced.Add(m.Groups[1].Value);
        Assert.NotEmpty(referenced);
        var missing = referenced.Where(k => !CoreUiStrings.NeutralKeys.Contains(k)).ToList();
        Assert.True(missing.Count == 0, "Core keys referenced but missing: " + string.Join(", ", missing));
    }

    // ── no hardcoded XAML display strings ───────────────────────────

    [Fact]
    public void ShellXaml_HasNoHardcodedDisplayStrings()
    {
        var displayAttrs = new HashSet<string>
        {
            "Text", "Content", "Header", "Title", "ToolTip",
            "AutomationProperties.Name", "AutomationProperties.HelpText",
        };
        var shellDir = Path.Combine(RepoRoot(), "src", "ArenaDesktop");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(shellDir, "*.xaml"))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"([A-Za-z_.]+)=""([^""]*)"""))
            {
                if (!displayAttrs.Contains(m.Groups[1].Value))
                    continue;
                var value = m.Groups[2].Value;
                if (value.Contains('{'))
                    continue; // binding / markup extension — resolved, not hardcoded
                // Icon glyphs are numeric character entities (&#x2190;) —
                // symbols, not display text.
                value = Regex.Replace(value, @"&#x[0-9A-Fa-f]+;", "");
                if (Regex.IsMatch(value, "[A-Za-z]"))
                    offenders.Add($"{Path.GetFileName(file)}: {m.Groups[1].Value}=\"{value}\"");
            }
        }
        Assert.True(offenders.Count == 0,
            "Hardcoded XAML display strings remain:\n" + string.Join("\n", offenders));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(
            Path.GetDirectoryName(typeof(LocalizationTests).Assembly.Location)!);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ArenaDesktop.sln"))
                && Directory.Exists(Path.Combine(dir.FullName, "src", "ArenaDesktop")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate the repo root from the test assembly.");
    }
}

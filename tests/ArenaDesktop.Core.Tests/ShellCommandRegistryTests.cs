using System.Text.RegularExpressions;
using ArenaDesktop.Core;
using Xunit;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// Phase 3: the command registry. Core's ShortcutCatalog is the single
/// catalogue of shell commands (id, title, gesture, category); the WPF
/// shell keeps only a delegate map id → handler in
/// MainWindow.Commands.cs. These tests pin the catalogue's lookup,
/// filter, validation, and gesture-resolution logic, plus a drift
/// guard: the ids the shell registers delegates for and the ids the
/// catalog lists must be exactly the same set, both ways.
/// </summary>
public class ShellCommandRegistryTests
{
    // ───────────────────────── categories ─────────────────────────

    [Fact]
    public void EveryCatalogEntry_HasACategory()
    {
        Assert.All(ShortcutCatalog.All, a => Assert.False(string.IsNullOrWhiteSpace(a.Category), a.Id));
        Assert.Equal(
            new[] { "App", "Arena modes", "Page", "Window" },
            ShortcutCatalog.Categories.OrderBy(c => c));
    }

    [Fact]
    public void ByCategory_ReturnsCatalogOrder_CaseInsensitive()
    {
        var modes = ShortcutCatalog.ByCategory("arena MODES");
        Assert.Equal(9, modes.Count);
        Assert.All(modes, a => Assert.StartsWith("mode-", a.Id));
        Assert.Empty(ShortcutCatalog.ByCategory("no such category"));
        Assert.Empty(ShortcutCatalog.ByCategory(null));
    }

    // ───────────────────────── search / filter ─────────────────────────

    [Fact]
    public void Search_BlankQuery_ReturnsWholeCatalog()
    {
        Assert.Equal(ShortcutCatalog.All, ShortcutCatalog.Search(null));
        Assert.Equal(ShortcutCatalog.All, ShortcutCatalog.Search("  "));
    }

    [Fact]
    public void Search_MatchesNameIdCategoryAndGesture()
    {
        Assert.Contains(ShortcutCatalog.Search("battle"), a => a.Id == "mode-battle");
        Assert.Contains(ShortcutCatalog.Search("zoom-reset"), a => a.Id == "zoom-reset");
        Assert.Equal(9, ShortcutCatalog.Search("Arena modes").Count);
        Assert.Contains(ShortcutCatalog.Search("Ctrl+D1"), a => a.Id == "mode-battle");
        Assert.Contains(ShortcutCatalog.Search("ctrl+, "), a => a.Id == ShortcutCatalog.SettingsId);
        Assert.Empty(ShortcutCatalog.Search("definitely not a command"));
    }

    [Fact]
    public void Find_StillResolvesById()
    {
        Assert.Equal("Open Settings", ShortcutCatalog.Find(ShortcutCatalog.SettingsId)!.Name);
        Assert.Null(ShortcutCatalog.Find("nope"));
        Assert.Null(ShortcutCatalog.Find(null));
    }

    // ───────────────────────── validation ─────────────────────────

    [Fact]
    public void ValidateCatalog_BuiltInCatalogIsSound()
    {
        Assert.Empty(ShortcutCatalog.ValidateCatalog(ShortcutCatalog.All));
    }

    [Fact]
    public void ValidateCatalog_CatchesDuplicatesAndBrokenEntries()
    {
        var broken = new[]
        {
            new ShortcutAction("dup", "One", ShortcutScope.InApp, Remappable: false, new[] { "Ctrl+D" }),
            new ShortcutAction("dup", "Two", ShortcutScope.InApp, Remappable: false, new[] { "Ctrl+E" }),
            new ShortcutAction("blank-name", "", ShortcutScope.InApp, Remappable: false, new[] { "Ctrl+B" }),
            new ShortcutAction("no-gesture", "None", ShortcutScope.InApp, Remappable: false, Array.Empty<string>()),
            new ShortcutAction("bad-gesture", "Bad", ShortcutScope.InApp, Remappable: false, new[] { "Ctrl+Banana" }),
        };
        var problems = ShortcutCatalog.ValidateCatalog(broken);
        Assert.Contains(problems, p => p.Contains("Duplicate action id 'dup'"));
        Assert.Contains(problems, p => p.Contains("'blank-name'"));
        Assert.Contains(problems, p => p.Contains("'no-gesture'"));
        Assert.Contains(problems, p => p.Contains("'bad-gesture'"));
    }

    // ───────────────────────── gesture resolution ─────────────────────────

    private static ShortcutGesture Gesture(string text)
    {
        Assert.True(ShortcutGesture.TryParse(text, out var gesture), text);
        return gesture;
    }

    [Fact]
    public void ResolveGesture_FixedAndDefaultGestures()
    {
        Assert.Equal("mode-battle", ShortcutCatalog.ResolveGesture(Gesture("Ctrl+D1"), null)!.Id);
        Assert.Equal("back", ShortcutCatalog.ResolveGesture(Gesture("Alt+Left"), null)!.Id);
        Assert.Equal("reload", ShortcutCatalog.ResolveGesture(Gesture("F5"), null)!.Id);
        Assert.Equal(ShortcutCatalog.SettingsId,
            ShortcutCatalog.ResolveGesture(Gesture("Ctrl+OemComma"), null)!.Id);
        Assert.Null(ShortcutCatalog.ResolveGesture(Gesture("Ctrl+Alt+Z"), null));
    }

    [Fact]
    public void ResolveGesture_HonoursRemappedOverrides()
    {
        var overrides = new Dictionary<string, string>
        {
            [ShortcutCatalog.SettingsId] = "Ctrl+Alt+S",
        };
        Assert.Equal(ShortcutCatalog.SettingsId,
            ShortcutCatalog.ResolveGesture(Gesture("Ctrl+Alt+S"), overrides)!.Id);
        // The default gesture no longer resolves once the action moved.
        Assert.Null(ShortcutCatalog.ResolveGesture(Gesture("Ctrl+OemComma"), overrides));
    }

    // ───────────────────────── drift guard vs the shell ─────────────────────────

    [Fact]
    public void ShellDelegateRegistry_CoversExactlyTheCatalog()
    {
        var source = File.ReadAllText(Path.Combine(
            RepoRoot(), "src", "ArenaDesktop", "MainWindow.Commands.cs"));

        var registered = new HashSet<string>(StringComparer.Ordinal);

        // Literal registrations: ["find"] = …
        foreach (Match m in Regex.Matches(source, "\\[\"([^\"]+)\"\\]\\s*="))
            registered.Add(m.Groups[1].Value);

        // Constant registrations: [ShortcutCatalog.SettingsId] = …
        foreach (Match m in Regex.Matches(source, "\\[ShortcutCatalog\\.(\\w+)\\]\\s*="))
        {
            var id = m.Groups[1].Value switch
            {
                nameof(ShortcutCatalog.SettingsId) => ShortcutCatalog.SettingsId,
                nameof(ShortcutCatalog.DownloadsId) => ShortcutCatalog.DownloadsId,
                nameof(ShortcutCatalog.HomeId) => ShortcutCatalog.HomeId,
                _ => throw new InvalidOperationException(
                    $"Unmapped ShortcutCatalog constant in the shell registry: {m.Groups[1].Value}"),
            };
            registered.Add(id);
        }

        // Mode registrations happen in a loop over Core's mode catalog:
        // map["mode-" + mode.Id] — expand them from ArenaModes itself.
        Assert.Contains("mode-", source);
        foreach (var mode in ArenaModes.All)
            registered.Add($"mode-{mode.Id}");

        var catalog = ShortcutCatalog.All.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        Assert.True(registered.SetEquals(catalog),
            "Shell delegate registry and Core catalog disagree.\n"
            + $"Registered but not in catalog: {string.Join(", ", registered.Except(catalog))}\n"
            + $"In catalog but not registered: {string.Join(", ", catalog.Except(registered))}");
    }

    private static string RepoRoot()
    {
        // The test assembly's own folder (bin/<config>/net10.0) — NOT
        // AppContext.BaseDirectory, which under the xUnit console
        // runner points at the runner's folder instead.
        var dir = new DirectoryInfo(
            Path.GetDirectoryName(typeof(ShellCommandRegistryTests).Assembly.Location)!);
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

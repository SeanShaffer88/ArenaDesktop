using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ArenaDesktop.Core.Tests;

/// <summary>
/// Phase 4 made the shell's XAML carry {loc:Loc Key} markup extensions
/// instead of literal display strings. Source-reading tests that pin
/// menu headers, button labels and automation names resolve those keys
/// back to the neutral (English) resource text first, so they keep
/// asserting exactly the words a user sees in the default language.
/// </summary>
internal static class LocText
{
    private static Dictionary<string, string>? _neutral;

    private static Dictionary<string, string> Neutral
    {
        get
        {
            if (_neutral is not null)
                return _neutral;
            var doc = XDocument.Load(Path.Combine(RepoRoot(), "src", "ArenaDesktop", "Strings.resx"));
            _neutral = doc.Root!.Elements("data")
                .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value);
            return _neutral;
        }
    }

    /// <summary>Replace every {loc:Loc Key} in XAML source with its neutral text.</summary>
    public static string Resolve(string xaml) =>
        Regex.Replace(xaml, @"\{loc:Loc ([A-Za-z0-9_]+)\}",
            m => Neutral.TryGetValue(m.Groups[1].Value, out var v)
                ? System.Security.SecurityElement.Escape(v)
                : m.Value);

    /// <summary>Read a repo file and resolve loc keys in its text.</summary>
    public static string ReadResolved(params string[] parts) =>
        Resolve(File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray())));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(
            Path.GetDirectoryName(typeof(LocText).Assembly.Location)!);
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

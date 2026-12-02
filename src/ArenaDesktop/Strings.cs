using System.Globalization;
using System.Resources;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// The shell's localized strings (Phase 4). Neutral resources
/// (Strings.resx) hold the English source text exactly as the UI always
/// showed it; Strings.es.resx carries the Spanish translation with the
/// identical key set (guard-tested). Lookup goes through the resource
/// manager under the UI culture applied at startup (App.ApplyLanguage),
/// and falls back culture → neutral automatically — a missing satellite
/// or key degrades to English, never to a blank.
/// </summary>
public static class Strings
{
    private static readonly ResourceManager Manager =
        new("ArenaDesktop.Strings", typeof(Strings).Assembly);

    /// <summary>The resolved UI language (two-letter ISO) for this process.</summary>
    public static string CurrentLanguage =>
        UiCulture.ResolveLanguage(CultureInfo.CurrentUICulture.Name, null);

    /// <summary>The string for a key, in the current UI culture.</summary>
    public static string Get(string key) =>
        Manager.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    /// <summary>Composite-format variant: placeholders live in the resource; callers pass values, never concatenated fragments.</summary>
    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>
    /// A Core-originated string (mode labels, shortcut titles, Field
    /// pass text…) in the current UI culture, via Core's catalog.
    /// </summary>
    public static string Core(string key) => CoreUiStrings.Get(key, CurrentLanguage);

    /// <summary>Composite-format variant of <see cref="Core"/>.</summary>
    public static string CoreFormat(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Core(key), args);
}

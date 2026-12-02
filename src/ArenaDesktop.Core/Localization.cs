namespace ArenaDesktop.Core;

/// <summary>
/// Culture resolution for the shell's localization (Phase 4). Pure logic,
/// headless-tested: which culture the UI runs in is decided here, never
/// ad hoc in the shell.
///
/// The rules, in order:
///  1. An explicit language saved in Settings wins, when it names a
///     supported language.
///  2. Otherwise ("System default") the Windows UI culture is used when
///     it names a supported language.
///  3. Otherwise the neutral language (English) — the source language
///     every string is written in first, so fallback is always complete.
/// Matching is by two-letter ISO language ("es-ES" and "es-MX" both
/// resolve to Spanish); region never blocks a language we ship.
/// </summary>
public static class UiCulture
{
    /// <summary>The neutral (source) language. Every resource exists in it.</summary>
    public const string NeutralLanguage = "en";

    /// <summary>Languages with a complete translation, ISO two-letter codes, neutral first.</summary>
    public static readonly IReadOnlyList<string> SupportedLanguages = new[] { "en", "es" };

    /// <summary>The Settings value that means "follow Windows". Stored as null/empty in JSON.</summary>
    public const string SystemDefault = "";

    /// <summary>
    /// Resolve the effective UI language (two-letter ISO) from the saved
    /// setting and the system UI culture name (e.g. "es-ES", may be null).
    /// </summary>
    public static string ResolveLanguage(string? setting, string? systemCultureName)
    {
        if (TrySupported(setting, out var fromSetting))
            return fromSetting;
        if (TrySupported(systemCultureName, out var fromSystem))
            return fromSystem;
        return NeutralLanguage;
    }

    /// <summary>The full culture name to run the UI in for a resolved language.</summary>
    public static string CultureNameFor(string language) => language switch
    {
        "es" => "es-ES",
        _ => "en-US",
    };

    /// <summary>
    /// Normalize a Settings language value: a supported language's
    /// two-letter code, or <see cref="SystemDefault"/> for anything else
    /// (null, blank, unknown, malformed). Used by AppSettings.Sanitized —
    /// an unsupported saved value reads as "System default", never as a
    /// culture the app cannot actually display.
    /// </summary>
    public static string SanitizeSetting(string? setting) =>
        TrySupported(setting, out var language) ? language : SystemDefault;

    /// <summary>True when a culture/setting string names a supported language.</summary>
    public static bool IsSupported(string? cultureOrLanguage) =>
        TrySupported(cultureOrLanguage, out _);

    private static bool TrySupported(string? value, out string language)
    {
        language = NeutralLanguage;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var v = value.Trim();
        // Accept "es", "es-ES", "es_ES" — judge by the language part only.
        var sep = v.IndexOfAny(new[] { '-', '_' });
        var lang = (sep > 0 ? v[..sep] : v).ToLowerInvariant();
        if (lang.Length != 2)
            return false;
        if (!SupportedLanguages.Contains(lang))
            return false;
        language = lang;
        return true;
    }
}

/// <summary>
/// The Core-side string catalog (Phase 4): user-facing strings that
/// ORIGINATE in Core (Arena mode labels, shortcut/command titles,
/// Settings section titles, Field pass text) and surface in the shell.
/// The shell's own strings live in its Strings.resx; this catalog exists
/// because Core cannot reference shell resources. Lookup falls back
/// culture → neutral → the key itself, so a missing translation degrades
/// to English, never to a blank. Dictionaries live in
/// CoreUiStringsData.cs (generated once from the source strings, then
/// maintained by hand like any other source file).
/// </summary>
public static partial class CoreUiStrings
{
    /// <summary>
    /// The string for <paramref name="key"/> in <paramref name="language"/>
    /// (two-letter ISO, as resolved by <see cref="UiCulture"/>), falling
    /// back to neutral English, then to the key.
    /// </summary>
    public static string Get(string key, string? language)
    {
        var lang = UiCulture.ResolveLanguage(language, null);
        if (lang != UiCulture.NeutralLanguage
            && Catalogs.TryGetValue(lang, out var localized)
            && localized.TryGetValue(key, out var text))
            return text;
        if (Catalogs[UiCulture.NeutralLanguage].TryGetValue(key, out var neutral))
            return neutral;
        return key;
    }

    /// <summary>Composite-format variant — placeholders in the resource, values supplied by the caller. Never concatenate fragments.</summary>
    public static string Format(string key, string? language, params object?[] args) =>
        string.Format(Get(key, language), args);

    /// <summary>Every key in the neutral catalog (the guard tests pin the translations to exactly this set).</summary>
    public static IReadOnlyCollection<string> NeutralKeys => Catalogs[UiCulture.NeutralLanguage].Keys.ToArray();

    /// <summary>Every key in one language's catalog (guard-test surface).</summary>
    public static IReadOnlyCollection<string> KeysFor(string language) =>
        Catalogs.TryGetValue(language, out var catalog) ? catalog.Keys.ToArray() : Array.Empty<string>();
}

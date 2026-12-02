using System.Windows.Markup;

namespace ArenaDesktop;

/// <summary>
/// XAML markup extension for localized strings (Phase 4):
/// <c>Text="{loc:Loc Some_Key}"</c> resolves the key through
/// <see cref="Strings"/> at window construction, under the UI culture
/// applied at startup. Language changes apply on the next launch (the
/// Settings UI says so), so a one-time resolution — not a binding — is
/// the honest behavior here.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }

    public LocExtension(string key) => Key = key;

    /// <summary>The resource key (positional in XAML usage).</summary>
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        Strings.Get(Key);
}

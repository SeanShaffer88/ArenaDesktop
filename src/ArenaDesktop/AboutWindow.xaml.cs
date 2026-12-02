using System.IO;
using System.Windows;

namespace ArenaDesktop;

/// <summary>The facts the About window shows (v0.14.0, S10 #94), collected by the main window.</summary>
public sealed record AboutFacts(
    string Version,
    string ChannelLabel,
    string Architecture,
    string WindowsVersion,
    string DotNetVersion,
    string WebViewVersion,
    string SettingsPath,
    string LogPath,
    string ProfileDir);

/// <summary>
/// The About window (v0.14.0, S10 #94): version, release channel,
/// architecture, Windows / .NET / WebView2 versions, the data paths,
/// a Check-for-updates button routed into the S9 update flow, and the
/// licenses view — ArenaDesktop's own MIT license plus the
/// third-party notices for the WebView2 SDK and .NET, both shipped as
/// content files beside the exe so what's installed is what's shown.
/// Replaces the pre-S10 MessageBox, which showed a subset of this in
/// text nobody could copy.
/// </summary>
public partial class AboutWindow : Window
{
    private readonly Action _checkForUpdates;
    private bool _licensesShown;

    public AboutWindow(AboutFacts facts, Action checkForUpdates)
    {
        _checkForUpdates = checkForUpdates;
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        FactsText.Text =
            Strings.Format("Version_arg0", facts.Version) +
            Strings.Format("Release_channel_arg0", facts.ChannelLabel) + "\n" +
            Strings.Format("Architecture_arg0", facts.Architecture) + "\n" +
            Strings.Format("Windows_arg0", facts.WindowsVersion) + "\n" +
            Strings.Format("NET_arg0", facts.DotNetVersion) + "\n" +
            Strings.Format("WebView2_runtime_arg0", facts.WebViewVersion) + "\n" +
            "\n" +
            Strings.Format("Settings_arg0", facts.SettingsPath) + "\n" +
            Strings.Format("Log_arg0", facts.LogPath) + "\n" +
            Strings.Format("Web_profile_arg0", facts.ProfileDir);
        LicensesText.Text = LoadLicensesText();
    }

    /// <summary>
    /// The licenses view content: this app's LICENSE plus
    /// THIRD-PARTY-NOTICES.txt, both copied beside the exe at publish.
    /// A missing file degrades to a pointer at the repo copies instead
    /// of an empty pane.
    /// </summary>
    private static string LoadLicensesText()
    {
        var parts = new List<string>();
        foreach (var name in new[] { "LICENSE", "THIRD-PARTY-NOTICES.txt" })
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, name);
                parts.Add(File.Exists(path)
                    ? File.ReadAllText(path).Trim()
                    : Strings.Format("arg0_isn_t_beside_the_app", name));
            }
            catch (Exception ex)
            {
                parts.Add(Strings.Format("arg0_couldn_t_be_read_arg1", name, ex.Message));
            }
        }
        return string.Join("\n\n----------------------------------------\n\n", parts);
    }

    private void OnToggleLicenses(object sender, RoutedEventArgs e)
    {
        _licensesShown = !_licensesShown;
        FactsText.Visibility = _licensesShown ? Visibility.Collapsed : Visibility.Visible;
        LicensesText.Visibility = _licensesShown ? Visibility.Visible : Visibility.Collapsed;
        LicensesButton.Content = _licensesShown ? Strings.Get("Back_to_About") : Strings.Get("Licenses_notices");
    }

    private void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        // Close first so the update window (if one is offered) isn't
        // stacked behind this dialog; the owner runs the S9 flow.
        Close();
        _checkForUpdates();
    }
}

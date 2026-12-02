using System.Windows;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// MainWindow, navigation half (Phase 3 split, adapted to the real
/// v0.22.2 tree during the maturity merge): only the navigation helpers
/// that exist nowhere else live here — the nav-button state mirror, the
/// Left Rail's mode dispatch, and restore-last-closed-page (kept in its
/// localized Phase 4 form). Back/Forward/Reload/Home, zoom, history
/// menus and NavigateArenaMode themselves stay in MainWindow.xaml.cs:
/// the real tree's versions grew multi-tab, session and arrival-notice
/// behaviour the old split did not have, and real behaviour wins.
/// </summary>
public partial class MainWindow
{
    private void UpdateNavButtons()
    {
        if (!_webReady) return;
        BackButton.IsEnabled = Browser.CanGoBack;
        ForwardButton.IsEnabled = Browser.CanGoForward;
        // The Left Rail's pair mirrors the toolbar's (same handlers,
        // same state) in the layout where the toolbar pair is hidden.
        RailBackButton.IsEnabled = BackButton.IsEnabled;
        RailForwardButton.IsEnabled = ForwardButton.IsEnabled;
    }

    /// <summary>The Left Rail's mode buttons: the same ArenaModes dispatch as Ctrl+1…Ctrl+9 and the ⋯ menu's Arena modes submenu — the button's Tag carries the mode id.</summary>
    private void OnRailArenaMode(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button && button.Tag is string modeId)
            NavigateArenaMode(modeId);
    }

    // #9 Restore the last closed page (Ctrl+Shift+T).
    private void OnRestoreClosedPage(object sender, RoutedEventArgs e)
    {
        var url = _history.LastClosedPageUrl;
        if (!_webReady || string.IsNullOrEmpty(url)
            || UrlPolicy.ClassifyNavigation(url) != LinkDisposition.InApp)
        {
            SetStatus(Strings.Get("No_closed_page_to_restore"));
            return;
        }
        Browser.CoreWebView2.Navigate(url);
        SetStatus(Strings.Get("Restored_the_last_closed_page"));
    }
}

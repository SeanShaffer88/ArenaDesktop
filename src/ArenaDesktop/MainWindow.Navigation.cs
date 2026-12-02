using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// MainWindow, navigation half (Phase 3 split): Back/Forward/Reload/
/// Home, the history dropdowns, and Arena-mode navigation (rail, menu,
/// and launch intents all land on NavigateArenaMode). No behaviour
/// change in the split.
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

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_suppressNavClick) { _suppressNavClick = false; return; }
        if (_webReady && Browser.CanGoBack) Browser.GoBack();
    }

    private void OnForward(object sender, RoutedEventArgs e)
    {
        if (_suppressNavClick) { _suppressNavClick = false; return; }
        if (_webReady && Browser.CanGoForward) Browser.GoForward();
    }

    private void OnReload(object sender, RoutedEventArgs e)
    {
        if (sender == OverlayButton && OverlayButton.Tag as string == "custom" && _overlayAction is not null)
        {
            _overlayAction();
            return;
        }
        Overlay.Visibility = Visibility.Collapsed;
        if (_webReady) Browser.Reload();
        else _ = InitWebViewAsync();
    }

    private void OnHome(object sender, RoutedEventArgs e)
    {
        if (_webReady) Browser.CoreWebView2.Navigate(UrlPolicy.HomeUrl);
    }

    private void OnZoomIn(object sender, RoutedEventArgs e)
    {
        if (_webReady) Browser.ZoomFactor = ZoomMath.StepUp(Browser.ZoomFactor, _settings.ExtendedZoomRange);
    }

    private void OnZoomOut(object sender, RoutedEventArgs e)
    {
        if (_webReady) Browser.ZoomFactor = ZoomMath.StepDown(Browser.ZoomFactor, _settings.ExtendedZoomRange);
    }

    private void OnOpenInBrowser(object sender, RoutedEventArgs e)
    {
        var src = Browser.Source?.ToString();
        if (!string.IsNullOrEmpty(src)) OpenExternal(src);
    }

    /// <summary>The Left Rail's mode buttons: the same ArenaModes dispatch as Ctrl+1…Ctrl+9 and the ⋯ menu's Arena modes submenu — the button's Tag carries the mode id.</summary>
    private void OnRailArenaMode(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button && button.Tag is string modeId)
            NavigateArenaMode(modeId);
    }

    /// <summary>
    /// Go to an Arena mode (ArenaDesktop v0.1.0): every surface —
    /// the ⋯ menu's Arena modes, Ctrl+1…4, the tray, the Jump List,
    /// the command line and arenadesktop:// links — lands here.
    /// Navigation is all the app does: Battle, Direct Chat and Side
    /// by Side share Arena's home address (Arena picks the mode
    /// in-page), the Leaderboard is its own page, and the status
    /// line always says where you are and what to pick in the page.
    /// </summary>
    public void NavigateArenaMode(string? modeId)
    {
        if (_isLocked)
        {
            PresentLockWindow();
            return;
        }
        ShowFromTray();
        if (!ArenaModes.TryGet(modeId, out var mode))
            mode = ArenaModes.All[0];
        // Modes pack (v0.3.0): record the mode for the ACTIVE profile —
        // the "Last mode I used" startup choice resolves from this.
        // Every surface funnels through here, so one recording point
        // covers them all; the save rides along only when it changed.
        if (_settings.ActiveLastModeId != mode.Id)
        {
            _settings.LastModeIdByProfile[_settings.ActiveProfileId] = mode.Id;
            SaveSettings();
        }
        if (_webReady)
            Browser.CoreWebView2.Navigate(mode.Url);
        SetStatus(mode.Note);
        _log.Info($"Arena mode: {mode.Id} -> {UrlPolicy.RedactForLog(mode.Url)}");
    }

    private void OnArenaMode(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.MenuItem item && item.Tag is string modeId)
            NavigateArenaMode(modeId);
    }

    // #3 Back/Forward history dropdowns (right-click or long-press).
    private void OnBackHistoryMenu(object sender, MouseButtonEventArgs e)
    { ShowHistoryMenu(back: true, sender as FrameworkElement ?? BackButton); e.Handled = true; }

    private void OnForwardHistoryMenu(object sender, MouseButtonEventArgs e)
    { ShowHistoryMenu(back: false, sender as FrameworkElement ?? ForwardButton); e.Handled = true; }

    private void OnNavButtonPress(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        // The toolbar pair and the Left Rail pair share this press
        // logic; the menu anchors to whichever button was pressed.
        var back = sender == BackButton || sender == RailBackButton;
        _navPressTimer?.Stop();
        _navPressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _navPressTimer.Tick += (_, _) =>
        {
            _navPressTimer?.Stop();
            _suppressNavClick = true;
            ShowHistoryMenu(back, (FrameworkElement)sender);
        };
        _navPressTimer.Start();
    }

    private void OnNavButtonRelease(object sender, MouseButtonEventArgs e) => _navPressTimer?.Stop();

    private void ShowHistoryMenu(bool back, System.Windows.FrameworkElement target)
    {
        var entries = back ? _history.BackEntries() : _history.ForwardEntries();
        if (entries.Count == 0)
        {
            SetStatus(back ? "No earlier pages in this session" : "No forward pages in this session");
            return;
        }
        var menu = new ContextMenu { PlacementTarget = target, IsOpen = true };
        foreach (var entry in entries)
        {
            var captured = entry;
            var header = !string.IsNullOrWhiteSpace(captured.Title)
                ? captured.Title
                : UrlPolicy.RedactForLog(captured.Url);
            var item = new MenuItem { Header = header, ToolTip = UrlPolicy.RedactForLog(captured.Url) };
            item.Click += (_, _) =>
            {
                _history.JumpTo(captured);
                if (_webReady) Browser.CoreWebView2.Navigate(captured.Url);
            };
            menu.Items.Add(item);
        }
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

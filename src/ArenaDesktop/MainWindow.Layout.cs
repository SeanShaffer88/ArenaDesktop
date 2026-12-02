using System.Windows;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// MainWindow, layout half (Phase 3 split, adapted to the real v0.22.2
/// tree during the maturity merge): shell-layout application only —
/// toolbar strip rebuild, layout chrome, and the Left Rail column.
/// The layout CHOICE handlers (SetShellLayout, SetFocusMode,
/// SetFullScreen and the menu twins) stay in MainWindow.xaml.cs: the
/// real tree's versions differ (WriteSettingsNow persistence, the
/// layout-cycle command, rail-aware full screen), and real behaviour
/// wins over the old split's copies.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Rebuild the toolbar button strips from the saved layout (S5 #45):
    /// the XAML declares the buttons once (handlers, tooltips, styles);
    /// this only re-parents them into the user's order and omits the
    /// hidden ones. The ⋯ menu button is not a layout item — it is
    /// re-added last, always.
    /// </summary>
    private void ApplyToolbarLayout()
    {
        var elements = new Dictionary<string, FrameworkElement>
        {
            ["back"] = BackButton,
            ["forward"] = ForwardButton,
            ["reload"] = ReloadButton,
            ["home"] = HomeButton,
            ["zoomout"] = ZoomOutButton,
            ["zoomlabel"] = ZoomLabel,
            ["zoomin"] = ZoomInButton,
            ["pin"] = PinButton,
            ["browser"] = BrowserButton,
        };
        LeftStrip.Children.Clear();
        foreach (var id in ToolbarLayout.VisibleIds(_settings.ToolbarOrder, _settings.ToolbarHidden, ToolbarGroup.Left))
            LeftStrip.Children.Add(elements[id]);
        RightStrip.Children.Clear();
        foreach (var id in ToolbarLayout.VisibleIds(_settings.ToolbarOrder, _settings.ToolbarHidden, ToolbarGroup.Right))
            RightStrip.Children.Add(elements[id]);
        RightStrip.Children.Add(MenuButton);
    }

    /// <summary>
    /// Apply the active shell layout's chrome (v0.2.0) — the Core
    /// metrics decide: the toolbar/status row heights, which status
    /// presentation shows, the ⋯ menu's layout checkmarks, and the
    /// Left Rail. The root grid's rows are fixed by the XAML layout:
    /// 0 = toolbar, last = status bar; column 0 is the rail.
    /// </summary>
    private void ApplyShellLayout()
    {
        var metrics = ShellLayoutMetrics.For(_settings.ShellLayout);
        if (Content is System.Windows.Controls.Grid root && root.RowDefinitions.Count >= 2)
        {
            root.RowDefinitions[0].Height = new GridLength(metrics.ToolbarHeight);
            root.RowDefinitions[root.RowDefinitions.Count - 1].Height = new GridLength(metrics.StatusBarHeight);
        }
        StatusBar.Visibility = metrics.StatusBarVisible && !_focusMode
            ? Visibility.Visible : Visibility.Collapsed;
        StatusPill.Visibility = metrics.StatusPillVisible && !_focusMode
            ? Visibility.Visible : Visibility.Collapsed;
        StandardLayoutItem.IsChecked = _settings.ShellLayout == ShellLayout.Standard;
        CompactFocusItem.IsChecked = _settings.ShellLayout == ShellLayout.CompactFocus;
        LeftRailLayoutItem.IsChecked = _settings.ShellLayout == ShellLayout.LeftRail;
        ApplyRailChrome(metrics);
        // Left Rail: the rail carries navigation, the Arena modes,
        // Downloads, profile switching and the ⋯ menu, so the top
        // strip keeps only the title/address and the zoom cluster —
        // the thin strip the layout promises. Every other layout
        // shows the full strips. (The pin and Open-in-browser stay
        // one ⋯-menu click away in that layout.)
        var rail = metrics.RailVisible;
        LeftStrip.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        PinButton.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        BrowserButton.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        MenuButton.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// The Left Rail's column and visibility, resolved against the
    /// window's transient states: focus mode and full screen hide ALL
    /// chrome, the rail included, and leaving either restores the rail
    /// when the active layout wants one. Called from ApplyShellLayout
    /// (layout changes), SetFocusMode and SetFullScreen, so every path
    /// that changes any of those inputs re-resolves it.
    /// </summary>
    private void ApplyRailChrome(ShellLayoutMetrics metrics)
    {
        var show = metrics.RailVisible && !_focusMode && !_isFullScreen;
        LeftRail.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        RailColumn.Width = new GridLength(show ? metrics.RailWidth : 0);
    }
}

using System.Windows;
using MenuItem = System.Windows.Controls.MenuItem;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// MainWindow, layout half (Phase 3 split): shell-layout application
/// (Standard / Compact Focus / Left Rail), focus mode, and full screen.
/// State stays on the window; this file only groups the methods that
/// rearrange its chrome. No behaviour change in the split.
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

    /// <summary>Shell layout choice (v0.2.0 — the ⋯-menu twin of the Settings Appearance picker), persisted at once like the pin toggle. The Compact Focus item keeps toggle behaviour: unticking it returns to Standard. The other two items select their layout outright.</summary>
    private void OnToggleCompactFocusLayout(object sender, RoutedEventArgs e) =>
        SetShellLayout(CompactFocusItem.IsChecked ? ShellLayout.CompactFocus : ShellLayout.Standard);

    private void OnSelectStandardLayout(object sender, RoutedEventArgs e) => SetShellLayout(ShellLayout.Standard);

    private void OnSelectLeftRailLayout(object sender, RoutedEventArgs e) => SetShellLayout(ShellLayout.LeftRail);

    private void SetShellLayout(ShellLayout layout)
    {
        _settings.ShellLayout = layout;
        ApplyShellLayout();
        SaveSettings();
        SetStatus(layout switch
        {
            ShellLayout.CompactFocus => "Compact Focus layout — slim toolbar, status pill in the corner",
            ShellLayout.LeftRail => "Left Rail layout — navigation rail on the left, status bar along the bottom",
            _ => "Standard layout — toolbar and status bar",
        });
    }

    // #6 Focus / compact mode (F8). Session-only, never persisted.
    private void OnToggleFocusMode(object sender, RoutedEventArgs e) =>
        SetFocusMode(sender is MenuItem ? FocusItem.IsChecked : !_focusMode);

    private void SetFocusMode(bool on)
    {
        _focusMode = on;
        FocusItem.IsChecked = on;
        Toolbar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        // Leaving focus mode restores the chrome the LAYOUT wants:
        // the status bar in Standard and Left Rail, the pill in
        // Compact Focus.
        var layoutMetrics = ShellLayoutMetrics.For(_settings.ShellLayout);
        StatusBar.Visibility = !on && layoutMetrics.StatusBarVisible
            ? Visibility.Visible : Visibility.Collapsed;
        StatusPill.Visibility = !on && layoutMetrics.StatusPillVisible
            ? Visibility.Visible : Visibility.Collapsed;
        // The rail is chrome too: focus mode hides it, and exiting
        // restores it when the layout is Left Rail.
        ApplyRailChrome(layoutMetrics);
        if (on) SetStatus(Strings.Get("Focus_mode_press_F8_or_Esc"));
    }

    private void SetFullScreen(bool on)
    {
        if (on == _isFullScreen) return;
        if (on)
        {
            _preFullScreenState = WindowState;
            _preFullScreenStyle = WindowStyle;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            Toolbar.Visibility = Visibility.Collapsed;
        }
        else
        {
            WindowStyle = _preFullScreenStyle;
            WindowState = _preFullScreenState;
            Toolbar.Visibility = _focusMode ? Visibility.Collapsed : Visibility.Visible;
        }
        _isFullScreen = on;
        // Full screen hides the rail with the rest of the chrome;
        // leaving it restores the rail when the layout wants one.
        ApplyRailChrome(ShellLayoutMetrics.For(_settings.ShellLayout));
    }
}

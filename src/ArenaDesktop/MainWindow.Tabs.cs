using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Windows.Threading;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Button = System.Windows.Controls.Button;
using StackPanel = System.Windows.Controls.StackPanel;
using MenuItem = System.Windows.Controls.MenuItem;
using TextChangedEventArgs = System.Windows.Controls.TextChangedEventArgs;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// MainWindow, multi-view tabs half (docs/MULTI_VIEW_TABS.md), split
/// out of MainWindow.xaml.cs: the ACTIVE-tab WebView2 field cluster
/// (Browser is repointed on every tab switch; every tab view is
/// created from the profile’s ONE environment, so sign-in is
/// shared), the tab set, and tab create / close / switch / reopen.
/// Pure move from MainWindow.xaml.cs — no logic changed.
/// </summary>
public partial class MainWindow
{
    // Multi-view tabs (docs/MULTI_VIEW_TABS.md): Browser is the
    // ACTIVE tab's WebView2 control — the field is repointed on every
    // tab switch, so the window's many call sites keep meaning "the
    // page the user is looking at". Every tab's view is created from
    // the profile's ONE environment (_env), so sign-in is shared.
    // Assigned in the constructor before anything can read it.
    private Microsoft.Web.WebView2.Wpf.WebView2 Browser = null!;

    private CoreWebView2Environment? _env;

    private readonly Dictionary<string, TabView> _views = new();

    private TabView? _activeView;

    private TabSet Tabs
    {
        get
        {
            var id = _settings.ActiveProfileId;
            if (!_settings.OpenTabsByProfile.TryGetValue(id, out var set) || set is null)
            {
                set = new TabSet();
                _settings.OpenTabsByProfile[id] = set;
            }
            return set;
        }
    }

    private bool _switchingTab;

    private void EnsureInitialTab()
    {
        if (Tabs.Tabs.Count == 0)
            Tabs.Open(_settings.ActiveLastUrl ?? UrlPolicy.HomeUrl);
    }

    /// <summary>
    /// Create a tab's view control (no core yet — that is ensured
    /// against the shared environment when the tab is shown) and
    /// register it with Core's live-view bookkeeping, disposing the
    /// evicted least-recently-used background view when the cap is
    /// exceeded. The control is NOT placed in the window here; the
    /// caller puts the active tab's control into WebFocusRing.
    /// </summary>
    private TabView CreateTabView(BrowserTab tab)
    {
        var control = new Microsoft.Web.WebView2.Wpf.WebView2
        {
            DefaultBackgroundColor = ThemeManager.BrowserBackground,
        };
        System.Windows.Automation.AutomationProperties.SetName(control, Strings.Get("Arena_web_content"));
        // S6 #58 focus ring: named handlers, re-attached per control.
        control.GotKeyboardFocus += OnBrowserGotKeyboardFocus;
        control.LostKeyboardFocus += OnBrowserLostKeyboardFocus;
        control.ZoomFactorChanged += (s, _) =>
        {
            // The zoom label belongs to the visible page only.
            if (s is Microsoft.Web.WebView2.Wpf.WebView2 c && ReferenceEquals(c, Browser))
                ZoomLabel.Text = ZoomMath.FormatPercent(c.ZoomFactor);
        };
        var view = new TabView { TabId = tab.Id, Control = control };
        _views[tab.Id] = view;
        if (Tabs.RegisterLiveView(tab.Id) is { } evictId && _views.TryGetValue(evictId, out var evicted))
        {
            _log.Info($"Tab view cap reached: disposing the least-recently-used background view (tab '{evicted.TabId}')");
            DisposeTabView(evicted);
        }
        return view;
    }

    /// <summary>Dispose a tab's view and forget it in Core's bookkeeping. Never called on the active view by eviction (Core guarantees that); tab close disposes the active view only after activation has moved.</summary>
    private void DisposeTabView(TabView view)
    {
        _views.Remove(view.TabId);
        Tabs.UnregisterLiveView(view.TabId);
        if (ReferenceEquals(WebFocusRing.Child, view.Control))
            WebFocusRing.Child = null;
        try { view.Control.Dispose(); } catch { /* a dead view is why some callers are here */ }
    }

    /// <summary>The live view for a tab, or null when the tab is currently a state tab.</summary>
    private TabView? ViewForTab(string tabId) =>
        _views.TryGetValue(tabId, out var view) ? view : null;

    /// <summary>The live view owning a CoreWebView2 (event senders are cores), or null for the retry view / unknown cores.</summary>
    private TabView? ViewForCore(CoreWebView2? core) =>
        core is null ? null : _views.Values.FirstOrDefault(v => ReferenceEquals(v.Core, core));

    private bool IsActiveView(TabView? view) => view is not null && ReferenceEquals(view, _activeView);

    /// <summary>
    /// True when an event sender belongs to the active view — or to
    /// no tab view at all (the retry view), whose events have always
    /// driven the chrome. Chrome effects (status, overlay, titles)
    /// are gated on this; policy and durable-state effects are not.
    /// </summary>
    private bool SenderIsActive(object? sender) =>
        ViewForCore(sender as CoreWebView2) is not { } view || IsActiveView(view);

    /// <summary>
    /// Ensure a view's CoreWebView2 against the shared environment and
    /// wire it (the one WireView path — every tab gets identical
    /// settings and policy handlers by construction).
    /// </summary>
    private async Task EnsureTabViewCoreAsync(TabView view)
    {
        if (view.Core is not null || _env is null) return;
        await view.Control.EnsureCoreWebView2Async(_env);
        WireView(view);
        view.Control.ZoomFactor = EffectiveZoom();
        view.Ready = true;
    }

    /// <summary>
    /// Make a tab the visible one: swap its control into the focus
    /// ring, repoint Browser and the active-view mirrors, refresh the
    /// chrome from the incoming view, and — for a tab with no live
    /// view yet — create its view and navigate to its persisted URL.
    /// Background tabs' pages are never touched: they keep running.
    /// </summary>
    private async Task ShowActiveTabAsync()
    {
        var tab = Tabs.Active;
        if (tab is null) return;
        var view = ViewForTab(tab.Id) ?? CreateTabView(tab);
        _activeView = view;
        Browser = view.Control;
        if (!ReferenceEquals(WebFocusRing.Child, view.Control))
            WebFocusRing.Child = view.Control;
        _webReady = view.Ready;
        _pageTitle = tab.Title;
        _lastGoodUrl = view.LastGoodUrl;
        _micGrantedThisSession = view.MicGrantedThisSession;
        RefreshChromeFromActiveView();
        if (view.Core is null)
        {
            // No environment yet (locked launch, or init still in
            // flight): InitWebViewAsync creates the active view's
            // core with the full startup resolution when it runs.
            if (_env is null) return;
            _switchingTab = true;
            try
            {
                await EnsureTabViewCoreAsync(view);
                _webReady = view.Ready;
                view.Core?.Navigate(tab.Url);
            }
            catch (Exception ex)
            {
                _log.Warn($"Tab view init failed: {ex.GetType().Name}: {ex.Message}");
                ShowOverlay(
                    "Arena could not start",
                    $"Something went wrong starting the web view ({ex.Message}). " +
                    $"The log at {AppPaths.LogPath} has the details.",
                    "Retry", null);
            }
            finally { _switchingTab = false; }
        }
    }

    /// <summary>Repaint the window chrome (address, titles, nav buttons, zoom, overlay) from the active view's current state.</summary>
    private void RefreshChromeFromActiveView()
    {
        var view = _activeView;
        var src = view?.Control.Source?.ToString() ?? "";
        AddressText.Text = Uri.TryCreate(src, UriKind.Absolute, out var u) ? u.Host : src;
        TitleText.Text = string.IsNullOrWhiteSpace(_pageTitle) ? "Arena" : _pageTitle;
        ApplyWindowTitle();
        if (view is not null && view.Ready)
        {
            Overlay.Visibility = Visibility.Collapsed;
            ZoomLabel.Text = ZoomMath.FormatPercent(view.Control.ZoomFactor);
        }
        UpdateNavButtons();
    }

    private void RefreshTabStrip()
    {
        TabItems.Items.Clear();
        foreach (var tab in Tabs.Tabs)
        {
            var isActive = tab.Id == Tabs.ActiveTabId;
            var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            var button = new Button
            {
                Content = tab.DisplayTitle.Length > 28 ? tab.DisplayTitle[..27] + "…" : tab.DisplayTitle,
                Tag = tab.Id,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = new Thickness(2, 2, 0, 2),
                ToolTip = tab.DisplayTitle,
            };
            button.Click += OnTabClicked;
            System.Windows.Automation.AutomationProperties.SetName(button, $"{ShellStrings.Get(UiCulture, "tab.label")}: {tab.DisplayTitle}");
            panel.Children.Add(button);
            var close = new Button { Content = "×", Tag = tab.Id, Width = 20, Margin = new Thickness(0, 2, 2, 2), ToolTip = ShellStrings.Get(UiCulture, "tab.close.tip") };
            close.Click += OnTabCloseClicked;
            System.Windows.Automation.AutomationProperties.SetName(close, $"{ShellStrings.Get(UiCulture, "tab.close")} {tab.DisplayTitle}");
            panel.Children.Add(close);
            TabItems.Items.Add(panel);
        }
    }

    /// <summary>Copy the ACTIVE view's current page into its tab (the wrapper most callers mean).</summary>
    private void SyncActiveTabFromPage() => SyncTabFromView(_activeView);

    /// <summary>
    /// Copy one view's current page (URL + title) into its tab and
    /// persist when anything changed. Runs for background views too —
    /// a background tab's strip entry must name the page it is
    /// actually on — but never while a switch is mid-flight.
    /// </summary>
    private void SyncTabFromView(TabView? view)
    {
        if (_switchingTab || view is null || !view.Ready) return;
        var tab = Tabs.Tabs.FirstOrDefault(t => t.Id == view.TabId);
        if (tab is null) return;
        var src = view.Control.Source?.ToString() ?? "";
        var changed = false;
        if (src.Length > 0 && UrlPolicy.ClassifyNavigation(src) == LinkDisposition.InApp && tab.Url != src)
        {
            tab.Url = src;
            changed = true;
        }
        var title = view.Core?.DocumentTitle ?? "";
        if (title.Length > 0 && tab.Title != title)
        {
            tab.Title = title;
            changed = true;
        }
        if (changed)
        {
            RefreshTabStrip();
            SaveSettings();
        }
    }

    private void SwitchToTab(string tabId)
    {
        SyncActiveTabFromPage();
        if (!Tabs.Activate(tabId)) return;
        RefreshTabStrip();
        SaveSettings();
        _ = ShowActiveTabAsync();
    }

    private void OnTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string id }) SwitchToTab(id);
    }

    private void OnTabCloseClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string id }) CloseTab(id);
    }

    private void OnNewTab(object sender, RoutedEventArgs e) => OpenNewTab();

    private void OpenNewTab()
    {
        SyncActiveTabFromPage();
        Tabs.Open(UrlPolicy.HomeUrl);
        RefreshTabStrip();
        SaveSettings();
        _ = ShowActiveTabAsync();
        SetStatus(ShellStrings.Get(UiCulture, "status.newtab"));
    }

    private void CloseActiveTab()
    {
        if (Tabs.Active is { } active) CloseTab(active.Id);
    }

    private void CloseTab(string tabId)
    {
        SyncActiveTabFromPage();
        var closing = ViewForTab(tabId);
        var wasActive = Tabs.ActiveTabId == tabId;
        var next = Tabs.Close(tabId);
        if (next is null)
            next = Tabs.Open(UrlPolicy.HomeUrl);
        // The closed tab's view dies with it (Tabs.Close already
        // forgot it in the live-view bookkeeping; DisposeTabView's
        // own unregister is then a no-op). A reopened tab gets a
        // fresh view at its persisted URL.
        if (closing is not null)
            DisposeTabView(closing);
        RefreshTabStrip();
        SaveSettings();
        if (wasActive)
            _ = ShowActiveTabAsync();
    }

    private bool ReopenClosedTab()
    {
        var tab = Tabs.ReopenClosed();
        if (tab is null) return false;
        RefreshTabStrip();
        SaveSettings();
        _ = ShowActiveTabAsync();
        return true;
    }
}

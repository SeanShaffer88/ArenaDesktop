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
/// MainWindow, find-in-page half, split out of MainWindow.xaml.cs:
/// the find bar show / close, the WebView2 find session, the match
/// count, and the whole-word / match-case options. Pure move from
/// MainWindow.xaml.cs — no logic changed.
/// </summary>
public partial class MainWindow
{
    private bool _findWholeWord;
    private bool _findMatchCase;

    private void OnFind(object sender, RoutedEventArgs e) => ShowFindBar();

    private void ShowFindBar()
    {
        FindBar.Visibility = Visibility.Visible;
        FindTextBox.Focus();
        FindTextBox.SelectAll();
        if (!string.IsNullOrEmpty(FindTextBox.Text))
            _ = StartFindAsync();
    }

    private async Task StartFindAsync()
    {
        if (!_webReady) return;
        try
        {
            var find = Browser.CoreWebView2.Find;
            var term = FindTextBox.Text;
            if (string.IsNullOrEmpty(term))
            {
                find.Stop();
                FindCountText.Text = "";
                return;
            }
            // Enhancement pack: whole-word and match-case are handed
            // straight to WebView2's finder (ShouldMatchWord /
            // IsCaseSensitive — the pinned SDK's own flags). The app
            // still never looks at page content itself.
            if (!FindOptionsPolicy.IsUsableTerm(term, 200, out var termProblem))
            {
                FindCountText.Text = termProblem ?? "";
                find.Stop();
                return;
            }
            var options = Browser.CoreWebView2.Environment.CreateFindOptions();
            options.FindTerm = term.Trim();
            options.ShouldHighlightAllMatches = true;
            options.SuppressDefaultFindDialog = true;
            options.IsCaseSensitive = _findMatchCase;
            options.ShouldMatchWord = _findWholeWord;
            await find.StartAsync(options);
            UpdateFindCount();
        }
        catch (Exception ex) { _log.Warn($"Find failed: {ex.Message}"); }
    }

    private void UpdateFindCount()
    {
        if (!_webReady || Browser.CoreWebView2 is null) return;
        var find = Browser.CoreWebView2.Find;
        if (string.IsNullOrEmpty(FindTextBox.Text)) { FindCountText.Text = ""; return; }
        // Enhancement pack: one shared formatter (Core) so the bar's
        // wording is pinned by tests and never invents a position.
        FindCountText.Text = FindOptionsPolicy.ProgressText(find.MatchCount, find.ActiveMatchIndex);
        NextMatchButton.ToolTip = FindBarKeys.NextTooltip(find.MatchCount);
    }

    /// <summary>Enhancement pack: the find bar's options popup, anchored to its button.</summary>
    private void OnFindOptionsPopup(object sender, RoutedEventArgs e)
    {
        FindWholeWordItem.IsChecked = _findWholeWord;
        FindMatchCaseItem.IsChecked = _findMatchCase;
        FindOptionsMenu.PlacementTarget = FindOptionsButton;
        FindOptionsMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        FindOptionsMenu.IsOpen = true;
    }

    /// <summary>Enhancement pack: re-run the find with the new option — the count on screen would otherwise describe the old rules.</summary>
    private void OnFindOptionChanged(object sender, RoutedEventArgs e)
    {
        _findWholeWord = FindWholeWordItem.IsChecked;
        _findMatchCase = FindMatchCaseItem.IsChecked;
        FindOptionsButton.ToolTip = FindOptionsPolicy.OptionsSummary(_findWholeWord, _findMatchCase) is { Length: > 0 } summary
            ? $"Find options — {summary}"
            : "Find options: whole word and match case";
        _log.Info($"Find options: whole word {(_findWholeWord ? "on" : "off")}, match case {(_findMatchCase ? "on" : "off")}");
        _ = StartFindAsync();
    }

    private void OnFindTextChanged(object sender, TextChangedEventArgs e) => _ = StartFindAsync();

    private void OnFindTextKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) OnFindPrevious(this, e);
            else OnFindNext(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFindBar();
            e.Handled = true;
        }
    }

    private void OnFindNext(object sender, RoutedEventArgs e)
    { if (_webReady) Browser.CoreWebView2.Find.FindNext(); }

    private void OnFindPrevious(object sender, RoutedEventArgs e)
    { if (_webReady) Browser.CoreWebView2.Find.FindPrevious(); }

    private void OnFindClose(object sender, RoutedEventArgs e) => CloseFindBar();

    private void CloseFindBar()
    {
        try { if (_webReady) Browser.CoreWebView2.Find.Stop(); } catch { /* cosmetic */ }
        FindBar.Visibility = Visibility.Collapsed;
        Browser.Focus();
    }
}

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Data;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// SettingsWindow, shortcuts half (S6 + S11), split out of
/// SettingsWindow.xaml.cs: the zoom-range combos, per-action
/// shortcut capture and reset, and the global-hotkey editor.
/// Pure move from SettingsWindow.xaml.cs — no logic changed.
/// </summary>
public partial class SettingsWindow
{
    // ───────────────────────── S6: zoom range + shortcut remapping ─────────────────────────

    /// <summary>(Re)fill both zoom combos from the step table for the working extended-range choice (S6 #57), keeping any current selections by percent text.</summary>
    private void RebuildZoomCombos()
    {
        var zoomText = ZoomCombo.SelectedItem as string;
        var profileText = ProfileZoomCombo.SelectedItem as string;
        ZoomCombo.Items.Clear();
        ProfileZoomCombo.Items.Clear();
        foreach (var step in ZoomMath.StepsFor(_working.ExtendedZoomRange))
        {
            ZoomCombo.Items.Add(ZoomMath.FormatPercent(step));
            ProfileZoomCombo.Items.Add(ZoomMath.FormatPercent(step));
        }
        if (zoomText is not null && ZoomCombo.Items.Contains(zoomText))
            ZoomCombo.SelectedItem = zoomText;
        if (profileText is not null && ProfileZoomCombo.Items.Contains(profileText))
            ProfileZoomCombo.SelectedItem = profileText;
    }

    /// <summary>Extended zoom range toggle (S6 #57): write-through, and both zoom combos rebuild from the matching step table.</summary>
    private void OnExtendedZoomChanged(object sender, RoutedEventArgs e)
    {
        _working.ExtendedZoomRange = ExtendedZoomCheck.IsChecked == true;
        RebuildZoomCombos();
        var current = ZoomMath.FormatPercent(_working.ZoomFactor);
        ZoomCombo.SelectedItem = ZoomCombo.Items.Contains(current) ? current : "100%";
        UpdateProfileButtons();
    }

    /// <summary>The action whose key is being captured right now (S6 #53), or null.</summary>
    private string? _capturingActionId;

    private void RebuildShortcutRows()
    {
        ShortcutRows.Children.Clear();
        foreach (var action in ShortcutCatalog.Remappable)
        {
            var gesture = ShortcutBindings.EffectiveGesture(action.Id, _working.ShortcutOverrides);
            var hasOverride = _working.ShortcutOverrides.ContainsKey(action.Id);
            var row = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Margin = new Thickness(0, 3, 0, 3),
            };
            row.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = action.Name,
                Width = 170,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var keyButton = new System.Windows.Controls.Button
            {
                Content = gesture.DisplayText(),
                Width = 150,
                Tag = action.Id,
                ToolTip = Strings.Format("Click_then_press_the_new_keys", action.Name),
            };
            keyButton.Click += OnCaptureShortcut;
            System.Windows.Automation.AutomationProperties.SetName(keyButton, $"{action.Name}: {gesture.DisplayText()}");
            row.Children.Add(keyButton);
            var reset = new System.Windows.Controls.Button
            {
                Content = Strings.Get("Reset"),
                Width = 64,
                Margin = new Thickness(8, 0, 0, 0),
                IsEnabled = hasOverride,
                Tag = action.Id,
                ToolTip = Strings.Format("Put_arg0_back_to_arg1", action.Name, action.DisplayGestures),
            };
            reset.Click += OnResetShortcut;
            System.Windows.Automation.AutomationProperties.SetName(reset, $"{Strings.Get("Reset")}: {action.Name}");
            row.Children.Add(reset);
            ShortcutRows.Children.Add(row);
        }
    }

    private void OnCaptureShortcut(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.Tag is not string actionId)
            return;
        _capturingActionId = actionId;
        button.Content = Strings.Get("Press_keys_Esc_cancels");
        ShortcutStatus.Text = "";
        button.Focus();
    }

    /// <summary>
    /// Window-level capture: while a shortcut button is armed, the next
    /// real key press becomes that action's gesture (Esc cancels, Tab
    /// just leaves capture so keyboard users are never trapped).
    /// Modifier-only presses are ignored — a gesture needs a real key.
    /// The S11 global-hotkey capture rides the same preamble; only the
    /// validation/application at the end differs (Core's GlobalHotkey
    /// instead of ShortcutBindings).
    /// </summary>
    private void OnSettingsPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_capturingActionId is null && !_capturingGlobalHotkey)
            return;
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (key == System.Windows.Input.Key.Tab)
        {
            CancelCapture();
            return; // not handled — focus moves on as usual
        }
        e.Handled = true;
        if (key == System.Windows.Input.Key.Escape)
        {
            CancelCapture();
            return;
        }
        if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
            or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
            or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
            or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin
            or System.Windows.Input.Key.System)
            return; // wait for the real key
        var keyboard = System.Windows.Input.Keyboard.Modifiers;
        var mods = GestureModifiers.None;
        if (keyboard.HasFlag(System.Windows.Input.ModifierKeys.Control)) mods |= GestureModifiers.Control;
        if (keyboard.HasFlag(System.Windows.Input.ModifierKeys.Alt)) mods |= GestureModifiers.Alt;
        if (keyboard.HasFlag(System.Windows.Input.ModifierKeys.Shift)) mods |= GestureModifiers.Shift;
        var gesture = new ShortcutGesture(mods, key.ToString());

        if (_capturingGlobalHotkey)
        {
            _capturingGlobalHotkey = false;
            var okGlobal = GlobalHotkey.TrySetGesture(_working.ShortcutOverrides, gesture, out var globalError);
            if (okGlobal)
                _working.GlobalHotkeyGesture = gesture.Format();
            RefreshGlobalHotkeyControls(okGlobal
                ? $"Global hotkey is now {gesture.DisplayText()} — it applies when you choose OK."
                : globalError ?? "");
            return;
        }

        var actionId = _capturingActionId!;
        var ok = ShortcutBindings.TrySet(
            _working.ShortcutOverrides, actionId, gesture,
            out var updated, out var error);
        // S11 composition rule: an in-app key may not take the global
        // hotkey's combination — RegisterHotKey would consume it
        // system-wide and the in-app binding would never fire.
        if (ok && gesture == EffectiveGlobalGesture())
        {
            ok = false;
            error = $"{gesture.DisplayText()} is the global show/hide hotkey — the two have to stay different.";
        }
        if (ok)
            _working.ShortcutOverrides = updated;
        _capturingActionId = null;
        RebuildShortcutRows();
        ShortcutStatus.Text = ok
            ? $"{ShortcutCatalog.Find(actionId)?.Name} now uses {ShortcutBindings.EffectiveGesture(actionId, _working.ShortcutOverrides).DisplayText()}."
            : error ?? "";
    }

    private void CancelCapture()
    {
        _capturingActionId = null;
        _capturingGlobalHotkey = false;
        RebuildShortcutRows();
        RefreshGlobalHotkeyControls();
    }

    // ───────────────────────── S11: the global hotkey editor (#96) ─────────────────────────

    /// <summary>True while the global-hotkey button is armed for capture.</summary>
    private bool _capturingGlobalHotkey;

    /// <summary>The working settings' effective global gesture: the stored one, or Core's default.</summary>
    private ShortcutGesture EffectiveGlobalGesture() =>
        _working.GlobalHotkeyGesture is { } text && ShortcutGesture.TryParse(text, out var parsed)
            ? parsed
            : GlobalHotkey.DefaultGesture;

    private void RefreshGlobalHotkeyControls(string? statusOverride = null)
    {
        GlobalHotkeyCheck.IsChecked = _working.GlobalHotkeyEnabled;
        GlobalHotkeyButton.Content = EffectiveGlobalGesture().DisplayText();
        GlobalHotkeyStatus.Text = statusOverride ?? _globalHotkeyStatus?.Invoke() ?? "";
    }

    private void OnCaptureGlobalHotkey(object sender, RoutedEventArgs e)
    {
        _capturingGlobalHotkey = true;
        GlobalHotkeyButton.Content = Strings.Get("Press_keys_Esc_cancels");
        GlobalHotkeyStatus.Text = "";
        GlobalHotkeyButton.Focus();
    }

    private void OnResetGlobalHotkey(object sender, RoutedEventArgs e)
    {
        _working.GlobalHotkeyGesture = null;
        RefreshGlobalHotkeyControls(
            $"Global hotkey is back to {GlobalHotkey.DefaultGesture.DisplayText()} — it applies when you choose OK.");
    }

    private void OnResetShortcut(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string actionId })
        {
            _working.ShortcutOverrides = ShortcutBindings.Without(_working.ShortcutOverrides, actionId);
            ShortcutStatus.Text = "";
            RebuildShortcutRows();
        }
    }

    private void OnResetAllShortcuts(object sender, RoutedEventArgs e)
    {
        _working.ShortcutOverrides.Clear();
        ShortcutStatus.Text = Strings.Get("All_shortcuts_are_back_to_their");
        RebuildShortcutRows();
    }

    private void OnOpenShortcutsList(object sender, RoutedEventArgs e)
    {
        var dialog = new ShortcutsWindow(_working) { Owner = this };
        FocusReturn.ShowDialog(dialog);
    }
}

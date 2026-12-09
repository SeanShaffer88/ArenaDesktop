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
/// MainWindow, settings persistence half, split out of MainWindow.xaml.cs:
/// the coalesced save, the close path, and the saved placement and zoom.
/// Pure move from MainWindow.xaml.cs — no logic changed.
/// </summary>
public partial class MainWindow
{
    // Hardening pack: ordinary saves are coalesced (a navigation every
    // few seconds must not rewrite settings.json each time), forced saves
    // are not, and the tally is a Diagnostics fact.
    private readonly SaveCoalescer _saveCoalescer = new();
    private readonly SettingsWriteStats _saveStats = new();
    private DispatcherTimer? _saveTimer;

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _idleLockTimer?.Stop();
        _watchdogTimer?.Stop();
        _saveTimer?.Stop();
        // Force: this is the last moment the state can be written.
        FlushSettings();
        if (!_reallyExit && _settings.CloseToTray)
        {
            e.Cancel = true;
            HideToTray(showBalloon: true);
            return;
        }
        _tray.Dispose();
        System.Windows.Application.Current.Shutdown();
    }

    private void ExitApp()
    {
        _reallyExit = true;
        Close();
    }

    /// <summary>The active profile object (never null after Sanitized).</summary>
    private AccountProfile? ActiveProfile() =>
        _settings.Profiles.FirstOrDefault(p => p.Id == _settings.ActiveProfileId);

    /// <summary>The zoom this launch runs at (S3 #26): the active profile's override, else the shared zoom. S6 #57: clamped to the extended range when that setting is on.</summary>
    private double EffectiveZoom() =>
        Profiles.EffectiveZoom(ActiveProfile(), _settings.ZoomFactor, _settings.ExtendedZoomRange);

    /// <summary>
    /// Where a zoom value belongs (S3 #26): when the active profile has a
    /// zoom override, zoom changes update the OVERRIDE and the shared
    /// zoom is left alone; without an override they update the shared
    /// zoom, as they always have.
    /// </summary>
    private void PersistZoom(double zoom)
    {
        var active = ActiveProfile();
        if (active?.ZoomFactor is not null)
            active.ZoomFactor = ZoomMath.Clamp(zoom, _settings.ExtendedZoomRange);
        else
            _settings.ZoomFactor = ZoomMath.Clamp(zoom, _settings.ExtendedZoomRange);
    }

    // ───────────────────────── placement / settings ─────────────────────────

    private void ApplySavedPlacement()
    {
        // Per-profile placement (v0.5.0, S1 #8): the active profile's entry,
        // migrated from the legacy global fields by Sanitized().
        var placement = _settings.ActivePlacement;
        Width = placement.Width;
        Height = placement.Height;
        if (placement.Left is { } left && placement.Top is { } top)
        {
            // Multi-monitor clamp (S6 #60): the saved spot is checked
            // against the monitors connected NOW (each converted to
            // DIPs at its own scale). A monitor that has gone away
            // since the placement was saved pulls the window onto the
            // primary instead of restoring it into the void; the
            // 80x40 minimum-visible rule matches the old virtual-screen
            // check this replaces.
            var saved = new ScreenRect(left, top, placement.Width, placement.Height);
            var clamped = PlacementClamp.Clamp(saved, MonitorRects.AllInDip());
            Left = clamped.Left;
            Top = clamped.Top;
            if (clamped != saved)
                _log.Info("Saved window placement was off the connected monitors; clamped onto the primary monitor");
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (placement.Maximized)
            WindowState = WindowState.Maximized;
        ZoomLabel.Text = ZoomMath.FormatPercent(EffectiveZoom());
    }

    /// <summary>
    /// An ordinary save request: remember the state, then write it — at
    /// once when nothing has been written recently, otherwise on a short
    /// timer (hardening pack). Nothing is ever dropped: a deferred write
    /// is retried by <see cref="OnSaveTimerTick"/> and forced out by
    /// <see cref="FlushSettings"/> on the paths that cannot wait.
    /// </summary>
    private void SaveSettings()
    {
        if (!_saveCoalescer.Request(DateTimeOffset.UtcNow))
        {
            _saveStats.NoteDeferred();
            if (_saveTimer is null)
            {
                _saveTimer = new DispatcherTimer { Interval = SaveCoalescer.MinInterval };
                _saveTimer.Tick += OnSaveTimerTick;
            }
            if (!_saveTimer.IsEnabled)
                _saveTimer.Start();
            return;
        }
        WriteSettingsNow();
    }

    private void OnSaveTimerTick(object? sender, EventArgs e)
    {
        if (!_saveCoalescer.IsDue(DateTimeOffset.UtcNow))
            return;
        _saveTimer?.Stop();
        WriteSettingsNow();
    }

    /// <summary>
    /// Write the settings immediately, whatever the coalescer thinks —
    /// for closing, profile switches, and anything the user just
    /// confirmed. Safe to call when nothing is pending.
    /// </summary>
    private void FlushSettings()
    {
        // Unconditional on purpose: every caller is a moment where losing
        // the state would be visible (closing, switching profile, locking
        // the app). TakePending exists so a pending flag never outlives
        // the write that satisfies it.
        _saveCoalescer.TakePending();
        _saveTimer?.Stop();
        WriteSettingsNow();
    }

    private void WriteSettingsNow()
    {
        try
        {
            var bounds = RestoreBounds;
            if (!bounds.IsEmpty)
            {
                _settings.SetActivePlacement(new WindowPlacement
                {
                    Left = bounds.Left,
                    Top = bounds.Top,
                    Width = bounds.Width,
                    Height = bounds.Height,
                    Maximized = WindowState == WindowState.Maximized,
                });
            }
            if (_webReady)
            {
                PersistZoom(Browser.ZoomFactor);
                var source = Browser.Source?.ToString();
                if (source is not null
                    && UrlPolicy.ClassifyNavigation(source) == LinkDisposition.InApp
                    && Uri.TryCreate(source, UriKind.Absolute, out var u)
                    && UrlPolicy.IsInAppHost(u.Host))
                {
                    // Per-profile restore (v0.3.1): never record one
                    // profile's page as another profile's start page.
                    _settings.LastUrlByProfile[_settings.ActiveProfileId] = source;
                }
            }
            SettingsStore.Save(AppPaths.SettingsPath, _settings);
            _saveCoalescer.MarkWritten(DateTimeOffset.UtcNow);
            _saveStats.NoteWrite();
            // S8 #79: saves are frequent (every navigation), so the
            // backup service applies its once-a-day throttle itself.
            BackupService.MaybeAutoBackup(_log);
        }
        catch (Exception ex)
        {
            _saveStats.NoteFailure();
            _log.Warn($"Settings save failed: {ex.Message}");
        }
    }
}

using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ArenaDesktop.Core;

namespace ArenaDesktop;

/// <summary>
/// MainWindow, README screenshot capture half: the
/// <c>--capture-screenshots</c> CI mode. The capture visits the
/// surfaces in <see cref="ScreenshotCapturePlan"/> in order, opens
/// each one through the same public door a user takes (the pane
/// opener, the palette opener, the Settings opener, the Diagnostics
/// handler), lets it settle, and photographs the real window with
/// PrintWindow — the one capture route that includes the WebView2
/// child window's own pixels. Nothing here runs in a normal launch:
/// App enters this path only when the flag names a folder.
/// </summary>
public partial class MainWindow
{
    // PW_RENDERFULLCONTENT: ask Windows to render the whole window,
    // hosted child windows (WebView2) included, into the bitmap —
    // a plain PrintWindow call leaves HWND-hosted content blank.
    private const uint PwRenderFullContent = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);

    /// <summary>
    /// Photograph every surface in the capture plan into
    /// <paramref name="folder"/>. Returns one log line per surface —
    /// the caller (App's capture mode) logs them and turns any
    /// FAILED line into a non-zero exit, so a broken surface fails
    /// the CI capture run instead of shipping a missing screenshot.
    /// The window must already be shown with WebView2 ready.
    /// </summary>
    public async Task<IReadOnlyList<string>> CaptureReadmeScreenshotsAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var lines = new List<string>();

        // A fixed, generous size: the same frame for every capture,
        // wide enough that the Battle Lab split keeps both panes.
        if (WindowState == WindowState.Maximized)
            WindowState = WindowState.Normal;
        Width = 1280;
        Height = 800;
        Left = 40;
        Top = 40;
        Activate();
        await Task.Delay(1000);

        foreach (var step in ScreenshotCapturePlan.Steps)
        {
            var path = Path.Combine(folder, step.FileName);
            try
            {
                switch (step.Surface)
                {
                    case "main-window":
                        CaptureWindowToPng(this, path);
                        break;
                    case "battle-lab":
                        OpenBattleLabPane();
                        await Task.Delay(1500);
                        CaptureWindowToPng(this, path);
                        HideSidePane();
                        await Task.Delay(500);
                        break;
                    case "command-palette":
                        await CaptureDialogAsync<CommandPaletteWindow>(
                            () => OpenCommandPaletteWindow(), path);
                        break;
                    case "settings":
                        await CaptureDialogAsync<SettingsWindow>(
                            () => OpenSettingsWindow(), path);
                        break;
                    case "diagnostics":
                        await CaptureDialogAsync<DiagnosticsWindow>(
                            () => OnDiagnostics(this, new RoutedEventArgs()), path);
                        break;
                    default:
                        throw new InvalidOperationException($"Unknown capture surface '{step.Surface}'.");
                }
                lines.Add($"CAPTURE: {step.Surface} -> {step.FileName}");
            }
            catch (Exception ex)
            {
                lines.Add($"CAPTURE FAILED ({step.Surface}): {ex.Message}");
            }
        }
        return lines;
    }

    /// <summary>
    /// Open one of the shell's modal windows without blocking on it
    /// (the openers run ShowDialog, so the call goes through the
    /// dispatcher and this method polls for the window instead),
    /// photograph it once it has settled, then close it.
    /// </summary>
    private async Task CaptureDialogAsync<TWindow>(Action open, string path)
        where TWindow : Window
    {
        // Fire and forget on purpose: the opener blocks in ShowDialog,
        // and WaitForWindowAsync below is the synchronization point.
        _ = Dispatcher.BeginInvoke(open);
        var dialog = await WaitForWindowAsync<TWindow>(TimeSpan.FromSeconds(20));
        if (dialog is null)
            throw new InvalidOperationException($"{typeof(TWindow).Name} did not appear.");
        dialog.Activate();
        await Task.Delay(1500);
        CaptureWindowToPng(dialog, path);
        dialog.Close();
        await Task.Delay(500);
    }

    private static async Task<TWindow?> WaitForWindowAsync<TWindow>(TimeSpan timeout)
        where TWindow : Window
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var found = System.Windows.Application.Current.Windows.OfType<TWindow>()
                .FirstOrDefault(w => w.IsVisible);
            if (found is not null)
                return found;
            await Task.Delay(200);
        }
        return null;
    }

    /// <summary>
    /// Render one window, at its real on-screen size, into a PNG.
    /// Throws when Windows hands back nothing usable — a silent
    /// blank file must never pass for a screenshot.
    /// </summary>
    private static void CaptureWindowToPng(Window window, string path)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect))
            throw new InvalidOperationException("The window has no drawable bounds.");
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException($"The window bounds are empty ({width}x{height}).");

        using var bitmap = new System.Drawing.Bitmap(width, height);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            var hdc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(hwnd, hdc, PwRenderFullContent))
                    throw new InvalidOperationException("PrintWindow refused the window.");
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }
        }
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }
}

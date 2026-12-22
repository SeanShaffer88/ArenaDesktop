using ArenaDesktop.Core;
using Microsoft.Web.WebView2.Core;

namespace ArenaDesktop;

/// <summary>
/// The shell half of the scoped shared-folder bridge (Core:
/// <see cref="SharedFolderBridge"/> / <see cref="SharedFolderService"/>).
/// This is the app's ONE script-injection / page-message surface, and
/// it exists only under the user's explicit exception (DECISIONS.md,
/// 2026-12-01): sharing off by default, one picked folder, read-only.
///
/// Per live tab view it:
/// - subscribes (once) to WebMessageReceived — subscribed even while
///   sharing is off, so turning sharing on takes effect without
///   recreating views; the handler itself answers nothing unless
///   sharing is on at message time;
/// - registers the injection script while sharing is on, and removes
///   it when sharing turns off.
///
/// Origin locking is two-layer: the script defines
/// window.ArenaDesktopFiles only when location.origin is exactly
/// https://arena.ai, and this handler refuses every message whose
/// Source is not exactly that origin (the source is WebView2's fact,
/// not the page's claim). Only the main window's Arena tab views are
/// wired — secondary windows never are.
/// </summary>
internal sealed class SharedFolderBridgeHost
{
    private readonly Func<AppSettings> _settings;
    private readonly Action<string, string> _audit;
    private readonly Action<string> _logWarn;

    public SharedFolderBridgeHost(
        Func<AppSettings> settings,
        Action<string, string> audit,
        Action<string> logWarn)
    {
        _settings = settings;
        _audit = audit;
        _logWarn = logWarn;
    }

    /// <summary>
    /// Bring one view's bridge state in line with the current
    /// settings: handler subscribed once; script present exactly
    /// while sharing is on. Safe to call on every WireView and every
    /// settings change. Script changes apply to documents loaded
    /// afterwards; the handler's per-message checks apply at once,
    /// so turning sharing off stops answers immediately even on a
    /// page that still holds the API.
    /// </summary>
    public async Task ApplyAsync(TabView view)
    {
        var core = view.Core;
        if (core is null)
            return;
        try
        {
            if (!view.BridgeWired)
            {
                core.WebMessageReceived += (_, e) => OnWebMessageReceived(view, e);
                view.BridgeWired = true;
            }
            var enabled = SharedFolderBridge.IsEnabled(_settings());
            if (enabled && view.BridgeScriptId is null)
            {
                view.BridgeScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    SharedFolderBridge.InjectionScript);
            }
            else if (!enabled && view.BridgeScriptId is not null)
            {
                core.RemoveScriptToExecuteOnDocumentCreated(view.BridgeScriptId);
                view.BridgeScriptId = null;
            }
        }
        catch (Exception ex)
        {
            _logWarn($"Shared folder bridge wiring failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void OnWebMessageReceived(TabView view, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var core = view.Core;
        if (core is null)
            return;
        var settings = _settings();
        // Off means silent: a page that still holds the API (loaded
        // while sharing was on) gets no answer at all.
        if (!SharedFolderBridge.IsEnabled(settings))
            return;
        // The deciding check: the message's source origin must be
        // exactly Arena. Anything else is refused and logged — a
        // sign-in page or a diverted frame never reaches the folder.
        if (!SharedFolderBridge.IsArenaOrigin(e.Source) || !SharedFolderBridge.IsArenaOrigin(core.Source))
        {
            _logWarn($"Shared folder bridge: refused a message from {UrlPolicy.RedactForLog(e.Source)}");
            return;
        }
        string json;
        try
        {
            json = e.WebMessageAsJson;
        }
        catch (Exception)
        {
            return; // not a JSON message — not ours
        }
        // Not every message on this channel is a bridge request
        // (ParseRequest returns null for anything without the
        // marker); those are ignored, never answered.
        var request = SharedFolderBridge.ParseRequest(json);
        if (request is null)
            return;
        var service = new SharedFolderService(settings.SharedFolderPath, _audit);
        var response = SharedFolderBridge.HandleParsed(service, request);
        try
        {
            // The response targets the top-level WebView, not the sender frame.
            // Drop it if the top-level document has since left the named origin.
            if (SharedFolderBridge.IsArenaOrigin(core.Source))
                core.PostWebMessageAsJson(response);
        }
        catch (Exception ex)
        {
            _logWarn($"Shared folder bridge: reply failed: {ex.GetType().Name}: {ex.Message}");
        }
    }
}

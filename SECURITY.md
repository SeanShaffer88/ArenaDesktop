# Security

This document describes how ArenaDesktop is built to keep a signed-in
Arena (arena.ai) session safe inside a desktop window, what it does
not protect against, and how to report a problem. It describes the
code as shipped — every claim below names the place that enforces it,
so it can be checked rather than trusted.

## Threat model

ArenaDesktop is a shell around untrusted web content. The threats it
is designed against are:

- **Untrusted web content.** Pages, redirects, pop-ups and downloads
  served to the WebView2 control may be hostile or compromised, even
  when they arrive over HTTPS from a legitimate flow (sign-in and
  connector authorisation redirect through several providers).
- **Malicious URIs.** Links, command lines, Jump List tasks and
  `arenadesktop://` links can be supplied by other programs, web
  pages, documents or messages. Any of them may be crafted to try to
  make the app open an arbitrary address, run an unintended action,
  or crash the parser.
- **Tampered updates.** An installer downloaded from a release page
  could be corrupted in transit or replaced by an attacker who
  controls a mirror or a network path. An unverified installer must
  never run.
- **A hostile local process with the user's own rights** is out of
  scope: like any per-user Windows app, ArenaDesktop cannot defend
  the session against code already running as the same user. The app
  lock (below) raises the bar for a person with momentary physical
  access; it is not a boundary against malware.

## No script injection

**Policy: ArenaDesktop does not inject script into the Arena page,
and never executes code that arrived as web content — with one
documented exception: the opt-in shared-folder bridge described in
its own section below. Everything in this section describes the app
with that exception switched off, which is the default.**

How it is enforced:

- Apart from the shared-folder bridge's one constant script (below),
  the shell contains no call to
  `AddScriptToExecuteOnDocumentCreatedAsync` anywhere, and no
  `ExecuteScriptAsync` call that runs page- or user-supplied text.
  The single `ExecuteScriptAsync` call in the main window runs the
  constant `"1"` as a liveness ping for the renderer.
- No WebView2 host objects are exposed to page content
  (`AreHostObjectsAllowed` is never enabled and no
  `AddHostObjectToScript` call exists). Page content's only channel
  into the shell is the WebView2 events the shell explicitly handles
  (navigation, new-window, permission, download, certificate error,
  context menu) — plus, when the user has switched it on, the
  shared-folder bridge's message handler below.
- The one component that renders streamed content,
  `ArenaRenderView`, displays only a document the app itself
  generates locally (`NavigateToString`): all streamed text is
  HTML-escaped before rendering, the page carries a restrictive
  Content-Security-Policy, HTML widget previews run in a sandboxed
  frame with scripts disabled, and its `WebMessageReceived` handler
  parses messages defensively — malformed messages are ignored,
  never acted on beyond reporting a named block action (Copy / Run /
  Expand) to the host. The rendering engine itself never executes
  streamed code; what "Run" means is the host window's decision.
- The microphone test window follows the same pattern: a locally
  generated page, a defensive message handler, nothing remote.

## The shared-folder bridge — the one exception

Settings → Privacy & security offers **Share a local folder with
Arena (read-only)**, off by default. It exists so the user can let
an Arena chat work with files on their own PC. Turning it on is a
deliberate, documented exception to the no-bridge rule above — and
it is scoped so the exception stays small:

- **Off by default, and off means absent.** While the switch is off
  (or no folder is picked), no script is registered and the message
  handler answers nothing.
- **One folder, chosen by the user.** The bridge can only reach
  inside the single folder picked in Settings. There is no
  full-filesystem mode.
- **Read-only.** The page API offers exactly two operations —
  `list` and `read` (`window.ArenaDesktopFiles`). Nothing can be
  written, moved or deleted through it.
- **Origin-locked in both layers.** The injected script (a constant
  in `SharedFolderBridge` in Core) defines the API only when
  `location.origin` is exactly `https://arena.ai`. The native
  handler (`SharedFolderBridgeHost` in the shell) independently
  refuses every message whose WebView2-reported source is not
  exactly that origin. Sign-in hosts, subdomains, look-alike hosts and
  alternate ports never reach the folder. The top-level view must also
  be on that origin before a request is handled or a reply is delivered. Only the main window's Arena tab
  views are wired; secondary windows never are.
- **Path safety in Core** (`SharedFolderService`, fully
  unit-tested): every requested path is canonicalized and must stay
  inside the shared root — traversal (`..`), absolute paths and
  symlink/reparse escapes are refused. Reads are capped at
  256 KB and listings at 1,000 entries; files that look binary are
  refused rather than sent. The native bridge also bounds each message,
  its ID and relative path before doing filesystem work.
- **Filesystem calls are audit-logged** — served and refused alike — with
  the operation, the path relative to the shared folder, and the
  byte count. The shared folder's own absolute path is never
  written to the log.

What this changes, stated plainly: while sharing is on, any script
running on arena.ai — Arena's own code included — can list the
shared folder, see relative paths and file sizes, and read its text
files up to the caps above. This applies to code the page loads as well
as Arena's own code. Share a dedicated folder with only the copies you
intend to expose. Do not include keys, passwords, .env files or private
documents. The switch is off by default and Settings repeats the warning. Arena offers no sanctioned local-files
protocol, so this bridge is a local mechanism layered on the page:
whether Arena's agent actually calls it depends on Arena's page
behaviour (see KNOWN_LIMITATIONS.md).

## Streamed rendering and local commands

The separate rendering component escapes text, code, and HTML attribute
values. Its content policy allows only the fixed bridge script by its digest.
HTML previews use a sandbox without script or same-origin permission. Unit
tests check the output and malformed widgets; live WebView2 enforcement is a
separate check. The component does not execute a model's code. Its block
actions are data for a host to handle and are not routed to the process runner.

Git and script commands invoke the process runner only through local
desktop actions, not from the shared-folder bridge or Arena web content.

## WebView2 security settings

The main window's WebView2 is configured in `InitWebViewAsync`
(`src/ArenaDesktop/MainWindow.xaml.cs`); the second window applies
the same restrictions. The values that matter:

| Setting | Main window | Why |
| --- | --- | --- |
| `AreDevToolsEnabled` | `false` in Release builds (`true` only in Debug builds) | DevTools would let anyone script the live, signed-in session from the app's own window. |
| `IsBuiltInErrorPageEnabled` | `false` | Errors surface through the app's own plain-language UI, not a browser error page a hostile navigation could imitate. |
| `IsStatusBarEnabled` | `false` | No browser status bar to spoof link targets with. |
| `IsZoomControlEnabled` | `true` | Page zoom is a user accessibility feature; it grants the page nothing. |
| `AreBrowserAcceleratorKeysEnabled` | `true` | Standard browser keys (find, print, zoom) work; app shortcuts are handled by the shell first. |
| `IsScriptEnabled` | left at the WebView2 default (enabled) | Arena's own pages cannot run without script. The protection is not disabling Arena's script — it is that the shell adds none of its own and exposes no host bridge (see above). |
| `IsWebMessageEnabled` | default | With folder sharing off (the default), page messages have no effect in the main window. With it on, the one subscribed handler is the shared-folder bridge's, and it answers only messages from exactly `https://arena.ai` (see below). The render view and microphone test, which also subscribe, treat every message as untrusted input. |
| `IsPasswordAutosaveEnabled` / `IsGeneralAutofillEnabled` | the user's Settings choices (Privacy & security) | Autofill is the user's decision, applied per profile. |

Navigation is policy-checked, not assumed (`UrlPolicy` in
`ArenaDesktop.Core`, fully unit-tested):

- **Top-level navigation** loads only `https:` pages (plus `blob:`
  download URLs and `about:blank`). Plain HTTP and every non-web
  scheme (`file:`, `javascript:`, `data:`, …) are refused.
- **New-window requests** are stricter: only Arena and its known
  sign-in hosts (exact host or true subdomain — look-alikes such as
  `arena.ai.evil.com` never match) stay in the app; other http(s)
  links open in the user's default browser; everything else is
  refused.
- **Permissions** are granted automatically only for notifications
  and the microphone, and only when the requesting origin is exactly
  `https://arena.ai`. Everything else is refused rather than silently
  granted.
- **Certificate errors** are blocked in the app. The warning explains
  the failure; it cannot add a session exception.
- **Cleartext pop-ups** are blocked rather than opened in the external browser.
- **Logs** record scheme, host and path only (`RedactForLog`) — never
  a query string or fragment, which can carry tokens or chat content.

### WebView2 permissions — exactly what is exposed, and how to revoke it

Permission requests are decided by policy in Core (`UrlPolicy.IsAutoGrantedPermission`) and applied in the main window's `PermissionRequested` handler. There is no in-app permission prompt; the table below is the whole policy, and the same table is shown in Settings → Privacy & security (both come from `PermissionsTransparency` in Core):

| Feature | Policy | How to revoke |
| --- | --- | --- |
| Microphone | Auto-granted to `https://arena.ai` only; denied to every other origin | Settings → Privacy & security → Permissions: set microphone for arena.ai to Block, or clear site data |
| Notifications | Auto-granted to `https://arena.ai` only; denied to every other origin | Same permissions list (Block), or Windows notification settings |
| Camera | Never granted — denied to every origin, including arena.ai | Nothing to revoke; no grant is ever made, and denials are counted in the privacy report |
| Geolocation | Never granted — denied to every origin | Nothing to revoke |
| Clipboard | Page-driven inside the web view; the shell adds no clipboard access beyond the copy actions you invoke yourself | The app keeps no clipboard history |
| Downloads | Only into the folder and collision policy you chose; WebView2's own flyout is suppressed for the app's Downloads window | Settings → Downloads |
| Password autosave & autofill | WebView2's own features, on by default, stored inside the profile's WebView2 folder | Settings → Privacy & security toggles; clear site data to remove stored entries |

Saved per-origin choices live inside each WebView2 profile and are edited through the same Settings permissions manager (backed by the profile's own permission store, via `WebPrivacyGateway`). Denied requests are counted per kind + host in the privacy report — counts and host names only, never URLs.

### `arenadesktop://` links

Links are an allowlist, not a router (`LaunchIntent.ParseProtocolUri`
in `ArenaDesktop.Core`): a link can name only a fixed set of places
(the window, Home, Settings, Downloads, Battle Lab, the prompt pad,
the command palette, Help, a mode, or `profile/<id>` for a profile
that exists on this PC). A link can never carry a web address — any
query string, fragment, user-info or port is a refusal — and while
the app lock is engaged, links wait behind the lock like every other
intent. The parser is fuzz-tested with thousands of generated
malformed URIs (`UriFuzzingTests`): invalid input is refused, never
an unhandled exception.

### The app lock

The optional app lock stores only a PBKDF2-HMAC-SHA256 hash of the
credential (random salt, per-record iteration count) — never the
credential itself. A damaged lock record fails open with a logged
repair rather than locking the user out of their own app.

## Update verification

Updates are only ever offered from this project's GitHub Releases,
and only ever run after verification (`UpdateService` in the shell,
`Updates` / `SumsFile` in Core):

1. The checker reads the release list and picks the installer for
   this PC's architecture. A release with no `SHA256SUMS.txt`, or no
   entry in it for that installer, is **refused** — nothing is
   downloaded.
2. The installer downloads to a `.partial` file, never directly to a
   launchable name.
3. Its SHA-256 is computed and compared against the release's
   `SHA256SUMS.txt`. On mismatch the file is deleted, the user is
   told in plain words, and the installer is never launched. Only a
   verified file is renamed into place and offered to run, and only
   on the user's click.

**Code signatures:** ArenaDesktop's binaries are currently unsigned
(the project ships without a code-signing certificate), so Windows
SmartScreen may warn on first run and there is no publisher
signature to check. The SHA-256 verification above is therefore the
integrity guarantee for in-app updates; for a manual download,
compare the file's SHA-256 against the release's `SHA256SUMS.txt`
yourself (for example `Get-FileHash <file> -Algorithm SHA256` in
PowerShell) before running it, and only download from this
repository's Releases page. If signed builds are introduced, this
section will name the publisher and signature checks will be added
to the update path before the verified installer is launched.

## Reporting a vulnerability

Please do not open a public issue for a security problem. Use
GitHub's private vulnerability reporting for this repository
(**Security → Report a vulnerability** on
`github.com/SeanShaffer88/ArenaDesktop`), or, if that is unavailable,
contact the maintainer through their GitHub profile. Include the
version, what you did, what happened, and what you expected — a
redacted log excerpt (⋯ → Help → View log) helps, and the in-app log
viewer runs its own redaction check before anything is copied.
You will get an acknowledgement, and a fix will ship in a normal
release with the changelog noting the security fix once it is safe
to describe publicly.

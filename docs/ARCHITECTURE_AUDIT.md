# Architecture audit — the Custom, Modular, Self-Contained Engineering directive

Audit date: 2026-12-01 · Tree audited: main at v0.22.1 (`65a8555`) ·
Scope ruling: the directive applies **within** the deliberate stack —
C# / WPF + Microsoft's WebView2 SDK (DECISIONS.md, 2026-10-20; the
fork entry records the Core/shell split as the founding decision).
Nothing in this audit re-opens the stack choice.

Verdicts: **Complies** · **Gap fixed in this PR** · **Gap recorded**
(deliberately not fixed here, with the reason) · **Not applicable by
design** (conflicts with a recorded decision).

## The audit table

| # | Directive point | Verdict | Evidence |
|---|---|---|---|
| 1 | Surgical modularity, isolated failure domains | Complies | The founding split: `src/ArenaDesktop.Core` = all testable logic (plain .NET 10, no Windows APIs), `src/ArenaDesktop` = WPF + WebView2 shell (DECISIONS.md fork entry; docs/PROJECT_RULES.md "Frozen foundation"). Failure isolation is structural: Settings loads each section behind `Guard(...)` so one failing panel degrades to a banner, not a dead window (SettingsWindow.xaml.cs, `Guard("the profile list", …)`); the crash path is a dependency-free `CrashWindow` + crash ledger in Core (`CrashHistory.cs`) precisely so the reporter survives a broken app (DECISIONS.md). |
| 2 | Zero dependency bloat, total ownership, zero telemetry, offline/portable | Complies | Core has **zero** `PackageReference`s (ArenaDesktop.Core.csproj is framework-only). The shell has exactly **one**: `Microsoft.Web.WebView2` 1.0.4258.31, pinned, with the bump-deliberately rule in AGENTS.md / docs/PROJECT_RULES.md and its licence in THIRD-PARTY-NOTICES.txt. The test project adds only the test SDK + xUnit. No vendored binaries exist in the repo (installer is a script, `installer/ArenaDesktop.nsi`). No telemetry or analytics code exists anywhere in `src/`; the only network the app speaks is Arena itself, update checks against its own releases, and the user's own configured providers. This table is the dependency register: one runtime dependency, justified as the first-party SDK for the platform's web view — the recorded stack decision. |
| 3 | Headless testability, deterministic diagnostics | Complies, one gap fixed | Business logic lives in Core and the full Core suite runs headlessly (it gates this PR on a non-Windows host). **Gap fixed:** the Downloads window's file-deletion policy — failure tracking by record identity, which entries a batch outcome clears — was untestable logic inside `DownloadsWindow`; it is now Core's `DownloadFileDeletion` (Downloads.cs) with headless tests (`DownloadDeletionTests`) using a fake delete delegate. The window keeps only the OS delete and the reporting. Structured diagnostics: `DiagnosticLog` (host + path only, never full URLs — AGENTS.md rule), the audit log (`AuditLog.cs`), and structured state snapshots via the settings/profile stores. |
| 4 | Cohesive UX, unified command architecture | Gap recorded | The registry half complies: command IDs, groups and search live in Core (`CommandPalette.All`), and docs/PROJECT_RULES.md records the operation registry — LaunchIntent + CommandLine + ArenaModes — dispatching identically from GUI, CLI and `arenadesktop://` links. The execution half is a shell switch: `MainWindow.ExecutePaletteCommand` maps IDs to the same handler methods the menus, toolbar and shortcuts call, so surfaces converge, but there is no delegate registry, and MainWindow.xaml.cs is ~5,900 lines — a known concentration, not a hidden one. Rebuilding the dispatch layer was **not** done here: it is a large refactor of working code with no behavioural gap to justify it, and this audit's scope is surgical fixes. Recorded as the audit's largest standing item. |
| 5 | Plugin-like internal extensibility | Complies | Major capabilities sit behind uniform Core interfaces with shell adapters: `IProcessRunner` (Core `ProcessRunning.cs`; the Git and Terminal windows both consume it, the shell's `ProcessRunner` is the adapter), `ISecretProtector` (Core `ApiKeyVault.cs`; DPAPI adapter in the shell, passphrase protector in Core), providers behind `ChatClient`/`Providers.cs`, script commands behind `ScriptCommandCatalog`, rendering behind the `Rendering/` engine split in both projects. New capabilities in recent slices (shared folder, providers, script commands) were added as self-contained modules against these seams, not as edits to shared code. |
| 6 | Narrow inter-layer interfaces — UI never mutates backend state directly | Gap fixed in part, remainder recorded | **Fixed:** the Downloads delete actions (see #3) — the window no longer owns the bookkeeping, only the OS call it is handed. **Recorded, by design:** the shell's remaining direct file calls are the OS-interaction layer doing its job with Core-built content — save-dialog writes of Core-serialized text (`SettingsStore.Export`, `LibraryExport`, Battle Lab exports), Explorer/`Process.Start` launches, and a writability probe in Settings. Two Settings handlers do move state files directly (settings backup write, SettingsWindow.xaml.cs:2267; downloads-history restore copy, :2410); both are single calls wrapped in guarded, logged handlers, and moving them buys a Core wrapper around one `File` call each — recorded, not done. |
| 7 | FFI / platform interop quarantine | Gap fixed | Before this PR, every `DllImport`/`ComImport` in the shell lived in a dedicated adapter file (`DpapiSecretProtector`, `GlobalHotkeyManager`, `IdleTime`, `MonitorRects`, `SystemMotion`, `TaskbarProgress`, `ThemeManager`, `TrayIconRenderer`) **except one**: `FlashWindowEx` and its `FLASHWINFO` struct sat in MainWindow.xaml.cs (~5,900-line window). **Fixed:** the interop moved to the `TaskbarProgress` adapter as `TaskbarProgress.FlashTrayButton(hwnd, log)` (TaskbarProgress.cs:125); MainWindow now holds zero interop declarations. Core holds none at all (grep: no `DllImport`/`ComImport` under `src/ArenaDesktop.Core`). |
| 8 | Per-module typed errors; no panics, no swallowed errors | Complies, minor gap fixed | Typed, actionable error results are the Core pattern (`EncryptedExportError`, `DownloadDeletionFailure`, guarded result types throughout). Deliberate swallows exist as a documented resilience pattern — a subsystem that must never take the app down (audit log, announcer, crash presenter) — and the codebase convention is that every one states its reason in a comment. **Fixed:** seven bare one-line catches that lacked the reason now carry it (`ApiKeyVault.GetKey`, `AuditLog.Read`, `NotificationCentre.Load`, `Reliability` cache scan, shell `DownloadTracker.SafeUri`, `WebPrivacyGateway` ×2). No behaviour changed. Catches whose fallback value is itself surfaced to the user (a status line, an "(unknown version)" string) were left as they are — the fallback is the message. |
| 9 | Failure isolation: background/slow work never stalls the UI thread | Complies, one minor item recorded | No blocking waits exist in `src/` (no `.Result`, `.Wait()`, `GetAwaiter().GetResult()`); updates are async end to end (`UpdateService.CheckAsync` / `DownloadAndVerifyAsync`); downloads are event-driven and coalesced on the dispatcher (DECISIONS.md, 2026-11-05). The only `Thread.Sleep` in the codebase is Core's bounded 15 ms×attempt backoff inside `Storage`'s atomic-swap retry. **Recorded minor:** `LogViewerWindow.Reload()` reads the log file synchronously on the UI thread; the read is bounded by the log's own 1 MB rotation cap (Core `AppPaths`), so the worst case is a ~1 MB read on window open — noted, not reworked. |
| 10 | Custom UI/rendering built from the ground up; zero framework UI | Not applicable by design | This is the one directive point that conflicts with a recorded decision rather than with a gap: the shell is deliberately WPF + WebView2 (DECISIONS.md, 2026-10-20 — the first-party SDK for a single-platform WebView shell; AGENTS.md records the deviation from the house Rust default and forbids "fixing" the stack without revisiting the decision with the user). Within the stack, the directive's intent is honoured: the shell owns its templates and palettes (App.xaml theme tokens; the shell-owned ComboBox template, DECISIONS.md 2026-12-01), and custom rendering exists where it pays (the `Rendering/` streaming engine). A ground-up UI rewrite is a product decision, not an audit fix. |

## What this PR changed

- `src/ArenaDesktop.Core/Downloads.cs` — new `DownloadFileDeletion`
  policy (+ `DownloadDeletionOutcome` / `DownloadDeletionFailure`).
- `src/ArenaDesktop/DownloadsWindow.xaml.cs` — both Delete actions
  route through the Core policy; the window owns the OS delete, the
  confirmation, and the reporting only.
- `tests/ArenaDesktop.Core.Tests/DownloadDeletionTests.cs` — new:
  identity-not-name failure matching, same-path-different-time
  identity, missing files cleared without an attempt, all-success and
  single-failure outcomes.
- `src/ArenaDesktop/TaskbarProgress.cs` — `FlashTrayButton`, the
  FlashWindowEx interop's new home.
- `src/ArenaDesktop/MainWindow.xaml.cs` — interop removed;
  `FlashTaskbarButton` delegates to the adapter.
- Reason comments on seven previously bare catches (see #8).
- This audit, a DECISIONS.md entry, and the CHANGELOG entry.

## Standing items left by this audit

1. Command execution is a shell switch over a Core registry, and
   MainWindow.xaml.cs is ~5,900 lines (#4). Any future split should
   follow the existing adapter pattern, one surface at a time.
2. Two single-call state-file moves remain in Settings handlers (#6).
3. The Log Viewer's bounded synchronous log read (#9).
4. Windows runtime remains **Unverified** for everything in this PR:
   the gate proves build + Core behaviour; the moved interop and the
   rewired Delete actions have not run on a real Windows desktop.

## Maturity-batch addendum (2026-12-01) — the standing items, revisited

The maturity batch (PR #67) took the two standing items this audit
recorded — the shell-side command dispatch (#4's registry point) and
the ~5,900-line MainWindow — as far as they go without behaviour
change, and the batch was ported onto the real v0.22.2 tree after its
first version was caught building on a stale snapshot (CI failed on
exactly the settings members the stale copies lacked; the port is the
reason this addendum describes the real tree, not the first attempt).

1. **Command dispatch is a registry now.** Core's `ShortcutCatalog`
   carries a Category on every entry (the five fixed-gesture commands
   added since the audit — focus-page, status-line, side-pane,
   prompt-pad, command-palette — were the last uncategorised ones),
   plus Search/ByCategory filtering, `ResolveGesture` (remappable
   first, then fixed), and `ValidateCatalog`. The shell's delegate map
   (`MainWindow.Commands.cs`) registers a handler for exactly the
   catalog ids — a Core drift-guard test
   (`ShellCommandRegistryTests`) pins the two sets equal, both ways.
   Fixed keys are still dispatched by the window's own key handler,
   which calls the same handler methods the map registers.
2. **MainWindow splits where it separates cleanly.**
   `MainWindow.Commands.cs` (delegate map + remapped-gesture
   dispatch), `MainWindow.Layout.cs` (layout application) and
   `MainWindow.Navigation.cs` (nav-button state, rail mode clicks,
   restore-closed-page) hold the groups that extracted without
   behaviour change. Groups whose real implementations had already
   diverged (zoom presets, history menus, layout cycling) stayed in
   `MainWindow.xaml.cs` — the partials deliberately contain no
   duplicate twins of them. What remains in the main file, and why,
   is unchanged from the list above: WebView lifecycle/recovery,
   downloads status/taskbar, profile switching, geometry.
3. **Shell regressions are testable now.** A FlaUI UI-automation
   project (`tests/ArenaDesktop.UiTests`, docs/UI_TESTS.md) drives
   the real shell in CI — the Settings ComboBox selection contract
   that failed in v0.22.0 is a named regression test — and the whole
   shell is localized (docs/LOCALIZATION.md) with guard tests pinning
   zero hardcoded XAML display strings.

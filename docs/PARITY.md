# PARITY.md — ArenaDesktop vs its MuseDesktop parity target

Scored only from evidence. First scored at v0.1.0 (2026-10-27);
refreshed 2026-12-07 at v0.23.0 (live main `c190ecd`): the full Core
suite is a required gate on every PR and release tag and was green in
CI on the v0.23.0 release head, and all nine Arena mode routes were
re-verified against the live site on 2026-12-01 (unchanged).
"Inherited" = carried from the MuseDesktop fork base and
renamed; "New" = written for ArenaDesktop.

| Capability | Status | Evidence |
| --- | --- | --- |
| Persistent sign-in (WebView2 profile) | Inherited | Core AppPaths/Profiles + tests green |
| Tray + close-to-tray + suspend | Inherited | TrayController; Core Presence tests green |
| Downloads manager (% / ETA / history) | Inherited | Core Downloads tests green |
| Profiles (up to 32) | Inherited | Core Profiles tests green |
| Settings + search + encrypted export/import | Inherited | Core SettingsExperience/EncryptedExport tests green |
| Privacy, permissions, app lock | Inherited, re-pinned to arena.ai | UrlPolicy tests green (arena hosts) |
| Appearance (themes/accents/toolbar/text size) | Inherited | Core Appearance tests green |
| Global hotkey | Inherited, changed to Ctrl+Alt+A | GlobalHotkey tests green |
| Recovery (crash/network/hung page), safe mode | Inherited | Core Reliability tests green |
| Updates (SHA-256 verified, rollback) | Inherited, re-pointed to SeanShaffer88/ArenaDesktop | Core Updates tests green |
| Help / Diagnostics / support bundle | Inherited, reworded for Arena | Help drift-guard test green |
| Crash ledger + data health (v0.14.0: UI, background-thread and unobserved-task crashes recorded, last-run marker, three-in-ten-minutes → safe mode, a per-file inventory with backup-first repair) | **New** | Core CrashHistory/DataHealth + CrashHistoryTests/DataHealthTests; nothing is uploaded |
| Unexpected-error report (v0.13.0: exception type, throwing app frame, bounded + redacted log tail, Copy details / Open log folder, Esc closes; guarded Settings load with a named-panel banner) | **New** | Core CrashReport + CrashReportTests (type/message/frame/inner, bounds, redaction, never-throws) and CrashWiringTests (dialog, presenter fallback, per-step guards, help page); nothing is uploaded — the report leaves the machine only if the user pastes it |
| CLI + arenadesktop:// protocol | Inherited + extended with mode flags/routes | CommandLine/LaunchIntegration tests green |
| Arena modes (9: Battle/Direct/SideBySide/Leaderboard/Agent/Image/Code/Video/Web Search, URLs verified live 2026-10-27, re-verified live 2026-12-01, unchanged) | **New** | ArenaModesTests — registry, CLI, protocol, JSON round-trip, shortcut catalog |
| Jump List mode tasks | **New** | JumpListBuilder (Battle, Leaderboard) |
| Battle Lab (prompt library, blanks, run queue, manual results journal; side pane + tray + `--battle-lab` + `arenadesktop://battle-lab`) | **New** (v0.2.0), pane in v0.8.0 | Core BattleLab + BattleLabTests; copy-to-clipboard only — never injects into or reads the Arena page |
| Prompt pad (one-prompt scratchpad: box → clipboard → page, last ten prompts remembered, draft kept, **Save to Battle Lab** handoff in v0.12.0; menu, tray, Ctrl+Shift+P, `--prompt-pad`, `arenadesktop://prompt-pad`) | **New** (v0.9.0) | Core PromptPad/PromptPadStore/PadHandoff + PromptPadTests and PadHandoffTests; copy-to-clipboard only — never injects into or reads the Arena page; the handoff goes through the Lab's live library, one writer per file |
| Command palette (`Ctrl+K`; 51 commands — modes, windows, layouts + cycle, five named zoom levels, page actions, log/support/About/lock, queue-next; prefix-per-term search; **arguments** since v0.14.0: `zoom 125`, `find cables`, `profile Work`, `mode side`, and `saved cables` since v0.14.0 (a ranked search of the Battle Lab library, copied with defaults filled, ties shown as a filtered pane); availability filter; menu, tray, `--palette`, `arenadesktop://palette`) | **New** (v0.10.0), covers the ⋯ menu in v0.11.0 | Core CommandPalette + CommandPaletteTests, incl. a menu-coverage drift test (every `Click` handler is a command or a written exemption); every id maps to an existing menu item or key handler — never to the Arena page |
| Layout cycle (`Ctrl+Shift+K`, ⋯ → View → Layout → Cycle layout, palette) | Inherited model (Core since v0.2.0), reachable since v0.10.0 | ShellLayoutTests (`ShellLayoutCycle.Next`) + CommandPaletteTests; the cycle's key came with the palette |
| Tray Arena modes submenu | **New** | TrayController, from the Core registry |
| Streaming render engine (v0.18.0: streamed rendering of model output in native surfaces) | **New** | Core Rendering + RenderingTests |
| Simple Mode (v0.19.0: shell trimmed to essentials; advanced surfaces hidden, not removed) | **New** | Core SimpleMode + SimpleModeTests; shell gating **Unverified** on a real desktop |
| Tabs, then live multi-view tabs (v0.20.0 state tabs; v0.21.0 concurrent live views — one shared WebView2 environment per profile, at most 6 live views of 12 tabs, LRU release) | **New** | Core TabModel + TabModelTests; design in docs/MULTI_VIEW_TABS.md; live-view behaviour **Unverified** on a real desktop |
| BYOK + local models and scratch comparison (v0.20.0: OpenAI / Anthropic / Google / Ollama / LM Studio / OpenAI-compatible; keys DPAPI-protected, never in settings or exports; Arena models are not targets — Arena has no API and the page is never read) | **New** | Core Providers/ApiKeyVault/ChatClient/ScratchCompare + ProviderTests |
| Git panel + terminal (v0.20.0: native Git over the git CLI and a streamed-output terminal for a chosen project folder) | **New** | Core GitPanel + GitAndShellTests |
| Notification centre, library search & export, script commands (v0.20.0) | **New** | Core NotificationCentre/LibrarySearch/ScriptCommands + CoreBehaviorTests |
| Encrypted profile backup, audit log, permissions transparency (v0.20.0) | **New** | Core ProfileBackup/AuditLog/PermissionsInfo + tests; sign-ins are never in the backup file |
| Navigation policy (v0.21.3: in-app navigation stays on Arena and its sign-in hosts; other HTTPS links open in the default browser) | **New** | Core UrlPolicy (`ClassifyNavigation`) + UrlPolicyTests |
| Release & repo hardening (v0.21.2–v0.21.3: required PR + green CI for `main`, draft-only tag releases gated by the `release` environment, CodeQL, Dependabot, SHA-pinned actions, x64-only CI) | **New** | .github/workflows + ReleaseWorkflowTests |
| Shared folder bridge (v0.22.0: opt-in, off by default — one user-picked folder exposed read-only to arena.ai pages via `window.ArenaDesktopFiles` list/read; origin-locked in script and natively, path-contained and capped in Core, audit-logged; the scoped exception to the no-bridge rule — DECISIONS.md 2026-12-01) | **New** | Core SharedFolderService/SharedFolderBridge + SharedFolderTests; shell SharedFolderBridgeHost; whether Arena's agent calls the API is **Unverified** |
| Settings readability (v0.22.1: shell ComboBox template painted from theme tokens, banner wraps whole, dark muted/faint text brightened, section labels wrap) | **New** | Driven by the first real-desktop field screenshots of v0.22.0 (2026-12-01); fixes **Unverified** on a real desktop until a screenshot of the corrected window exists |
| Architecture audit (v0.22.2: Downloads file-deletion policy in Core, stray `FlashWindowEx` interop moved to the taskbar adapter, deliberate error fallbacks commented) | **New** | Core DownloadFileDeletion + DownloadDeletionTests; full table in docs/ARCHITECTURE_AUDIT.md |
| Session log (v0.23.0: `run.log` beside `arenadesktop.log`, one Core redactor at write-time and share-time, crash auto-open on error exits only) | **New** | Core SessionLog/RedactionAudit + SessionLogTests |
| Core command registry (v0.23.0, internal: ShortcutCatalog is a full command registry; MainWindow dispatches through one delegate map in MainWindow.Commands.cs, with Layout/Navigation partials) | **New** | Core ShortcutCatalog + drift-guard test pinning shell ids to catalog ids |
| Full-shell localization (v0.23.0: every shell string through resources, English neutral + complete Spanish key set, language choice in Settings → Appearance) | **New** | Core culture resolution + resource key-set guards; Help/What's New content and CLI usage text stay English (docs/LOCALIZATION.md) |
| UI automation tests (v0.23.0: FlaUI/UIA3 drives the published app — Settings load + ComboBox contract, shortcut search, Downloads, Battle Lab library, tray hide/show) | **New** | tests/ArenaDesktop.UiTests, Category=UI, dedicated `ui-tests` CI job only — never in the Core gate; docs/UI_TESTS.md |
| Clipboard-clear polling (one shared shell `ClipboardClearPoller` over Core `ClipboardClearWatch`, used by Battle Lab and by the main window for prompt-pad copies; 5-second tick, only while a clear is armed) | **New** | Core ClipboardClearWatch + HardeningPackTests; mechanism deduplicated from the two private timer copies it replaces — see Timers below |
| Windows runtime behaviour | **Unverified** | RELEASE_CHECKLIST.md on-machine pass owed |

## Timers — why each remaining DispatcherTimer exists

The standing preference is events over polling. Each timer below
remains because the platform offers no event for the moment it waits
for; each is bounded (it runs only while its feature is active) and
none of them polls the network or the Arena page.

| Timer | Why a timer, not an event |
| --- | --- |
| Clipboard clear (`ClipboardClearPoller`, 5 s, both copy surfaces) | Windows raises a clipboard-*change* notification, never a deadline one; the poll runs only while the opt-in clear is armed and stops when it fires, expires, or is disarmed. |
| Page watchdog (15 s) | A hung WebView2 renderer raises no event — the absence of a response to a ping is the signal, so a periodic ping is the check itself. |
| Idle lock (30 s) | Windows reports last-input time on request (`GetLastInputInfo`); there is no "user went idle" callback to subscribe to. |
| Save coalescing (`SaveCoalescer.MinInterval`) | A debounce: the timer is the delay between the last edit and one write, reset by every edit — event-driven in effect, with the timer as the quiet-period clock. |
| Downloads ETA refresh (750 ms, window open only) | WebView2 reports download progress in discrete callbacks with no completion-time estimate; the ETA is recomputed from samples while the window is open. |
| Diagnostics route recheck (2 min, window open only) | Route health is a probe result, not a push notification; rechecking on a slow interval while Diagnostics is open is the probe schedule. |
| Tray suspend + blocked recheck (one-shot delays) | One-shot delays, not polls: WebView2 suspend is requested after a delay, and a declined suspend is retried once after a fixed wait. |
| Long-press / click disambiguation, lock cooldown, mic-test timeout, reading/arrival timers | One-shot UI timing (press duration, double-click separation, cooldown and timeout deadlines, session reading time) — each measures elapsed time for a single interaction and stops. |

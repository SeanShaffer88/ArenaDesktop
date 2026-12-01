# PARITY.md — ArenaDesktop vs its MuseDesktop parity target

Scored only from evidence. First scored at v0.1.0 (2026-10-27);
refreshed 2026-12-01 at v0.21.3 (live main `b4afb35`): the full Core
suite is a required gate on every PR and release tag and was green in
CI on that head, and all nine Arena mode routes were re-verified
against the live site on 2026-12-01 (unchanged). "Inherited" = carried from the MuseDesktop fork base and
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
| Shared folder bridge (unreleased: opt-in, off by default — one user-picked folder exposed read-only to arena.ai pages via `window.ArenaDesktopFiles` list/read; origin-locked in script and natively, path-contained and capped in Core, audit-logged; the scoped exception to the no-bridge rule — DECISIONS.md 2026-12-01) | **New** | Core SharedFolderService/SharedFolderBridge + SharedFolderTests; shell SharedFolderBridgeHost; whether Arena's agent calls the API is **Unverified** |
| Windows runtime behaviour | **Unverified** | RELEASE_CHECKLIST.md on-machine pass owed |

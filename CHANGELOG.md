# Changelog

All notable changes to ArenaDesktop. Format follows Keep a Changelog; versions use semantic versioning.

## [Unreleased]

## [0.29.0] - 2026-12-22

### Security

- Shared-folder access requires the exact Arena HTTPS origin. The app rejects oversized requests and warns against sharing keys, passwords, .env files, or private documents.
- The app blocks invalid certificates and HTTP pop-ups. Streamed previews allow only their fixed script.
- In-app install and rollback require maintainer-signed authorization and recheck Setup before launch. No production key is enrolled in this build, so use the official Releases page to update manually.

### Changed

- The new cyan taskbar icon makes ArenaDesktop easier to identify.

### Fixed

- Settings saves from the same app process serialize their final file replacement, avoiding a Windows save race.
- Reset review and status text use distinct resource keys.
- Setup and Uninstall no longer force-close other ArenaDesktop copies. They stop safely if this installation cannot be identified or closed. Uninstall removes packaged files, not unrelated files placed in the program folder.

## [0.28.0] - 2026-12-09
### Added

- **The README gains real screenshots of the main surfaces, and a short "Why this exists" section.** A new `--capture-screenshots` launch flag opens the real app. The flag photographs the main window, the Battle Lab pane, the command palette, the Settings window, and the Diagnostics window. A manual GitHub workflow runs the capture on a Windows runner. The workflow uploads the PNG files for review. The app stays signed out in the captures. No image is drawn or mocked. The GIF in the README comes from the same real frames.

### Changed

- **The no-injection rule is now a standing project rule.** The app never injects script into a page. A new page-facing capability ships only as an explicit opt-in bridge. The user turns the bridge on. The bridge stays scoped and origin-locked. Every bridge call goes to the audit log. An audit of the shell found no real injection. No code changed.
- **Advanced tools now sit in named Advanced groups. The first screens stay light.** The Tools group in the main menu opens short. Nine rare tools move under Tools, then Advanced. The tools are Field pass, Library search and export, the Git panel, profile backup and restore, Script commands, the Terminal, Scratch comparison, and AI providers. Settings gains an Advanced page. The release channel, the arenadesktop link setting, the setup wizard button, the toolbar editor, the global hotkey, the shared folder setting, and the automatic backups move to that page. No feature is removed. Every command keeps its palette entry and its key. Settings search finds each moved control on the Advanced page.

### Added

- **CI now measures one real launch on the runner.** A CI step starts the published build on the `windows-latest` runner. The step reads the `[launch]` line from `run.log`. The step writes the values to the job summary. `PERFORMANCE.md` now holds the first values. The values are CI runner numbers. They are not numbers from a home PC.

## [0.27.0] - 2026-12-08
### Changed

- **The portable build now uses the shared DevTools tools. This change does not change the release files.** `packaging/build-paf.ps1` is a thin wrapper now. It fetches the tool packages. It stages the package tree. The shared DevTools build script runs the wizard. The shared check runs before the build. The same check reads the built file back after the build. The tools come from DevTools at one pinned commit. Each tool file must match its recorded hash. The Setup file name stays the same. The portable file name stays the same. The upgrade rule stays the same. Data stays safe on upgrade.

### Added

- **Settings files now use a versioned migration path.** The app checks the settings schema version at load. A step list upgrades an old file in order. The schema 1 step marks the first-run wizard as done for an existing user. The step moves the old shared last page into the per-profile map. A renamed or moved setting keeps its value. The app keeps the old file as a backup before an upgrade. The app writes the upgraded file back once. A file from a newer build is kept whole beside the settings file. The app loads defaults in that case. The app does not overwrite the newer file. A load event goes to `run.log`. Fields this build does not know stay in the file after a save.

## [0.26.0] - 2026-12-08
### Added

- **The app now measures its own launch.** The app takes one record at the first page load. The record holds the time to the first page. The record holds the memory in use at that moment. The record holds the count of open tabs. The app writes one line to `run.log`. The Diagnostics report shows the record. The app takes the record once per launch. No timer runs. No polling runs. `PERFORMANCE.md` now tells how to use the record for the baseline. The baseline still has no numbers. The first real Windows run writes the first record.

### Changed

- **The quality scorecard now matches v0.25.0.** `QUALITY.md` was stuck at v0.23.0. The text now covers v0.24.0 and v0.25.0. The scores do not change. No new test on a real Windows PC has run.

- **The main window file splits again. This change does not change behavior.** `MainWindow.xaml.cs` shrinks from 4,344 lines to 4,060 lines. The update check code moves to `MainWindow.Updates.cs`. The find bar code moves to `MainWindow.Find.cs`. Each member moves with no text change. Only the file location changes.

- **The main window file splits a third time. This change does not change behavior.** `MainWindow.xaml.cs` shrinks from 4,060 lines to 3,433 lines. The Battle Lab side pane code moves to `MainWindow.SidePane.cs`. The app lock code moves to `MainWindow.Lock.cs`. The settings save code moves to `MainWindow.Persistence.cs`. Each member moves with no text change. Only the file location changes. One source test now reads the side pane file. The old test read the main window file.

- **The main window file splits a fourth time. This change does not change behavior.** `MainWindow.xaml.cs` shrinks from 3,435 lines to 2,810 lines. The command palette code moves to `MainWindow.CommandPalette.cs`. The diagnostics code moves to `MainWindow.Diagnostics.cs`. Each member moves with no text change. Only the file location changes. Eight source tests now read the new files. The tests check the same text as before.

## [0.25.0] - 2026-12-08
### Changed

- **The two big window files are now split into smaller files. This change does not change behavior.** `MainWindow.xaml.cs` shrinks from 5,788 lines to 4,344 lines. The WebView2 code moves to `MainWindow.WebView.cs`. The tab code moves to `MainWindow.Tabs.cs`. `SettingsWindow.xaml.cs` shrinks from 2,636 lines to 1,301 lines. The profile code moves to `SettingsWindow.Profiles.cs`. The privacy and security code moves to `SettingsWindow.Privacy.cs`. The zoom, shortcut, and hotkey editors move to `SettingsWindow.Shortcuts.cs`. Each member moves with no text change. Only the file location changes. One source test now reads the profiles file. The old test read the settings window file.

### Accessibility

- **Settings controls now have names for screen readers.** Each combo box, text box, and the toolbar editor list now carries a name. The name comes from the label on the screen. The app adds thirteen short labels to the English and Spanish string tables. Repeated buttons now name their target. A shortcut row names its action. A site data row names its profile. A backup row names its backup. The tab strip names now come from the string table. The old names were fixed English text. The Settings tab key order now follows the screen layout. The order is search, section list and fields, then OK and Cancel. The old order put OK and Cancel second. Windows runtime behavior is Unverified. Screen reader behavior is Unverified.

### Fixed

- **The portable package build no longer needs a saved launcher file.** The build script now makes the launcher in CI. The script uses the saved launcher settings file. The script uses the pinned PortableApps.com Launcher 2.2.9 tool. The script checks the launcher. The launcher must be a real launcher. The launcher must not be a copy of the app. The launcher must carry the app icon. The custom banner now sits in the slot the installer keeps. The script reads the banner back from the built package. The old banner file in the package tree is gone. The installer deletes bitmaps in the tree. No app code changes.

- **The icon size check now reads the big icon frame right.** The old check read the 256 pixel frame as 0x0. The icon file is correct. The check shifted byte values. PowerShell shifts a byte in 8 bits only. The check now converts the bytes to integers first. A test pins this fix. No app code changes.

- **The release now has a rehearsal run.** A new workflow builds the full package on demand. The workflow never publishes. It makes the Setup file, the portable package, and the checksum file as artifacts. Run the rehearsal on `main` before each tag. Tag only after a green rehearsal. Three v0.24.0 release runs failed on the tag job. Each failure cost one tag move. The rehearsal finds these faults first.

- **The package tree now has all parts for an unattended build.** The old tree missed three parts. The tree missed the root help file. The tree missed the 16 pixel and 32 pixel icon files. The installer stopped and waited for input. The build hit the time limit. The script now adds all parts before the build. The script checks the full contract first. A missing part fails fast and names the part. The build time limit is now 900 seconds. No app code changes.

## [0.24.0] - 2026-12-08

### Changed

- **The portable download is now a real PortableApps.com package.** The portable file is `ArenaDesktopPortable_<version>.paf.exe`, replacing the portable zip. Run it, pick a folder, and ArenaDesktop is set up there as a portable app — it also works with the PortableApps.com Platform. Installing a newer package over an old one keeps your data: the program folder is replaced, the `Data` folder is kept.
- **Portable copies check for updates but never install them.** A portable copy runs the ordinary update check on the same schedule and snooze rules as an installed copy, but the result is a prompt: it offers the new release's portable package download in your browser, and running that package over the portable folder is the update. The Setup installer is never downloaded or run by a portable copy, and the installer rollback offer is not shown there.

### Added

- **Package layout support in the app.** In a PortableApps.com package the exe sits in `App\ArenaDesktop`, a folder upgrades replace — so the app now detects the package layout and uses the package's `Data` folder as its data root. Settings and the WebView2 sign-in profiles live there and survive upgrades. The plain `portable.txt` folder layout is unchanged.
- **PAF-only preflight.** The release preflight now checks the portable is a real `.paf.exe` (no portable zip), the PAL cleanup is in the package tree, the installer and launcher icons match the app icon, and the installer carries a custom left-side banner (black/crimson ArenaDesktop banner, 328x628) instead of the generic PortableApps one.

## [0.23.0] - 2026-12-02

### Added — session log (run.log) with write-time redaction and crash auto-open

- **run.log** — a session log beside `arenadesktop.log` recording the run's main flows with timestamps: session start, window open, mode jumps, downloads (started / completed / failed), settings changes, and errors. Ids and kinds only — never page content or prompt text.
- **One redactor, write-time and share-time** — every log line (both files) now passes through Core's `RedactionAudit` before it is written; the redactor also grew Authorization headers (Bearer/Basic), bare scheme credentials, JSON credential fields, `refresh_token` and `client_secret`. The log viewer's share-time check uses the same code, so the two can never drift. Covered by headless Core tests (`SessionLogTests`).
- **Crash auto-open** — when a GUI session ends in an error (a terminating unhandled exception, or an error exit code), ArenaDesktop opens `run.log` in the default text editor, once. Clean exits, `--smoke-test` and headless CLI paths never open it. The existing crash ledger and CrashWindow behaviour are unchanged.

### Changed

- **MainWindow refactored around a Core command registry (Phase 3, internal).** The shortcut catalog in Core (`ShortcutCatalog`) is now a full command registry — every command carries a category, and Core provides search/filter, gesture resolution, and catalog validation, all headless-tested. The main window's command execution switches were replaced by a single delegate map (catalog id → handler) in a new `MainWindow.Commands.cs`, with a Core drift-guard test pinning that the shell's registered ids and the catalog's ids are exactly the same set. Layout and navigation methods moved verbatim into `MainWindow.Layout.cs` and `MainWindow.Navigation.cs`, bringing `MainWindow.xaml.cs` from 5,920 to 5,799 lines. No behaviour, UI, or wording changed. See `docs/ARCHITECTURE_AUDIT.md` (Phase 3 addendum) for what moved, what deliberately remains, and why.

### Added

- **Full-shell localization (Phase 4).** Every shell string — all 22 windows' XAML, menus, the tray, dialogs, status and announcement text — now resolves through resources (`Strings.resx` + a `{loc:Loc}` markup extension in the shell; a `CoreUiStrings` catalog in Core for Core-originated text such as mode labels, shortcut titles, and Field pass steps). English remains the neutral source text, unchanged; Spanish ships as a complete second language with exactly the same key set, guard-tested. Settings → Appearance gains a language choice (System default / English / Español, applied at the next start, as the UI states); culture resolution (setting → Windows → English fallback) lives in Core and is headless-tested, as are the resource key-set guards and a no-hardcoded-XAML-strings guard. No new dependencies — framework .resx only. See `docs/LOCALIZATION.md` for how it works, how to add a language, and the honest remainder (Help/What's New document content and the CLI usage text stay English for now).
- **UI automation tests for the shell (FlaUI).** A new test project, `tests/ArenaDesktop.UiTests`, drives the real published app over Windows UI Automation (FlaUI Core + UIA3, pinned 5.0.0, MIT, test-only — never part of the shipped app) and covers the critical shell workflows the Core-only suite cannot see: Settings opening with its sections loaded and no load-failure banner, the Settings ComboBox selection contract (the v0.22.0 invisible-selected-text regression class), the searchable Keyboard shortcuts list filtering, the Downloads window, Battle Lab's prompt library, and the tray hide/show cycle. Stable AutomationIds were added to the shell windows to support this. The tests are `Category=UI` — the headless Core gate never runs them; a new dedicated `ui-tests` CI job on windows-latest runs only them. See `docs/UI_TESTS.md` for how to run them locally and their honest limits (UIA exposes state, not pixels; the tray icon itself is not an automation target).
- **A plain-language SmartScreen explanation.** The README's Install section now has a dedicated "Why Windows shows a SmartScreen warning" section: ArenaDesktop is free and open source and unsigned because a code-signing certificate costs money, SmartScreen warns about any new unsigned app rather than because it found anything wrong, the exact More info → Run anyway steps, and how to verify a download first by comparing its SHA-256 against `SHA256SUMS.txt` on the official GitHub Releases page (with the PowerShell `Get-FileHash` command). The same explanation is now an offline Help topic ("Windows SmartScreen warning", in the Help window), and the unsigned-binaries entry in KNOWN_LIMITATIONS.md was expanded to match and cross-link the README section. Documentation and help only — no app behaviour changed.

### Fixed

- **Settings window failed to open its profile list.** The profile ComboBox carried both an item template (colour dot + name) in XAML and a `DisplayMemberPath` set in code — WPF refuses the combination and throws, so the profile list failed to load and Settings showed its load-failure banner. The redundant `DisplayMemberPath` assignment was removed; the template already renders the profile name, so what the list shows is unchanged. Found by the new UI automation tests, which caught it in CI before this release shipped.

## [0.22.2] - 2026-12-01

### Changed

- Architecture audit against the project's modular-engineering directive (full table in `docs/ARCHITECTURE_AUDIT.md`, decision in `DECISIONS.md`): the Downloads window's file-deletion policy — which history entries a delete outcome clears, with failures tracked by record identity rather than file name — moved from the window into Core (`DownloadFileDeletion`) with headless tests, so the window now owns only the OS delete and the reporting; the shell's one stray platform interop call (`FlashWindowEx`, formerly inside the main window) moved into the taskbar adapter where the rest of the interop lives; and seven previously uncommented deliberate error fallbacks across Core and the shell now state their reason, matching the codebase convention. No behaviour changes: the audit also confirmed the dependency inventory (Core has no package references; the shell's only one is the pinned WebView2 SDK), the absence of blocking waits on UI paths, and recorded the standing items it did not fix (shell-side command dispatch, two single-call file moves in Settings, the Log Viewer's bounded synchronous read).

## [0.22.1] - 2026-12-01

### Fixed

- Settings readability, from the first field screenshots of v0.22.0 on a real Windows PC: every ComboBox in the shell now uses a shell template painted from the theme tokens instead of the Windows theme template, whose pale closed face carried the shell's near-white text and made selected values (theme, startup mode, favorites, update channel…) effectively invisible; the "Some settings could not be shown" banner now wraps its message whole instead of clipping it mid-sentence, and the message itself is complete sentences naming what could not be shown; the dark palette's muted and faint text were brightened (muted now clears 8:1 on every dark surface) so the explanatory notes are comfortably readable; the Settings sections list wraps long labels instead of clipping them behind a horizontal scrollbar.
- Test-only fix: the encrypted-export tamper test flipped a raw character in the serialized envelope, which corrupted the JSON escape whenever an export's ciphertext happened to begin with '+' and made the test fail at random (on any OS) with the tampered file reported as damaged. The test now flips a bit in the decoded ciphertext, so it always builds the altered-but-valid envelope it means to check. No product behaviour changed — a wrong password was and is reported distinctly from damage.

## [0.22.0] - 2026-12-01

### Added

- Optional shared folder (Settings → Privacy & security, off by default): pick one folder and Arena pages can list it and read its text files, read-only, through a small bridge that answers only on arena.ai itself. Reads are capped at 256 KB, listings at 1,000 entries, paths can't escape the folder you picked, and every list and read is written to the audit log. A new Battle Lab sample prompt, "Use my shared folder", explains the API to a chat. This is a deliberate, scoped exception to the app's no-bridge rule — see SECURITY.md and DECISIONS.md.

## [0.21.4] - 2026-12-01

### Changed

- Parity refresh: all nine Arena mode routes re-verified against the live site (unchanged), `docs/PARITY.md` and `QUALITY.md` re-scored at v0.21.3, and Core test coverage measured and recorded in `QUALITY.md`. No behaviour changes.
- Dependency and tooling updates via Dependabot: actions/checkout, negrutiu/nsis-install, actions/upload-artifact, actions/setup-dotnet, and xunit.runner.visualstudio. No behaviour changes.

## [0.21.3] - 2026-12-01

### Changed

- In-app navigation now stays on Arena and its sign-in hosts: a same-tab link to any other site opens in your default browser instead of taking the WebView away from Arena.
- The release workflow's build job now requires approval of the `release` environment before it runs, in addition to creating only a draft release.

## [0.21.2] - 2026-12-01

### Changed

- Encrypted exports classify failed AES-GCM authentication as a wrong password or altered file across platforms.
- CI now builds Windows x64 only; workflow actions are pinned to reviewed commit SHAs.
- Tagged releases are built and hash-verified as drafts. A maintainer publishes them after review.
- CodeQL scans the C# project on pushes, pull requests, and weekly; Dependabot checks NuGet and GitHub Actions updates weekly.
- GitHub now requires a pull request and a green CI build for `main`, restricts version-tag changes to repository admins, and enables Dependabot security alerts and updates.

## [0.21.1] - 2026-11-28

### Added

- Local AI and scripts can now see which commands are available and preview a launch without opening the app.

## [0.21.0] — 2026-11-23

### Changed

- **Tabs are now concurrent live pages.** Each tab has its own WebView2 view on the profile's shared environment (sign-in is shared, exactly as before), so a Battle, an Agent task and the Leaderboard stay loaded and running at once — switching tabs no longer reloads the page. Views are created when a tab is first shown; to bound memory, at most six tabs hold a live view at once and the least-recently-used background view is released (its tab keeps its URL and title and reloads when next opened — the previous behaviour). Background pages are never suspended on switch; tray suspend still offers every live view to WebView2, which declines for active media. Downloads from a background tab take the same path as before and are attributed to their tab in the notification centre. Design: `docs/MULTI_VIEW_TABS.md`.

## [0.20.0] — 2026-11-23

The completeness program (plan: `docs/COMPLETENESS_PLAN.md`).

### Added

- **Public roadmap + issue templates.** `ROADMAP.md` lays out the completeness program with honest statuses, the decided limits, and how feature voting works (👍 reactions); GitHub issue templates for bugs and features land with it. Distribution stays GitHub Releases only — no package-manager listings, by standing decision.
- **Encrypted profile backup, audit log, and permissions transparency.** Back up your settings + profile preferences into one passphrase-encrypted file (⋯ menu → Back up profile (encrypted)…) and restore it with a change preview — sign-ins are never in the file (Windows binds them to this PC and user, and the UI says so). A user-facing audit log (Settings → Privacy & security) records profile switches, downloads, data clearing, backups/restores and permission denials. SECURITY.md and the same Settings section now carry the exact WebView2 permissions table — what is exposed (microphone/notifications to arena.ai only; camera and geolocation never) and how to revoke each.
- **Script commands (the plugin surface).** Define your own commands (⋯ menu → Script commands…) and they appear in the command palette under Scripts, titled with their full command text, and run in the terminal in the project folder. Local automation only: no third-party code is ever loaded into the app.
- **Accessibility & language groundwork.** README now details the accessibility story (live-region announcements, automation names, High Contrast following Windows, text scaling, reduced motion). New shell surfaces take their strings from an externalized table in Core (`ShellStrings`) with a UI-language setting — English is the only shipped table today, and the docs say so.
- **Notification centre.** A durable list (⋯ menu → Notifications…) of what the app itself noticed — downloads, terminal and Git task completions, scratch comparisons, app events — with read/unread state and per-category muting. Balloons remain governed by the existing quiet-hours / Do Not Disturb policy; the centre keeps the record either way.
- **Library search & export.** One search across everything ArenaDesktop itself stores — Battle Lab prompts and journal, prompt pad entries, download history — plus a structured export of all of it as JSON or Markdown (⋯ menu → Library search & export…). Arena conversations are not included: they live on Arena's servers and the app never reads the page.
- **Tabs.** A tab strip keeps several Arena pages as named tabs per profile (Ctrl+T new, Ctrl+W close, Ctrl+Shift+T reopen closed), restored on the next launch. Honest architecture note: tabs share the one browsing view, so a page reloads when you switch back to its tab — truly concurrent live pages remain the job of "Open in new window". The tab model lives in Core (`TabSet`), so a future multi-view host can adopt it unchanged.
- **Git panel and terminal for a project folder.** Pick a project folder (Git panel → Choose project folder…) and ArenaDesktop gains a native Git panel — status, per-file diff, stage/unstage, commit, push, pull (fast-forward only), branch and repository switching, all over the git CLI with your own git credentials (the app never handles them) — and a terminal that runs your commands in that folder with streamed output and a Stop button. Long git/terminal tasks report to the status bar and, from the notification-centre slice, to the centre.
- **Scratch comparison.** One prompt fanned out to your configured BYOK/local targets at once, replies side by side with timings, exportable as Markdown (⋯ menu → Scratch comparison…). Arena models are not targets — Arena has no API and the app never reads the Arena page; Arena-side comparison stays in Battle Lab.
- **Bring your own key (BYOK) + local models.** Configure your own OpenAI, Anthropic or Google provider — or a local Ollama / LM Studio server, no key needed — in the new AI providers window (⋯ menu → AI providers (BYOK)…, or the command palette). Each provider is called with its real API shape; keys are stored protected by Windows DPAPI (this user, this machine) in their own file, never in settings or exports, and are masked everywhere they appear. This is the engine under Scratch comparison; Arena itself still runs in the web view as before.

### Changed

- **Portable mode now carries your sign-in (same machine).** The WebView2 profiles live under the portable `data` folder (`data\WebView2`, `data\WebView2-<id>`) instead of `%LOCALAPPDATA%`, so the whole app is one carryable folder. Honest limit, stated wherever portable mode is described: WebView2 cookies are DPAPI-bound to the Windows user and PC that created them, so a copy taken to another PC or user still asks for sign-in there.

## [0.19.0] — 2026-11-23

A security, simplicity and testing pass: the security posture is now written down in one place, a Simple Mode trims the shell back to essentials, and the URI parsers gain a fuzzing harness.

### Added

- **Security whitepaper (`SECURITY.md`).** The threat model (untrusted web content, malicious URIs, tampered updates), the no-script-injection policy and how the code enforces it, the WebView2 security settings the shell actually applies, the update verification process (SHA-256 against the release's `SHA256SUMS.txt`; a release without sums is refused, a mismatch is deleted and never launched), the honest unsigned-binary position, and how to report a vulnerability privately.
- **Simple Mode (Settings → Behavior).** When on: Battle Lab and the prompt pad are hidden from the ⋯ menu along with their shortcuts (Ctrl+Shift+B, Ctrl+Shift+P), the "Copy the next queued prompt" item goes with them, the command palette is disabled entirely (Ctrl+K and every other door), and the tray menu keeps only Open and Exit. Every entry point — menu, tray, keyboard, command line and `arenadesktop://` links — is judged by the one Core policy (`SimpleModePolicy`), so there is no back door back in. The setting is saved with the rest and respected from the first frame of the next launch; turning it off restores everything, and nothing is deleted either way.
- **Performance profiling report (`PERFORMANCE.md`).** Definitions and a reproducible methodology (the app's own Diagnostics startup timings, `dotnet-counters`, Windows Performance Recorder) for cold startup, idle working set and CPU during a prompt-copying workflow. No figures are recorded yet: the baseline is measured on a real Windows machine at the first field pass, not estimated.
- **URI fuzzing harness (`UriFuzzingTests`).** Thousands of seeded, reproducible generated and mutated inputs — malformed `arenadesktop://` links, hostile web URLs, extreme lengths — are fed to the protocol-link parser and the URL policy. The tests assert the parsers never throw, that an accepted link can only name an allowlisted intent, a real profile or a real mode, and that log redaction never echoes a query or fragment. Seeded generation keeps the corpus identical on every run with no new test dependency.

### Verification status

The full build and Core suite pass locally, including the new Simple Mode and fuzzing tests. The Simple Mode shell behaviour (menu, tray and shortcut gating on a real desktop), like the performance baseline, remains **Unverified** on a real Windows machine until the on-machine checklist runs.

## [0.18.0] — 2026-11-23

A custom rendering engine for streamed responses, styled after Replit's workspace interface. Streamed text is parsed as it arrives, code blocks are identified mid-stream, and everything is rendered as interactive components with syntax highlighting and embedded widgets.

### Added

- **Streaming stream parser.** Responses are parsed incrementally in chunks of any size — a code fence split across chunks is still recognised. Text, code and widget blocks are tracked separately and reported as started, updated and completed, and an unterminated fence is closed cleanly when the stream ends.
- **Replit-style code blocks.** Each code block renders with a file tab (from `lang:file` or `title=` on the fence), a language badge, a line-number gutter, and Copy, Run and Expand actions. Run and Expand are reported to the host window; the engine itself never executes streamed code.
- **Syntax highlighting** for C#, Python, JavaScript, TypeScript, JSON, HTML, CSS and Bash, built in with no new dependencies. Keywords inside strings and comments are never highlighted.
- **Embedded widgets.** A `widget:` fence with a JSON body renders as a component: tables render as tables, charts carry their data to the host, and HTML previews render inside a sandboxed frame with scripts disabled.
- **Safe by construction.** All streamed content is HTML-escaped before rendering, the rendered page carries a restrictive content-security policy, and no remote fonts, scripts or code are fetched.

### Verification status

The full build and Core suite pass locally and in CI, including chunked-versus-whole parsing equivalence tests. Rendering on a real Windows desktop remains **Unverified** until the on-machine checklist runs.

## [0.17.0] — 2026-11-23

Settings no longer presents all nine sections in one long page. The new left navigation keeps the section list available while showing one page at a time. Search filters the section list and can still jump directly to matching controls.

### Changed

- **Settings has a persistent section pane.** Choose Behavior, Profiles, Privacy & security, or another section from the left; the selected page appears on the right. Only an unusually long selected section needs its own scrollbar. OK and Cancel remain pinned below the page.
- **Search works with page navigation.** Matching sections stay in the left list, and control matches remain browsable with Down and Up; Enter moves focus to the selected control. Settings reopens on the last selected section.
- **The default Settings window is wider** to accommodate the navigation pane and settings page. Existing saved widths too narrow for the new layout are sanitized to the new minimum.

### Verification status

The PR's Windows CI build, test suite and ARM64 checks passed. Real Windows visual and accessibility verification of the new Settings navigation remains **Unverified**; the release checklist calls for keyboard, theme, High Contrast and screenshot checks on a real Windows desktop.

## [0.16.0] — 2026-11-23

Settings gets a more direct search, safer restore review, and clearer per-profile backup paths. This release also tightens accessibility declarations and records the real-Windows checks still owed; it does not claim a screen-reader or High Contrast run that has not happened.

### Added

- **Search can jump to a setting control.** Search still filters whole sections, but now it also searches enabled controls' labels, accessible names, help text and combo-box choices. Down and Up browse matching controls; Enter scrolls to and focuses the selected result. Search results are announced politely to assistive technology.
- **Profile settings can travel separately.** Export or restore the selected profile's name, start page, downloads folder, color, zoom and data cap without replacing the target profile id or sign-in. Export offers password encryption; a plain JSON choice warns that the profile name, custom start page and local folder choices are readable. Neither form contains cookies or site data. A new button opens that profile's exact WebView2 data folder for manual backup or restore; close ArenaDesktop completely before copying files. Windows-protected sign-in cookies usually work only for the same Windows account on the same PC.
- **Settings backup restore previews the change.** Before a settings backup is loaded into the Settings draft, the confirmation names the areas that differ and the profiles in the backup. Cancel leaves the draft untouched; choosing Yes still does not save the settings until OK is chosen in the Settings window.
- **Accessibility wiring is more explicit.** Settings search and its result summary have accessible names and a polite live region; load failures use an assertive live region. The shortcuts window now has a named root and announces search-result changes. Keyboard tab navigation is explicitly continuous. Drift guards pin these declarations and the search navigation keys.

### Verification status

The full build and Core suite run in CI. The v0.16.0 on-machine checklist now calls for Narrator, keyboard-only navigation, 150% text scaling, Dark/Light/High Contrast checks, profile backup/restore handling, and real Settings screenshots in each theme. Those observations remain **Unverified** until performed on a real Windows desktop; no mock or generated screenshots are substituted.

## [0.15.0] — 2026-11-23

The Settings window had grown by accretion: nine sections in one long column, red titles, plain fields and buttons, and OK/Cancel at the very bottom of the scroll — reachable only after scrolling past the last section. This release restyles the window; every control and handler is unchanged, only how the window looks.

### Changed

- **Settings is now a set of cards.** Each of the nine sections (Behavior, Tray & notifications, Account profiles, Appearance & toolbar, Zoom, Keyboard & accessibility, Downloads, Data, Privacy & security) sits in its own rounded card, with a white title and a short red rule under it — the family black/red identity, without painting whole titles red. The card *is* the section, so searching still hides a non-matching section whole, card and all.
- **Fields and buttons share one treatment.** Text boxes, combo boxes and buttons now paint from the same shared colours as the rest of the shell — raised surface, hairline border, rounded corners, a visible caret and selection — so every field in the window is styled the same way in both shell themes. Nothing is hardcoded: the light theme and High Contrast recolour them exactly as before, and a test fails if a literal colour creeps back in.
- **OK and Cancel are pinned at the bottom.** They no longer scroll away with the last section; the button bar stays put under a hairline, so the window can be closed from anywhere in it.
- **The window is a little wider by default** (580px), so the widest row — the three favorite-mode pickers — fits inside its card without a horizontal scrollbar. A window you have already sized keeps the size it was last closed at.

## [0.14.0] — 2026-11-23

Everything in this release came from one sentence in a bug report — "error message when accessing Settings" — and from the list of things that sentence made obvious: the app could not name its own broken file, could not remember its own crashes, and asked the user to do by hand four things it could take as an argument.

### Added

- **The app inspects its own files.** Diagnostics now carries a *Data files* section — every store the app owns (`settings.json`, `downloads.json`, `battle-lab.json`, `prompt-pad.json`, `field-pass.json`, `privacy-stats.json`, `crash-history.json`) with its size and either *ok* or what is wrong with it, in words: "unreadable: the file is empty", "…: the file holds a json array, not an object". Beside it, **Repair data files…** copies each unreadable file beside itself (the `.corrupt-` name the app already uses) **before** deleting it, so the worst outcome of pressing it is nothing happening.
- **A crash ledger.** Crashes are recorded — the UI thread, a background thread (`AppDomain.UnhandledException`), and a task nobody awaited — in `crash-history.json`. A clean exit clears the marker, so the next launch can say **the last run ended in an error** in the status bar, with the detail in Diagnostics. Three crashes inside ten minutes is treated as a loop, and the crash dialog then offers **Restart in safe mode**.
- **Arguments for the command palette.** Ctrl+K now understands `zoom 125`, `find cables`, `profile Work` and `mode side` — the specific row goes to the top and Enter runs it, through the same code paths the menus use. Anything malformed (`zoom 900`, an unknown profile) stays a search, and the argument is never written to the log.
- **Blanks with defaults.** `[tone=neutral]` is a blank named *tone* whose default is *neutral*: the user's own answer wins, the default fills in when nobody supplies one, and a defaulted blank is no longer reported as "left as it was". Plain `[topic]` behaves exactly as before.
- **`saved cables` — the palette can now copy one of your saved prompts.** A fifth argument: **`saved <text>`** finds a prompt in Battle Lab, copies it with its defaulted blanks filled and opens Battle. The ranking is stated rather than felt — exact name, then a name that starts with your words, then a name that contains them, then a category, then a body — and the first rank that finds anything wins; a tie is a *shortlist*, not a guess, so several matches open Battle Lab filtered to them instead of copying one at random. A prompt that still has real blanks is refused by name, exactly as the queue command refuses it. The verb is `saved` and not `prompt` on purpose: **`prompt pad` has to keep opening the pad**, and a test now says so.
- **The head of the run queue, without opening the pane.** ⋯ → Tools → **Copy the next queued prompt** (and a palette row of the same name) puts the next prompt in the run queue on the clipboard with its defaulted blanks filled and opens the Battle page — the pane's *Use next*, one gesture away. A prompt that still has blanks to fill is refused by name ("has blanks to fill first ([article])") instead of being copied half-finished, and the queue itself is untouched: it is the pane's own result-logging flow that retires a prompt, so a copy from the menu cannot consume it behind your back.
- **The field pass exports itself.** **Export report…** writes the pass as Markdown or JSON (the file dialog decides), with a `schemaVersion` and the same rule as before: verdicts and notes only, nothing from the Arena page.
- **Which prompts win.** The Battle Lab journal gains a cross-prompt leaderboard — battles, A wins, B wins and ties per prompt, ranked by decided battles — and "Copy journal" includes it once more than one prompt is recorded.
- **An ARM64 build in CI.** A separate job publishes `win-arm64` self-contained and checks the WebView2 arm64 loader is in the payload, so the publish cannot rot. Nothing ships ARM64 yet; a guard test keeps it that way.
- **`scripts/verify-windows.ps1`.** Runs the start-up smoke test, scans the log for errors, asks for a verdict on each release-checklist item, and writes `docs/verification/verify-<stamp>.md` — the file the "Unverified" rows in QUALITY.md are waiting for.

### Changed

- The High Contrast support that shipped in v0.9.0 is now *audited*: a test fails if a brush the shell paints with has no High Contrast override, or if the override stops being re-applied when Windows' preference changes.

## [0.13.0] — 2026-11-23

A bug report arrived as a screenshot of an error box: "ArenaDesktop hit an unexpected error but kept your session safe. Details were written to the log: C:\Users\…\arenadesktop.log". Settings would not open. The box named no exception, the frame that threw, or what to do — so this release fixes the two halves of that: **the app says what broke**, and **Settings cannot be taken down by one panel**.

### Added

- **An error report instead of a pointer to a file.** The unexpected-error box now shows the exception type and message, the app frame that threw it, and the path to the log — with **Copy details** (a bounded report: the exception, the throwing frame and the last 25 log lines, capped at about 4 KB) and **Open log folder** beside it. Esc closes it. The log tail goes through the same redaction pass the support bundle uses, so a query string, an email address or a token inside a log line is stripped before it can be pasted anywhere.
- **Settings opens even when a panel fails.** Every load-time step that touches the disk, the registry or the page is now run under a guard: a failure is logged with the step's name (`Settings: the profile list failed: …`) and listed in a banner at the top of the window — "Some settings could not be shown: the profile list…" — while the rest of Settings loads and works. Before this, any one of those throws meant the window never appeared at all.
- **The failure names the window, and the reason.** A Settings window that cannot even be constructed now says so ("Settings could not open." + the exception summary) instead of surfacing as an anonymous "unexpected error", and a main window that cannot be created reports the same way before the app exits.
- **A Help page for the box itself** — *"ArenaDesktop showed me an error — what now?"* — offline, with what the buttons do, why the report is safe to paste, and what to do if it happens at launch.

## [0.12.0] — 2026-11-23

The prompt pad has always been the place for a prompt you only want once — which is exactly why "actually, keep this one" was the thought it could not act on. Now it can.

### Added

- **Save to Battle Lab, from the pad.** A **Save to Battle Lab** button, or **Ctrl+S**, hands the box's text to Battle Lab's library. The prompt lands in a `Prompt pad` category, named after its first line, and the pad says where it went — no more copy, open the Lab, New prompt, paste. The box keeps its text afterwards, because keeping a prompt and copying it are two different intentions and you may still want both.
- **The library refuses what it already holds.** An exact duplicate — the same text with surrounding whitespace ignored, wherever it was saved from — is not added twice: the pad says *Already in Battle Lab · (its name)*. At the library's 200-prompt cap it says the library is full instead of growing the file, and two prompts that open with the same line are named "… 2", "… 3" rather than looking identical in the list.
- **One writer for a file two surfaces can see.** If the Battle Lab pane has been opened, its live library is the copy on disk, so the prompt goes through it and the pane's list refreshes; if it has never been opened there is no second copy, so the store is opened, written and left. The prompt's text is never written to the log — only what happened.

## [0.11.0] — 2026-11-23

v0.10.0 gave the app one list to type at. It did not quite cover the app: the ⋯ menu still held about a dozen commands the palette had never reached — the log, the support bundle, About, Save as PDF, a second window, five named zoom levels. This release closes that gap and pins it shut with a test.

### Added

- **The rest of the ⋯ menu is in the palette.** *View the log…*, *Open log folder*, *Export a support bundle…*, *Connection security…*, *About ArenaDesktop*, *Save as PDF…*, *Open in a new window*, *Quick ask* (which focuses the Arena page, ready to type — until now the tray and `--ask` were the only ways to it) and *Lock ArenaDesktop*. Every one of them calls the same handler its menu item calls.
- **The five named zoom levels.** 50%, 75%, 100%, 150% and 200% come from Core's own preset list, so the View menu's Zoom submenu and the palette can never offer different ones. 100% carries Ctrl+0, because that key already did it, and its keywords include "reset" and "normal" — the plain "Reset zoom to 100%" row is gone rather than duplicated beside it.
- **Commands that cannot work are hidden, not offered-and-refused.** The palette now asks the shell whether a command applies: *Lock ArenaDesktop* appears only when a lock is set, and a zoom level outside the active range (150% and 200% with the extended range off) is not listed at all. The count under the list follows what is available, so "12 of 50" never implies commands are missing.

### Changed

- **A test now forbids the drift coming back.** Every clickable item in the ⋯ menu must either be a palette command or carry a written exemption with a reason — the find bar's own buttons, the recovery prompts, the pinned-mode rows, the parameterised mode rows and the items that open a submenu are the documented exceptions. Adding a menu item without deciding which it is fails CI.

## [0.10.0] — 2026-11-23

Around thirty commands, four menus to find them in, and one command — the window layout cycle — with no way to be reached at all. This release adds one list you can type at: **Ctrl+K**, a few letters, Enter.

### Added

- **The command palette (Ctrl+K).** One searchable list of everything the app can be asked to do: the nine Arena modes, every window (Settings, Downloads, the Battle Lab pane, the prompt pad, the field pass, the shortcut list, Diagnostics, This session…, Help, Check for updates), the three layouts and their cycle, focus mode, always-on-top, Find in page, Back / Forward / Home / Reload / Restore the last closed page, the three zoom steps, Print, and the two page hand-offs. Type a few letters — every word must start a word in the command's name or keywords, the same rule Settings and Help search by — move with ↑ ↓, run with Enter, leave with Esc. Each row prints the key that actually works, including one you remapped. It opens from ⋯ → **Tools** → *Command palette…*, the tray menu, **Ctrl+K**, `--palette` / `--command-palette`, or `arenadesktop://palette`, and it starts nothing new: every command is a second door onto a menu item or key that already existed. It refuses to open while the app is locked.
- **A key for the layout cycle: Ctrl+Shift+K.** Standard → Compact Focus → Left Rail → Standard in one gesture, also in ⋯ → **View** → **Layout** → *Cycle layout* and in the palette. `ShellLayoutCycle` has been in Core since v0.2.0; nothing could call it, because the parity target keeps its cycle inside a command palette this app did not have.
- **The prompt pad keeps an unsent draft.** Closing the pad no longer loses what is in the box — the text comes back the next time it opens, stored in `prompt-pad.json` beside the remembered prompts and carried by portable mode like the rest of your data. Copying a prompt clears the draft, because by then the prompt is in the remembered list.

### Changed

- **The shortcut sheet lists Ctrl+K** with the shortcuts that open something, Help has a page for the palette, and the tray menu has an item for it. Nothing was removed or rebound: every key that worked in v0.9.0 still does the same thing.

## [0.9.0] — 2026-11-23

A scratchpad for the prompt you only want once. Battle Lab is the library — kept, organised, journaled — and it is the wrong place for a prompt you are about to try exactly one time. The prompt pad is that place: open it, write or paste the prompt, and it goes on the clipboard while the Arena page you picked comes forward with the keyboard already in it.

### Added

- **The prompt pad.** A small window (⋯ menu → **Tools** → *Prompt pad…*, the tray menu, `--prompt-pad`, `arenadesktop://prompt-pad`, or **Ctrl+Shift+P**) holding one prompt and the page it is for. **Copy & open** (the button names the page; or Ctrl+Enter) puts the text on the clipboard and brings that page forward, ready for your own Ctrl+V. Nothing is typed into Arena and nothing is read from it — the pad copies, you paste, exactly as Battle Lab's copy button has always worked. Enter is a new line, Esc closes the window.
- **The page you used last is remembered.** The picker beside the copy button offers every Arena mode (Battle by default) and the pad reopens on the one you chose last, stored in the pad's own file rather than guessed from the current page.
- **It remembers the last ten prompts.** A copied prompt is kept in `prompt-pad.json` beside your settings, and portable mode carries it with the rest of your data. Double-click one to load it back into the box, **Forget** removes the selected prompt, **Forget all** empties the list — neither touches the text in the box, and none of it is sent anywhere.
- **Blanks can be filled, and long prompts are checked first.** A prompt with `[blanks]` shows **Fill blanks…**, which opens the dialog Battle Lab uses and puts the filled text back in the box, so the box always shows what will be pasted. A prompt past 6,000 characters asks before it is copied, with its exact size, using the same rule and wording as Battle Lab.
- **The clipboard lifetime setting covers the pad.** With "Clear copied prompts from the clipboard after…" turned on, a pad copy is cleared on the same schedule as a Battle Lab copy. The pad closes the moment it copies, so the countdown is kept by the main window instead — it never clears while the app is locked, and it only ever clears text this app put there.

### Fixed

- **The session window's "prompts copied" counter never moved.** It has been offered since v0.4.0, but nothing ever incremented it, so it always read zero. A prompt copied from Battle Lab's copy button and a prompt copied from the pad now each count once — still this-run-only, still saved nowhere, still nothing read from the Arena page.

## [0.8.0] — 2026-11-11

Battle Lab stops being a window you switch to and becomes a pane beside the page you are working on.

### Changed

- **Battle Lab is a side pane.** It used to open in a window of its own, so running a prompt meant leaving the battle you were mid-way through. It now opens beside the Arena page in the same window, behind a draggable splitter (⋯ menu → **Tools** → Battle Lab, the tray menu, `--battle-lab`, `arenadesktop://battle-lab`, or the new **Ctrl+Shift+B**). The page keeps its width: the pane takes space from it, never covers it.
- **The pane reflows to fit.** The Lab was drawn for a 1220px window, so its three columns would leave the editor a hundred pixels wide in half a screen. It now picks the arrangement that fits: three columns when the pane is 940px or wider, two with the results journal underneath at 600px and up, and one tabbed column (Prompts / Editor / Journal) below that. The thresholds are pinned in Core with tests.
- **The split has a floor, and says so.** Below 706px of content width the window is widened first; if it still will not fit, the app says Battle Lab needs a wider window in the status bar and stays single-pane rather than showing two unusable columns. Dragging the splitter can never squeeze the page under its own floor.
- **Closing the pane keeps your place.** The Lab is built once and kept after it is hidden, so reopening lands on the same prompt, filters and run queue. The ⋯ item reads **Hide Battle Lab pane** while it is open.
- **Ctrl+Shift+B opens or closes it**, listed with the other shortcuts.

### Removed

- **The Battle Lab window.** `BattleLabWindow` is deleted; the same logic lives in `BattleLabView`, a control the main window hosts. Every entry point opens the single pane, so two Battle Labs can no longer exist at once.

## [0.7.0] — 2026-11-11

Two changes to the app's shape rather than its features: it ships for x64 only, and the ⋯ menu is organised into five groups instead of one long list.

### Changed

- **The ⋯ menu is grouped.** It had grown to a flat list of thirty entries at the top level, so finding one meant scanning all of them. The top level is now five groups — **Navigate** (Arena modes, per-mode pinning, back/forward/home/reload/restore), **View** (zoom presets, focus mode, always-on-top, the three layouts, find, this session, connection security), **Page** (print, save as PDF, copy address, open in browser, open in new window), **Tools** (downloads, Battle Lab, field pass, keyboard shortcuts, lock now) and **Help** (help, logs, diagnostics, support bundle, about). Profile switching, Settings and Check for updates stay at the top, where they were. Nothing was removed and no shortcut changed; every command is one or two clicks away, and the menu's own test-visible names are untouched.
- **Back, Forward, Home and Reload are in the menu.** They were keyboard-only (Alt+←/→/Home, F5) and had no visible entry anywhere; they now sit at the foot of **Navigate**, through the same dispatch as the keys.
- **The menu's key hints follow your remaps.** The ⋯ menu prints the key beside Settings and Home, and both are remappable — so the shell now rewrites those two hints from the shortcut catalog at startup and on Settings OK, instead of trusting the markup. Back, Forward and Reload are fixed and still read Alt+Left, Alt+Right and F5.

### Removed

- **ARM64 builds.** v0.7.0 ships x64 only: no ARM64 CI job, no `-arm64.exe` installer, no `-windows-arm64.zip`. ARM64 was carried because the fork base's CI built it, and it was never actually run through the on-machine pass on real hardware — an unverified native build on offer is worse than none. A Windows-on-ARM PC can still run the x64 build under emulation. **Anyone on an ARM64 build of 0.6.0 or earlier stays on it:** the updater still names their architecture, finds no matching installer in a newer release, and offers nothing, rather than handing them x64 binaries silently.

## [0.6.0] — 2026-11-11

A second small pack on the same theme as 0.5.0: things that were silent now speak, and things that were one-at-a-time now take the whole selection. The idle lock is the one genuinely new capability — the app could lock itself on startup or when it hid to the tray, but not when you simply walked away.

### Added

- **Idle auto-lock (opt-in, off by default).** Settings → Privacy → App lock gains a **Lock after … with no input** picker: Never, 5, 15, 30, 60 minutes, or 2 hours. It uses the same password the lock already asks for, so it only does anything when one is set — the picker says so instead of pretending otherwise. When the timer fires the app hides to the tray and locks, without stealing focus from whatever you moved on to; unlocking brings the window back. A quick check every 30 seconds decides, and if Windows can't report the idle time the app does nothing rather than guess.
- **Zoom tells you where it landed.** Ctrl+= / Ctrl+- (and the toolbar buttons) were silent, so a keyboard user could not tell whether the key did anything, or how far they were from where they started. The status line now reads "Zoom 125%", and at either end of the range says which end it is rather than naming a level that did not change. Ctrl+0 resets to 100% and reports that too.
- **Delete several downloads at once.** The Downloads list now supports Ctrl+click and Shift+click; selecting more than one row reveals **Delete N selected…**, and the confirmation names how many files, their total size, and how many are already missing — so the number is about what will actually happen. One history write for the batch, per-file failures are reported and kept in the list rather than aborting the rest, and the Delete key does whatever the visible button would.
- **Filter the log by level.** The log viewer gains Errors / Warnings / Info / Unparsed chips with a count beside each, composing with find. Levels are read from the `[LEVEL]` marker the logger itself writes, not by searching the message text, so an INFO line that mentions an error is not promoted to one. Unparsed lines are shown as their own group rather than dropped, and the redaction audit and "Copy redacted log" always work on the whole file, never just the filtered view.

## [0.5.0] — Unreleased

A hardening pack: durability, honest status, and the small everyday frictions between a person and the text they are working with. Nothing here changes what the app is for.

### Added

- **Settings survive a crash mid-write.** Every settings, library, field-pass, downloads and session file is now written to a unique temporary file and swapped into place, with the swap retried a few times against a virus scanner's brief hold on the file. An interrupted save can no longer leave a half-written file where the previous good one was.
- **A corrupt file is preserved, not discarded.** When a store can't be read, the unreadable file is copied aside as `<name>.corrupt-<date>-<time>` before defaults are written, so a bug report can still include it and a hand-repair is still possible.
- **Settings writes are coalesced.** Flipping several checkboxes used to mean several full-file writes; changes are now batched into one write at most every two seconds, with forced writes on close, profile switch, pin and settings-OK so nothing is lost. A tally of writes, deferred, coalesced and failed appears in the diagnostics report.
- **Clipboard lifetime (opt-in, off by default).** Battle Lab can now take a copied prompt back off the clipboard after 1, 2, 5 or 15 minutes (Settings → Behavior). It only ever clears text it put there itself, so anything you copy afterwards always wins. Prompts can name private projects or a customer; the clipboard is readable by every app on the PC and kept by clipboard-history tools.
- **Spoken status messages (opt-in).** Accessibility setting that reads status-line changes to a screen reader through a polite live region. Filler ("Loading…"), repeats of the last message and anything over 140 characters are filtered out first, so the announcement is information rather than noise.
- **F6 focuses the Arena page,** so you can start typing in the page without a mouse, and **Ctrl+Shift+S copies the status line** — both fixed, both in the Shortcuts window.
- **Find in the log.** The log viewer gains a find bar with Next/Previous, match counts ("3 of 12") and Enter/Shift+Enter. Enter and Escape behave as expected; the match is selected and scrolled to.
- **The tray's Downloads submenu no longer offers dead links.** History records what was downloaded, not what still exists; entries whose file has been deleted or moved are now filtered out, so every item opens.
- **Prompt library export as Markdown or CSV.** The export dialog now offers JSON (unchanged round trip), Markdown for sharing, and CSV for a spreadsheet. CSV output is quoted and escaped per RFC 4180 and defused against spreadsheet formula injection, because a prompt body is arbitrary user text meant to be opened by someone else.

### Changed

- **Downloads list keeps your place.** Typing in the search box rebuilt the whole list, which threw away the selection and the scroll position. Rows are now reused when the record is unchanged, so the list stays where you left it — and a selection survives a filter change.
- **Blank prompt names are impossible.** The editor saves on every keystroke, so an emptied name box wrote a nameless prompt into the library, the run queue and the journal. A blank name now becomes "Untitled prompt", and a new prompt never reuses an existing label.
- **Skipped blanks are reported.** The fill-in dialog names the blanks that will keep their `[placeholder]` before you press Copy, and the status line says which ones survived after the copy, instead of leaving the placeholder to turn up in the pasted prompt.
- **The Downloads window is keyboard-operable.** Enter opens the selected file, Delete removes it (with the same confirmation as the button), Ctrl+C copies its path, and F5 reloads the history.
- **The update check uses one re-entry guard** instead of a hand-managed flag, so a second check while the first is still running is refused rather than racing it.
- **Log reads are bounded.** Diagnostics and the support bundle now read the tail of the log instead of the whole file, so a large log no longer slows down a report.

## [0.4.0] — Unreleased

### Added

- **Find options.** The find bar (Ctrl+F) gains an options button with **Whole word** and **Match case**, handed straight to WebView2's own finder. Changing an option re-runs the search, so the count never describes the old rules, and the result line is worded by one shared formatter ("3 of 12", "No results").
- **Zoom presets.** The ⋯ menu's View area gains **Zoom presets** — 50%, 75%, 100% (actual size), 150%, 200% — beside the existing Ctrl+± steps. A preset outside the active zoom range says so instead of silently clamping.
- **This session.** A new window (⋯ menu → *This session…*) counts what the run has actually done: pages visited, time on Arena, mode jumps, downloads finished, prompts copied, and reading time by mode. It lives in memory for the life of the process — saved nowhere, sent nowhere, nothing read from the Arena page — and "Copy summary" puts it on the clipboard for a bug report.
- **Pinned mode.** Pin the page you are on (⋯ → *Pin this mode*; unpin the same way) and the status bar carries a one-click "Pinned: <mode>" label, with a matching *Go to pinned mode* item in the ⋯ menu. The choice is saved with your settings and clears with a settings reset.
- **Download ordering and size filters.** The Downloads window can now sort oldest-first and smallest-first (for finding what to clean up), filter by size band (under 1 MB, 1–10 MB, over 10 MB, over 100 MB), and shows the total size of what the current search/filter/sort is showing. All of it composes with the existing search and completed/failed filter.
- **Downloads folder check.** Settings → Downloads checks the chosen folder when the window opens and whenever you pick a new one: it says whether the folder exists, can be written to, and how much room is left — in one plain line, never a green tick it didn't earn.
- **Download balloons name the size and folder.** A finished download's tray balloon now says how big the file is and where it landed, not just its name.
- **Startup trend in Diagnostics.** The Diagnostics report gains a trend line computed from the recorded startup timings — "steady", "slower by about 400 ms" or "faster by about…" — using medians so one slow launch isn't reported as the app getting slower. It needs a few launches before it says anything.
- **Session block in Diagnostics.** The report also names this run's pages, time on Arena, mode jumps, downloads, and the pinned mode, and says plainly that none of it is saved.
- **What a load error means.** The failure screen now prints the raw WebView2 status under the explanation (HOSTNAMENOTRESOLVED, CERTIFICATEEXPIRED, …) with its plain cause and the next step — useful in a bug report, and in plain words on screen.
- **Clearer update-check failures.** A manual update check that ends badly now says what kind of failure it was and the one thing to try next, instead of a shrug in the status bar.
- **Searchable shortcut cheat sheet.** Ctrl+/ now lists shortcuts grouped by area (Opening things, The page, Moving around, Zoom, The window, Arena modes) and searches names, key text and group titles with the same whole-word rule Settings and Help use. Clicking a row copies its keys.
- **Find duplicates.** Battle Lab gains a *Find duplicates* button: it reports prompts whose text is identical after folding whitespace and case, and names used more than once (with their categories), or says the library is clean.
- **Long prompts are checked before they are pasted.** Copying a prompt longer than 6,000 characters now asks first, with the exact size and a preview, and offers to export it as a .txt file instead of copying it.
- **Arrival notice after a jump.** When a mode jump or a page load finishes, the status bar says where you landed ("Arrived at Leaderboard · Ctrl+4") for four seconds, then goes back to Ready. A message that speaks after it is never overwritten by the timer.
- **Reading time is measured honestly.** Time on Arena only counts while the window is on screen, ignores absurd gaps (a sleep or a clock jump), and is capped per visit — so the session window can't overstate attention.
- **Dim the toolbar while reading.** Settings → Appearance gains an opt-in that cools the toolbar to a faint presence while the Arena page has focus, restoring it the moment the pointer arrives or focus returns to the shell. Off by default; the page is never touched.
- **Run-queue position labels.** Queue rows read "2 of 5 · Prompt name" from one shared formatter, so the queue and the status line can't describe the same entry two different ways.
- **Journal filters: mode and date range.** Journal entries now record which mode the battle ran in — the log dialog asks (it starts on the page you last copied a prompt to; change it if the battle ran elsewhere) — and the journal can be filtered by mode and by date (All time, Last 7 days, or Last 30 days) alongside the prompt-name filter. The scoreboard and the Markdown export always describe the filtered view, as they already did for the name filter. Entries logged before this change have no mode recorded and appear in unfiltered views.
- **Favorite modes in the tray.** The tray menu gains a Favorite modes submenu listing just your favorite modes (up to three, set in Settings → Behavior); clicking one jumps straight to it, through the same dispatch as every other mode jump. With no favorites set, the submenu shows a disabled "No favorites yet".
- **Import clash strategies.** "Import library…" now asks once, per import, what to do when an incoming prompt's title is already in the library: Skip it, Replace yours (the file's text and category take over; your prompt keeps its identity, so run-queue entries survive), or Keep both (the file's prompt arrives under a "… copy" name). A prompt whose title and text both match is always skipped, new titles are always added, and the 200-prompt library cap still applies to everything that grows the library.

### Changed

- **The Diagnostics route check keeps itself fresh.** While the Diagnostics window is open, the mode-route check re-runs every two minutes, and the last finished check's time ("Last checked 14:32") shows beside the button; closing the window stops the re-checks. The Check mode routes button works exactly as before when you want a check right now.

## [0.3.1] — 2026-11-02

### Changed

- **Updating is hands-free once you accept it.** When an install runs while ArenaDesktop is open — window up, hidden in the tray, or behind the app lock — the installer now closes the app itself, installs over it, and reopens it when it finishes, with no prompts in between. The update window's Install button runs the installer silently to do this; running the installer yourself behaves the same way, except that the finish page's "Run ArenaDesktop" checkbox (pre-ticked when the app was open — untick it if you don't want the app back) is what reopens the app, as it fires only once the installer has closed. Uninstalling likewise closes a running instance before removing its files. Underneath is a new `--exit-for-update` command-line flag: it asks the running instance to close for an update, applies at once even while the app is locked, and simply exits when nothing is running.

## [0.3.0] — 2026-11-02

### Added

- **Copy a prompt to any text mode.** The Battle Lab copy button gains a target picker beside it — Battle, Direct Chat, or Side by Side — and the button's label follows the pick ("Copy prompt & open Direct Chat"). The flow is unchanged otherwise: blanks are filled in first, the finished text goes on the clipboard, and the main window comes forward on the picked page, ready to paste. Battle stays the default.
- **Battle Lab library export and import.** "Export library…" saves the whole prompt library (names, categories, and texts — not the queue or journal) as one JSON file with an ArenaDesktop format marker; "Import library…" merges such a file into the library, giving every imported prompt a fresh id and skipping any prompt whose name and text are already there. A file that isn't a Battle Lab library imports nothing.
- **Duplicate prompt.** A Duplicate button under Delete copies the selected prompt — same category and text — as "… copy" ("… copy 2", and so on, when the name is taken), ready to edit into a variant.
- **Add a whole category to the run queue.** "Add category to queue" lines up every prompt in the selected prompt's category that isn't queued yet, in library order, and reports how many were added.
- **Journal scoreboard.** The results journal now opens with its scoreboard — "12 battles · A won 5 · B won 4 · Ties 3" — counted over the entries the filter is currently showing, so filtering by a prompt name gives that prompt's record.
- **Journal export.** "Export journal…" saves the journal entries currently shown (after the filter) as a Markdown file: the scoreboard line, then one row per battle with its date, prompt, result, and note.

- **Mode route check in Diagnostics.** The Diagnostics window gains a "Check mode routes" button: it asks each of the nine Arena mode routes to answer (a HEAD request, or GET where a server refuses HEAD; about five seconds per route, all nine at once) and reports one plain verdict per mode at the end of the report — Reachable, Problem (the server answered 404, so Arena has moved that route), or Unreachable (no answer, a timeout, or an odd status) — plus a summary line. The check is reachability only: response bodies are discarded unread, nothing about any page's content is looked at, and the log records only each route's host and path with its verdict.
- **Startup mode.** Settings → Behavior gains a Startup mode choice — Battle (Arena home), Last mode I used, or a specific mode — that picks which Arena mode a launch opens with when it would otherwise land on the Arena home page. The mode each profile last used is remembered per profile (mode jumps are account-scoped, like last pages). Each profile's own start page still wins wherever it restores a page or names a custom one, and safe mode still starts at Home, so the default (Battle) changes nothing for existing installs.
- **Favorite modes.** Settings → Behavior also takes up to three favorite modes, in your order. Favorites lead the tray menu's Arena modes submenu (starred, with a separator before the rest) and the taskbar Jump List's Arena modes category, ahead of the Battle and Leaderboard tasks the list has always carried. With no favorites set, both menus keep their exact previous order.

- **The update window shows what's new.** When a newer version is offered, the update window now displays that version's release notes — formatted as plain readable text and shortened with a pointer to the full notes when they run long — so the choice to download and install is an informed one. The notes arrive with the update check itself; nothing extra is fetched. When a release has no notes, the window looks exactly as before.

## [0.2.0] — Unreleased

### Added

- **Battle Lab** — a new window (⋯ menu → Battle Lab…, the tray menu, `--battle-lab`, or an `arenadesktop://battle-lab` link) for running Battle prompts in an organised way. A prompt library (searchable, grouped by category, saved as you edit) holds reusable prompts; square-bracket blanks like [topic] in a prompt are filled in at copy time, and "Copy prompt & open Battle" puts the finished text on the clipboard and brings the main window forward on the Battle page, ready to paste. A run queue lines prompts up in order. A results journal records, by hand, which side won each battle (A won / B won / Tie) with a note — ArenaDesktop reads nothing from the Arena page, so results exist only when you log them. Four sample prompts are included on first run and can be edited or deleted.
- **Three shell layouts, with a picker.** The main window's own chrome can now be arranged three ways, chosen in Settings → Appearance & toolbar or from the ⋯ menu: **Standard** (the classic toolbar across the top and the status bar along the bottom), **Compact Focus** (a slim toolbar, and the status bar becomes a small floating pill in the page's bottom-right corner, giving the Arena page the extra height), and **Left Rail** (navigation, the Arena modes, Downloads and profile switching in a slim rail down the left edge, a thin title strip on top, and the status bar along the bottom). New installs start in Compact Focus; a layout you have saved is always kept — the new default applies only where no layout was ever saved, so upgrading never rearranges an existing window. Focus mode (F8) and full screen (F11) hide the rail along with the rest of the chrome and restore it on exit, and the Arena mode shortcuts (Ctrl+1…Ctrl+9) work in every layout.
- **Field pass** — a guided window (⋯ menu → Field pass…, Diagnostics → Field pass…, `--field-pass`, or an `arenadesktop://field-pass` link) that walks nine checks proving the app on this PC: the three layouts, Battle Lab, Arena mode jumps, a battle with its journal entry, downloads, the tray and hotkey, the app lock, profile switching, and the update check. Each check says what to do and what working looks like, and offers a button that opens the feature it is about; you mark Pass, Problem, or Skip and can add a note. Verdicts and notes are saved on this PC as you go (closing the window keeps your progress), and "Copy summary" puts the whole pass on the clipboard as plain text for a bug report. The field pass records what you saw — it doesn't verify anything by itself, and nothing is read from the Arena page.

### Fixed

- **Quick ask is now named correctly everywhere.** A few places still used the feature's old name — the README's tray list and command-line table, and the status line shown when Arena is not ready yet. The command-line table also described the shortcut as getting you ready for a voice button; it now correctly says it focuses the Arena page ready to type, and lists `--ask` as the main flag (`--dictate` still works as an alias).

## [0.1.1] — 2026-10-27

### Changed

- **New ArenaDesktop icon** — an original column mark (pediment, three columns, red base step) on a black rounded square, drawn for this app and shipped as a multi-size icon (16–256 px) for the taskbar, tray, window and shortcuts. It replaces the icon carried over from the project this one was forked from.

### Fixed

- Wording: the tray / Jump List / command-line shortcut that focuses Arena ready to type is named **Quick ask** everywhere, including this changelog (v0.1.0's notes used the old name). Arena has no voice button; for voice input, click the prompt box and use Windows dictation (Win+H).

## [0.1.0] — 2026-10-27

### Added

- Native Windows client for arena.ai — a dedicated window, taskbar and tray presence, and a persistent sign-in that survives restarts, instead of a browser tab.
- **Arena modes** — Battle, Direct Chat, Side by Side, Leaderboard, Agent, Image, Code, Video and Web Search, reachable from the ⋯ menu, the tray menu, the taskbar Jump List, Ctrl+1…Ctrl+9, the command line (--battle, --direct, --side-by-side, --leaderboard, --agent, --image, --code, --video, --search, --mode <id>) and arenadesktop:// links, all dispatched through one registry in ArenaDesktop.Core. Every mode is its own page on arena.ai (addresses verified on the live site); the models used inside Direct Chat and Side by Side are picked at the top of those pages.
- Downloads manager — parallel downloads with progress %, speed and ETA in the status bar and on the taskbar button, pause / resume / cancel / retry, and a searchable history with Open / Show in folder / Copy path / Open with / Delete file.
- Multiple profiles — separate Arena sign-ins on one PC (up to 32), each with its own session data, zoom, downloads folder, accent colour and start page; per-profile desktop shortcuts and --profile <id> launches.
- Tray support — run the whole app while hidden, close-to-tray, optional suspend of the hidden web view to free memory, a global show/hide hotkey (Ctrl+Alt+A), Quick ask, and single-instance behaviour (a second launch wakes the running window).
- Settings window (Ctrl+,) with a search box — startup, downloads, updates, appearance (themes, accents, toolbar layout, shell text size), export/import (optionally password-encrypted), a first-run setup wizard, and reset-with-backup.
- Privacy & security — granular clear-data (cookies only / cache only / all site data, per profile or all), a permissions manager, a counts-only site-data viewer, an optional app lock (password/PIN; guards the open app, does not encrypt the disk), a log viewer with a redaction check, and a connection-security view.
- Reliability — one shared recovery budget for page crashes, network returns and sleep/wake, a hung-page watchdog that offers Reload / Wait and never reloads on its own, safe mode (--safe-mode or hold Shift), a guided reset, and rotating backups of settings and download history.
- Updates — checks GitHub Releases, downloads the installer in-app with progress, verifies its SHA-256 fingerprint before Install is offered, and never installs on its own; snooze, check frequency, Stable / pre-release channels, What's New, and one-step rollback to the previous in-app-updated version.
- Help & support — offline Help & troubleshooting pages inside the app, a Diagnostics window with a one-click copyable report, a preview-first support-bundle export (uploaded nowhere), and guided microphone and notification tests.
- Portable mode — an empty portable.txt beside the exe keeps settings, history and logs in a data folder beside the exe.
- Find in page (Ctrl+F), print and Save as PDF (Ctrl+P), focus mode (F8), full screen (F11), always-on-top pin, a second window on the same sign-in, history menus on Back/Forward, and Ctrl+Shift+T to reopen the last closed page.

### Notes

- ArenaDesktop is an independent open-source project. It is not made by, endorsed by, or affiliated with Arena Intelligence, Inc.
- All Windows runtime behaviour in this version is **Unverified** until the RELEASE_CHECKLIST.md pass has been run on a real Windows machine.
- The app is not code-signed, so Windows SmartScreen may warn on first run — choose More info → Run anyway.

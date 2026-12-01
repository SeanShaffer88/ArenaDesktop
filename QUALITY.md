# QUALITY.md — ArenaDesktop v0.21.3 (assessment, 2026-12-01)

Scored from evidence only. No row is scored Verified on a user's Windows PC: the on-machine pass in `RELEASE_CHECKLIST.md` has still not run. Static checks, CI compilation, and a Windows Server smoke test are useful evidence, but none demonstrates the interactive experience on a user's desktop.

**Overall: 31/40, held deliberately.** Refreshed at v0.21.3 (live main `b4afb35`) from the v0.18.0 assessment. Since then the project shipped the v0.20.0 completeness program, v0.21.0 live multi-view tabs, and the v0.21.2–v0.21.3 security and release hardening, with CI and CodeQL green on the release head. No score moves on the strength of declarations alone: the missing observations of Narrator, keyboard flow, text scaling, Light theme, Windows High Contrast, and ordinary Windows 10/11 use still cap the same rows they capped before.

| Dimension | Score /5 | Evidence |
| --- | ---: | --- |
| Correctness (Core logic) | 5 | The full Core suite is a required gate on every PR and release tag, and passed in CI on the v0.21.3 head and locally on the parity-refresh branch. Core line coverage was measured on 2026-12-01 with coverlet (console tool, run locally against the Release test assembly through the xUnit console runner; the tool is not a project dependency): 93.4% line, 80.4% branch, 95.6% method coverage of `ArenaDesktop.Core`. Coverage of the WPF shell is not measured — shell behaviour rests on compilation plus the CI smoke test. |
| Shell build health | 5 | `ci.yml` builds the solution and runs the full Core suite on Windows for each PR; the release workflow repeats the gate and smoke-tests the published executable. CI `build` and CodeQL `Analyze C#` both passed on the v0.21.3 head (`b4afb35`). The workflow fails on errors, not warnings; a local 0-warning claim is not made. |
| Windows runtime | 3 | **Partially verified.** CI's Windows Server smoke test confirms window construction and WebView2 initialization. That does not verify sign-in persistence, tray behaviour, downloads, the v0.20–v0.21 features, or ordinary Windows 10/11 use. These interactive behaviors remain **Unverified** until the on-machine checklist runs. |
| Accessibility | 3 | Static checks pin named Settings/Shortcuts roots, polite search/status live regions, the assertive Settings-load warning, continuous tab navigation, search Up/Down/Enter wiring and preserved focus visuals. Prompt pad and Command palette already expose names and live status. This is wiring evidence, not a Narrator session: keyboard-only traversal, announcement quality, scaling and High Contrast remain **Unverified** on a real desktop. |
| Privacy / security | 4 | v0.21.3 restricts in-app navigation to Arena and its sign-in hosts (other HTTPS links open in the default browser), on top of the existing URL policy, log redaction and no-telemetry guarantees, all covered by tests. The profile-settings JSON contains preferences only, not cookies or site data; the backup guide explains Windows DPAPI's same-user/same-PC limitation, and the app lock honestly does not encrypt sign-ins on disk. CodeQL, Dependabot and SHA-pinned actions are in place (v0.21.2). Held at 4: binaries are unsigned, so SmartScreen still warns on first run. |
| Reliability / recovery | 3 | Held on observed recovery evidence. Crash ledger, safe mode, data-health repair, per-view renderer recovery and SHA-verified updates with one-version rollback are implemented and Core-tested, and the restore preview validates a settings backup before offering to load it. This is not an observed recovery from a real damaged profile or Windows failure. |
| Documentation | 4 | CHANGELOG and WhatsNew carry identical v0.21.3 sections; `docs/PARITY.md` and this scorecard were refreshed to v0.21.3 evidence on 2026-12-01, and the nine Arena mode routes were re-verified live the same day. The screenshot set remains incomplete: only `main-window.png` is captured; Settings Dark/Light/High Contrast/search and the other listed captures require real Windows runs. |
| Release readiness | 4 | v0.21.3 is published: the tag build ran the full gate behind the `release` environment approval, produced a draft release, and its assets were re-downloaded and hash-verified against SHA256SUMS.txt. Held at 4: the in-app updater check on a real Windows PC is still unobserved, and the release asset names are a pinned updater contract that deviates from the family's canonical naming pattern — an explicit accept-or-rename decision is still owed. |

## What would move the score

- **Windows runtime 3 → 4/5:** run `pwsh -File scripts/verify-windows.ps1` on Windows 10 and 11, then complete the on-machine items in `RELEASE_CHECKLIST.md`. The script writes `docs/verification/verify-<stamp>.md`; only record actions actually observed.
- **Accessibility 3 → 4:** complete the Narrator and keyboard-only pass over Settings, Shortcuts, Prompt pad and Command palette, plus 150% text scaling and Windows High Contrast; record both failures and passes.
- **Reliability 3 → 4:** observe a deliberate crash, a network interruption and a killed WebView2 process with their recovery paths, rather than relying only on wiring tests.
- **Documentation 4 → 5:** capture every remaining image listed in `docs/screenshots/CAPTURE.md` from a real Windows session.
- **Release readiness 4 → 5:** observe the in-app updater check on a real Windows PC, and settle the release-asset naming decision.

## Evidence labels

- **Verified:** directly observed in the environment named (for example, CI build/test or a Windows desktop run).
- **Partially verified:** one bounded part was observed; the rest is named explicitly.
- **Unverified:** no direct observation yet. A test that code or a declaration exists does not upgrade this label.

# Screenshot capture list

Real captures from a run of ArenaDesktop on Windows only — no placeholder
or borrowed images.

## Automated captures (the Screenshot capture workflow)

Five shots now come from CI, not from a hand-held camera: the
`Screenshot capture` workflow (manual dispatch) publishes the app,
runs it on the Windows runner with `--capture-screenshots <folder>`,
and the app photographs its own surfaces — the main window, the
Battle Lab pane, the command palette, the Settings window, and the
Diagnostics window. The plan (order and file names) is
`ScreenshotCapturePlan` in Core, pinned by tests. The captures are
anonymous — the app is never signed in on the runner — so the Arena
page shows its sign-in screen. A person reviews the PNGs before
they land here. The README GIF (`why-this-exists.gif`) is assembled
from these same real frames, never from drawn art.

## Manual captures (still owed)

Please capture, signed in to Arena:

1. ~~The main window at Battle, showing the toolbar and status bar.~~
   Captured 2026-10-27 (`main-window.png`).
2. The ⋯ menu open on **Arena modes**, showing all nine modes
   (Battle / Direct Chat / Side by Side / Leaderboard / Agent / Image /
   Code / Video / Web Search).
3. The Settings window in Dark theme (`settings.png`), Light theme (`settings-light.png`), and Windows High Contrast (`settings-high-contrast.png`), plus a search query with a matching control focused (`settings-search.png`).
4. The tray icon's right-click menu, showing the Arena modes submenu.
5. A generated image downloading, showing the status-bar progress % and ETA.
6. The prompt pad (Ctrl+Shift+P) with a prompt in the box and two
   remembered prompts listed below it.
7. The command palette (Ctrl+K) with a few letters typed — enough that
   the list is narrowed and the keys beside a row are visible.

Save as `main-window.png`, `arena-modes-menu.png`, `settings.png`,
`settings-light.png`, `settings-high-contrast.png`, `settings-search.png`,
`tray-menu.png`, `download-progress.png`, `prompt-pad.png`,
`command-palette.png` in this folder. The automated route above covers
`main-window.png`, `settings.png`, and `command-palette.png` in their
anonymous form; the signed-in variants and the remaining images must
still come from a real Windows run.

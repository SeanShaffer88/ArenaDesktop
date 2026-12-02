# UI automation tests

ArenaDesktop's logic lives in Core and is tested headlessly — but shell
regressions live in the shell. The v0.22.0 Settings ComboBox bug (the
selected text painted near-invisible because the default WPF ComboBox
template ignored the shell's theme brushes; fixed in v0.22.1 with a
shell-owned template) passed every Core test and shipped. This suite
exists so that class of bug has somewhere to be caught: it drives the
**real published app** over Windows UI Automation, using
[FlaUI](https://github.com/FlaUI/FlaUI) (Core + UIA3, pinned 5.0.0,
MIT — approved as a test-only dependency on 2026-12-01 and registered
in THIRD-PARTY-NOTICES.txt; it is never part of the shipped app).

Project: `tests/ArenaDesktop.UiTests` · All tests carry
`[Trait("Category", "UI")]`, so the headless Core gate never runs them.

## Run them locally (Windows only)

You need Windows 10/11, an interactive desktop session (UIA cannot
drive windows on a locked or headless session), and the .NET 10 SDK.

```powershell
dotnet publish src/ArenaDesktop/ArenaDesktop.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
dotnet test tests/ArenaDesktop.UiTests -c Release --filter "Category=UI"
```

The tests find `publish/win-x64/ArenaDesktop.exe` automatically (or set
`ARENADESKTOP_EXE` to another build's path). In CI, the dedicated
`ui-tests` job in `.github/workflows/ci.yml` does exactly the steps
above on `windows-latest` and runs **only** `Category=UI`.

Isolation: each test launches the app with `ARENADESKTOP_HOME` pointed
at a fresh temp folder (the app's own test hook — see Core's
`AppPaths`), pre-seeded so the first-run wizard and What's New never
block automation, and kills only the process it started. Tests run
sequentially because the app is single-instance. One honest exception:
the WebView2 profile is *not* redirected by `ARENADESKTOP_HOME` — it
stays under `%LOCALAPPDATA%\ArenaDesktop`. The tests never sign in and
never read page content, so only anonymous, not-signed-in profile files
are ever touched.

## What each test covers

| Test | Covers |
|---|---|
| `SettingsOpensAndSectionsLoad` | Settings opens via the `--settings` second-launch route (the Jump List's door); the sections panel and its section registry (Behavior … Appearance …) really loaded; no "could not be shown" load-failure banner anywhere in the window. |
| `SettingsComboBoxSelectionIsVisibleText` | **The ComboBox regression test.** Picks a new item in the Appearance theme ComboBox and reads the selection back through UIA: the selected item and the control's exposed text must be the chosen item, non-empty. |
| `CommandPaletteOpensAndFilters` | The command palette (Core's CommandPalette catalogue) opens over the main window via the `--palette` second-launch route; asserts the command list populates, then filters to fewer rows when a query is typed. |

Secondary windows are opened through the app's own launch routes, not
synthetic key chords, and are waited for by `AutomationId`, not title:
after startup the keyboard focus lives inside the WebView2 child
window, whose input never reaches the shell's `PreviewKeyDown`
dispatch, so a chord sent to the foreground window is not a reliable
door under automation (the first CI run timed out on every
chord-driven test while the launch-route test passed); and window
titles are localized text, while the `AutomationId`s are stable.
| `DownloadsWindowOpens` | Downloads opens via `--downloads`; the active list and the searchable history list exist. |
| `BattleLabOpens` | Battle Lab opens via `--battle-lab` as a pane inside the main window (not a window of its own since v0.8.0); the prompt library is populated (a first run seeds sample prompts). |
| `TrayIconPresent` | The tray show/hide cycle: closing the main window hides it while the process stays alive (close-to-tray is the default), and a second launch — the show-the-window hand-off the tray double-click and global hotkey share — brings it back. |

Stable `AutomationId`s for the controls these tests use were added to
the shell XAML (MainWindow, SettingsWindow, DownloadsWindow,
BattleLabView, CommandPaletteWindow), following the shell's existing
`AutomationProperties.Name` practice.

## Honest limits

- **UIA sees state, not pixels.** Names, values, selection and
  visibility are asserted; colour and contrast are not observable
  through UIA. The ComboBox test pins the selection contract — the half
  of the v0.22.0 failure that UIA can see. A future regression that
  kept the selection pattern intact while breaking only the paint
  would **not** be caught here; readable-paint verification stays a
  field observation (as SEAN's v0.22.1 check was).
- **The tray icon itself is not automated.** It is a WinForms
  NotifyIcon in Explorer's notification area; that UI tree differs
  between Windows 10 and 11 and is not a stable target. The test covers
  the hide/show behaviour the tray drives, not the icon's rendering.
- **Windows-only, interactive session only.** The suite cannot run on
  Linux or in the headless Core gate — by design, and it is labelled
  Unverified anywhere it has not actually run.
- **WebView content is out of scope.** The Arena page is a website in a
  WebView2; these tests cover ArenaDesktop's own shell windows only.

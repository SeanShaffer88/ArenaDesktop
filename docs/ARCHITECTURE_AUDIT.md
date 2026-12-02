# Architecture audit

## v0.22.2 audit (2026-12-01) — recorded finding

The architecture audit at v0.22.2 found the Core/shell split sound, with
one largest standing item: **command/keyboard-shortcut execution in the
main window was a shell switch with no delegate registry.** The catalog
of commands lived in Core (`ShortcutCatalog`, backing the Shortcuts
window), but the main window dispatched remappable actions through its
own `switch (action.Id)`, and the fixed key bindings through a second
switch on WPF keys — so a command could exist in the catalog without
the shell running it, or the reverse, with nothing testing the gap.
`MainWindow.xaml.cs` stood at 3,611 lines.

## Phase 3 addendum (2026-12-01) — MainWindow refactor

No behaviour change, no UI redesign, no string changes. Three moves:

### 1. The catalog is now a registry (Core)

`ShortcutCatalog` (in `src/ArenaDesktop.Core/Accessibility.cs`, the
existing catalog the Shortcuts window already rendered — extended, not
duplicated) gained:

- a **Category** on every entry (`App`, `Page`, `Window`,
  `Arena modes`),
- **lookup/filter**: `Search(query)` over name, id, category, and
  gestures, and `ByCategory(category)`,
- **`ResolveGesture(gesture, overrides)`**: which command a gesture
  runs, remappable-effective first, then fixed — the dispatch order the
  shell always used, now headless-testable,
- **`ValidateCatalog(actions)`**: duplicate-id guard plus blank
  id/name, missing-gesture, and unparseable-gesture checks.

### 2. The shell keeps only a delegate map

New `src/ArenaDesktop/MainWindow.Commands.cs`: a single dictionary
from catalog id to the window method that performs the command
(mode commands are registered in a loop over Core's `ArenaModes`).
`TryRemappedShortcut` now resolves through Core and executes through
the map — the old `switch (action.Id)` is gone. `OnPreviewKeyDown`
translates WPF keys to catalog ids (a small key→id table for the Ctrl
bindings, preserving the long-standing numpad aliases and the
Ctrl+Shift+T special case) and executes through the same map. Escape
stays contextual (find bar → focus mode → full screen, in that order)
as the `escape` delegate.

A Core drift-guard test (`ShellCommandRegistryTests`) reads
`MainWindow.Commands.cs` and pins that the registered delegate ids and
the catalog ids are exactly the same set, both ways — the same
source-reading pattern as the existing Help catalog and XAML
accessibility tests.

### 3. Partial-class splits

Two cohesive groups moved verbatim out of `MainWindow.xaml.cs`:

- `MainWindow.Layout.cs` — shell-layout application (Standard /
  Compact Focus / Left Rail), focus mode, full screen.
- `MainWindow.Navigation.cs` — Back/Forward/Reload/Home, zoom,
  history dropdowns, and Arena-mode navigation.

### Before / after

| File | Before | After |
|---|---|---|
| `src/ArenaDesktop/MainWindow.xaml.cs` | 3,611 | 3,172 |
| `src/ArenaDesktop/MainWindow.Commands.cs` | — | 200 |
| `src/ArenaDesktop/MainWindow.Layout.cs` | — | 163 |
| `src/ArenaDesktop/MainWindow.Navigation.cs` | — | 185 |

Honest framing: total shell code is essentially unchanged (the
Commands file is slightly larger than the code it replaced because the
registry is explicit). The win is not the ~440 lines moved out of the
main file; it is that command dispatch is now a Core-tested registry
with a drift guard, and two responsibilities read as their own files.
Pure file-splitting on its own would not have been worth reporting as
progress.

### What deliberately remains in MainWindow, and why

- **WebView lifecycle and recovery** (init, process-failed, watchdog,
  suspend/resume): deeply interleaved with window state, timers, and
  the browser control; extracting it would mean passing a wide state
  surface across a boundary and risking behaviour changes. It is the
  natural next extraction if it is ever done — as a controller owning
  the WebView control, in its own slice.
- **Downloads status / taskbar progress**: small, and bound to the
  `DownloadTracker` events and window chrome in many places.
- **Profile switching**: entangled with the settings-save/restart
  flow shared with the Settings window.
- **Window state/geometry persistence**: a handful of methods tied to
  the constructor and closing path.
- `SettingsWindow.xaml.cs` (2,021 lines) was out of scope for this
  phase.

### Gate

Release build of the full solution: clean, zero warnings/errors
(including the FlaUI UiTests project compiling). Full Core test suite
via the xUnit console runner: pass. Windows runtime behaviour:
Unverified (no Windows machine in this environment; the split is
verbatim moves plus the registry rewrite, and the UiTests in CI cover
the shell workflows on windows-latest).

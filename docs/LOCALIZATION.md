# Localization (Phase 4)

ArenaDesktop's shell is fully localized: every window's text, menus,
tray, dialogs, and status messages resolve through resources, and the
app ships two complete languages — English (the neutral source) and
Spanish. Language is a Settings choice (Appearance section), applied at
startup.

## How it works

- **Shell strings** live in `src/ArenaDesktop/Strings.resx` (neutral =
  English, exactly the wording the UI always showed) and
  `src/ArenaDesktop/Strings.es.resx` (Spanish, identical key set).
  XAML uses the `{loc:Loc Key}` markup extension
  (`LocExtension.cs`); code uses `Strings.Get(key)` /
  `Strings.Format(key, …)` and the generated strongly-typed accessors
  in `Strings.Designer.cs`. Composite-format resources carry the
  placeholders — localized fragments are never concatenated.
- **Core-originated strings** (Arena mode labels and notes, shortcut /
  command titles and categories, Settings section titles, Field pass
  steps and verdicts, clear-data plan text, update-download messages,
  announcements, connection/certificate text) live in Core's
  `CoreUiStrings` catalog (`Localization.cs` + `CoreUiStringsData.cs`),
  because Core cannot reference shell resources. The shell asks via
  `Strings.Core(key)` / `Strings.CoreFormat(key, …)`. Lookup falls back
  culture → neutral English → the key itself.
- **Culture resolution** is Core's `UiCulture`: the saved setting wins,
  then the Windows UI culture, then English. Matching is by two-letter
  language, so `es-MX` gets Spanish. All of it is headless-tested.
- **The setting** is `AppSettings.Language`: `""` = System default, or
  a supported two-letter code. It is an additive settings field —
  files written before it existed load with System default, and
  `Sanitized()` normalizes any unsupported value back to System
  default, the same migration shape as every other settings addition
  in this repo. Settings → Appearance has the language ComboBox
  (System default / English / Español, on the shell-owned ComboBox
  template) with a plain note that the change applies on the next
  start. `App.ApplyLanguage` sets the process cultures before any
  window exists.
- **Guard tests** (`LocalizationTests`, Core suite): culture
  resolution and the settings migration; both resource sets carry
  exactly the neutral key set; every key referenced from XAML or code
  exists; the Core catalog's neutral values are byte-identical to the
  Core source strings they mirror; and no shell XAML file may contain
  a hardcoded display string (Text / Content / Header / Title /
  ToolTip / automation names) again.

## Adding a language

1. Copy `Strings.resx` to `Strings.<culture>.resx` and translate every
   value (keep `{0}`-style placeholders identical).
2. Add the language to `UiCulture.SupportedLanguages` and
   `CultureNameFor`, translate the `es` dictionary in
   `CoreUiStringsData.cs` into a new one, and add the language to the
   Settings ComboBox (`_languageKeys` + items in
   `SettingsWindow.xaml.cs`).
3. Add the culture to `SatelliteResourceLanguages` in the shell
   csproj.
4. Extend the key-set guard tests to the new language. The build +
   full Core suite must stay green.

## What remains untranslated (honest list)

- **Content documents, not shell UI:** `Help.md` (the offline Help
  pages, including the SmartScreen topic), `WhatsNew.md`, and the
  README/docs are English. Translating documents is an editorial
  project of its own; the Help *window chrome* around them is
  localized.
- **The `--help` command-line usage text** (`CommandLineUsage` in
  Core) is English; it is a console/CLI surface, shown in one
  informational dialog.
- **Seeded Battle Lab sample prompts and the default “New prompt”
  category content** are user data once written — the library file is
  never re-translated under the user. (The window's own labels,
  including the “New prompt” seed title at creation time, are
  localized.)
- **The Field pass summary export and the privacy-report category
  names inside Settings' report builder** reuse the localized line
  templates; the exported Field pass summary header lines built in
  Core (`FieldPassSummary`) remain English as a shareable bug-report
  artifact.
- **Arena's own web pages** are never translated by ArenaDesktop —
  the Settings language tooltip says so.
- Windows runtime verification of the language switch (start in
  Spanish, tray/menus/dialogs render from the satellite assembly) is
  **Unverified** — it can only be proven on a Windows PC; the
  headless gate proves the resources, key sets, and resolution logic.

## Port note (PR #67)

The batch was ported onto the real v0.22.2 tree after its first
version was built on a stale snapshot. The port extended coverage to
the windows and features the snapshot predated — the command palette,
Battle Lab as a pane, Scratch comparison, providers (BYOK), Git,
terminal, library search, notifications, prompt pad, scripts and
session windows — bringing the shell resource set to 1,272 keys and
the Core catalog to 138 keys, English + Spanish in lockstep, with the
same guard tests pinning completeness.

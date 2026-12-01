# Roadmap

Where ArenaDesktop is going, in public. The A–F completeness program
in `docs/COMPLETENESS_PLAN.md` shipped in v0.21.1; the sections below
describe shipped features and their deliberate limits, not work still
in development. Feature scope is present; maturity checks remain:
real-Windows field testing, accessibility review, a performance
baseline, and code signing. See `KNOWN_LIMITATIONS.md` for the exact
status. Released state is always the
[latest release](https://github.com/SeanShaffer88/ArenaDesktop/releases)
and `CHANGELOG.md`.

## Distribution

**GitHub Releases only** — the Setup installer, the portable zip,
and `SHA256SUMS.txt` from the
[releases page](https://github.com/SeanShaffer88/ArenaDesktop/releases).
There are no package-manager packages (no winget, Chocolatey, or
Scoop listings) and none are planned; that is a standing decision,
not an oversight.

## How to influence this list

- **Vote with 👍 reactions** on
  [feature-request issues](https://github.com/SeanShaffer88/ArenaDesktop/issues?q=is%3Aissue+label%3Aenhancement).
  The most-reacted requests are picked up first when a slice opens.
- File a feature request with the template — say what you are trying
  to do, not only what you want built.
- Bug reports use the bug template; security issues follow
  `SECURITY.md` (private reporting, never a public issue).

## Delivered completeness program — v0.21.1

### A. Portable sign-in

Portable installs keep WebView2 profiles beside the app, so the
session moves with the folder on the same Windows user and PC.
WebView2 cookies are DPAPI-bound; moving to another PC or Windows
user requires signing in again.

### B. BYOK and local models

OpenAI, Anthropic, Google, Ollama, LM Studio, and OpenAI-compatible
providers can be compared in the scratch window. API keys are
protected by Windows and kept out of settings and exports. Arena
models are not API targets; Arena-side comparisons stay in Battle Lab.

### C. Native developer tools

The Git panel, terminal, and local-task notifications use a
user-selected project folder and the user's own Git credentials.
There is no file-system bridge into Arena's web agent, and Arena
connector OAuth stays inside Arena's web view.

### D. Productivity and UX

- **Tabs:** concurrent WebView2 pages, capped at six live views; older
  background views reload when reopened.
- **Library:** search and JSON/Markdown export cover only
  ArenaDesktop's own stores, never Arena conversations.
- **Notifications:** durable, categorized, read/unread status.
- **Accessibility and language:** accessible shell groundwork and
  English strings; full-shell localization is not shipped.
- **Automation:** user-defined script commands run locally; no
  third-party code is loaded into the app.

### E. Privacy and trust

Encrypted profile backups include settings and profile metadata, not
sign-in cookies. The app has a local audit log and a WebView2
permissions table with revoke paths.

## Not planned

- Package-manager distribution (see Distribution above).
- Reading, scraping, or automating the Arena page beyond what the
  web view itself does — the no-script-injection policy in
  `SECURITY.md` is permanent.
- Telemetry of any kind.

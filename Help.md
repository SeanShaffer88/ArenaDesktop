# Help & troubleshooting

Plain-language fixes for the problems people actually hit with ArenaDesktop. Everything on these pages works offline — the only thing that needs the internet is reporting a problem on GitHub (the link at the bottom of the Help window, which opens in your browser).

## Arena keeps asking me to sign in

What you see: Arena asks you to sign in again every time you open ArenaDesktop, or signs you out in the middle of using it.

Why it happens: your sign-in lives in a cookie stored in your profile's data folder on this PC. If that cookie is cleared, expires, or can't be saved, Arena has no way to know it's you — so it asks again. Arena itself also signs sessions out from time to time; that part is normal and not something ArenaDesktop controls.

Try this:
1. Make sure you're signing in on the profile you expect — different profiles (Settings → Account profiles) have separate sign-ins and don't share cookies.
2. Sign in once more, then quit ArenaDesktop completely (tray → Exit) and start it again. A clean quit is when the session cookie gets saved.
3. If it keeps happening, clear this profile's site data and sign in fresh: use the button below to open Settings → Privacy & security, choose "All site data" for "This profile only", and Clear. Your chats are in your Arena account, not on this PC, so nothing is lost.
4. Check that nothing else is wiping the data: a very aggressive "PC cleaner" that empties app data folders will sign you out of everything, ArenaDesktop included.

## Voice dictation doesn't hear me

First, the plain fact: Arena has no voice or dictation button of its own (checked on the live site, October 2026) — dictation is not built into Arena. The way to speak a prompt is Windows' own dictation: click in Arena's prompt box and press Win+H, and Windows turns your speech into text right there.

If Win+H dictation isn't hearing you, the usual causes are a muted or wrong microphone, or Windows' permission for apps to use it.

Try this:
1. Check the microphone itself: the button below opens Settings → Privacy & security — choose "Test microphone…", allow a moment, and say something. The result tells you plainly whether the microphone was granted and whether sound actually arrived.
2. If the test says the request was denied, open Windows Settings → Privacy & security → Microphone and turn on both the master switch and "Let desktop apps access your microphone".
3. If the test says no sound was picked up, check Windows Settings → Sound → Input: the right microphone selected, not muted, and its volume up. Headsets with a hardware mute switch catch everyone once.
4. Click into Arena's prompt box before pressing Win+H — dictation types wherever the cursor is.

## I'm not getting notifications

What you see: Arena finishes a task (or a download completes) and nothing tells you — no pop-up, no sound, no tray change.

Why it happens: there are two notification systems. Arena's own alerts depend on arena.ai deciding to send one and on Windows allowing it. ArenaDesktop's own balloons (for example, "download finished") additionally respect Windows Do Not Disturb and the quiet-hours schedule you can set in Settings — and when they keep quiet, the log says why.

Try this:
1. Send yourself one: in Settings → Privacy & security, choose "Send test notification" (it's in the "Microphone & notification tests" group). The result line tells you if it was sent, and whether quiet hours or Windows Do Not Disturb is currently holding ArenaDesktop's automatic notifications back (a test you ask for is sent anyway).
2. Check Windows Settings → Notifications: ArenaDesktop (for its balloons) and your browser-style notifications from arena.ai must be allowed, and Focus Assist / Do Not Disturb schedules can hold everything until later.
3. The button below opens Settings → Tray & notifications: check quiet hours isn't covering the whole day by accident, and that "Tell me when a download finishes while the window is hidden" is on if it's download alerts you're missing.
4. Remember the app can't manufacture Arena alerts: if a task finishes without arena.ai sending a notification, there's nothing for Windows to show.

## The WebView2 Runtime is missing or too old

What you see: ArenaDesktop says the WebView2 Runtime is missing, shows a blank window, or Diagnostics says the runtime is far out of date.

Why it happens: ArenaDesktop draws Arena using Microsoft's WebView2 Runtime — the same engine Edge uses — instead of bundling a whole browser. It's already on Windows 11 and nearly all Windows 10 PCs, and Microsoft updates it with Edge, but a minority of PCs don't have it (or have a very old one).

Try this:
1. If ArenaDesktop showed the "runtime missing" message, use its button — it opens Microsoft's own installer page for the free Evergreen WebView2 Runtime. Install it (no restart needed) and start ArenaDesktop again.
2. If the runtime is merely old, let Edge update: open Edge → Settings → About, or run Windows Update — the runtime updates itself alongside.
3. The button below opens Diagnostics, which shows the exact runtime version found on this PC and whether it's missing, old, or healthy — the first thing worth checking before anything else.
4. Don't copy a "fixed version" runtime folder next to ArenaDesktop.exe to work around this: ArenaDesktop uses the Evergreen runtime on purpose (so security fixes arrive from Microsoft), and a fixed folder is ignored — Diagnostics will point it out if one's there.

## Downloads fail or never finish

What you see: a file Arena made starts downloading and then fails, stalls at a percentage, or vanishes without landing in your folder.

Why it happens: usually the connection dropped mid-download, the folder it was headed for isn't writable (a removed USB drive, a network folder that's offline), or the disk filled up. The Downloads window records failures with a reason whenever the web engine reports one.

Try this:
1. Open the Downloads window (⋯ menu → **Tools** → Downloads…): failed downloads from THIS session can be retried with the Retry button. Retry re-downloads into the folder your settings name now, so fix the folder first (next step) if that was the problem.
2. The button below opens Settings → Downloads: check the downloads folder points somewhere that exists and has space, and — if a Save-As dialog kept cancelling things — whether "Ask where to save each download" is on by accident.
3. Reconnect and retry: most "network failed" downloads succeed on a second try once Wi-Fi is back. If a download stalls at the same percentage every time, ask Arena to produce the file again — a fresh link restarts the transfer cleanly.
4. If downloads from one profile fail but another works, that profile may have its own downloads-folder override (Settings → Account profiles) pointing somewhere unusable.

## I forgot my app password

What you see: ArenaDesktop opens to the lock screen and the app password or PIN you set isn't accepted — or you've plain forgotten it.

Why it happens: the app lock guards the open app on this PC. Only a salted one-way hash of your password is stored — the password itself is never written anywhere, so nobody (including ArenaDesktop) can show it to you or recover it. What DOES exist is a tested way to remove the lock: it also resets your settings to defaults, but it does not sign you out, because sign-ins live in separate profile folders, not in the settings file.

Try this:
1. First, retry slowly — after 5 wrong tries in a row the lock pauses for about 30 seconds, which can look like a correct password being refused.
2. To remove the lock: quit ArenaDesktop completely (close the lock screen, and if a tray icon remains, right-click it → Exit).
3. Open the data folder by hand: press Windows+R, type %APPDATA%\ArenaDesktop and press Enter. (In portable mode the folder is the "data" folder beside ArenaDesktop.exe.) Once you're back in, the button below opens Settings → Data, which has an "Open data folder" button for next time.
4. Delete the file settings.json in that folder. Don't touch anything else — especially not the WebView2 profile folders under %LOCALAPPDATA%\ArenaDesktop, which hold your sign-ins.
5. Start ArenaDesktop: no lock, default settings, and your default profile is still signed in. Re-apply any settings you cared about (exporting them first is the habit that makes this painless next time), and set a new app password in Settings → Privacy & security if you still want one.

## The page won't load

What you see: a blank page, a spinner that never ends, or the failure screen saying you're offline, the name couldn't be found, or the connection failed — maybe right after the PC woke from sleep.

Why it happens: Arena is a website, so ArenaDesktop needs the internet to show it. A dropped connection, waking from sleep before Wi-Fi is back, a DNS hiccup, or (rarely) arena.ai itself being down all look similar from inside the app. When your connection comes back, ArenaDesktop retries the failed page once on its own.

Try this:
1. Wait a few seconds after waking the PC or reconnecting — Wi-Fi often needs a moment, and the automatic one-time retry fires when the connection returns.
2. Press the toolbar Reload button. If the failure screen is showing, its Retry button does the same thing.
3. Check another site in your regular browser: if nothing loads anywhere, it's the connection, not the app. If only Arena fails, it may be arena.ai itself — waiting is the fix.
4. If a proxy is involved (work/school networks), the button below opens Diagnostics, which shows the proxy Windows is configured with — ArenaDesktop never overrides it; WebView2 follows Windows. Diagnostics also has a "Check mode routes" button: it asks each Arena mode's page address to answer and reports Reachable, Problem, or Unreachable per mode — handy for telling "Arena moved a page" (a Problem verdict) from "this PC can't get there" (Unreachable). While Diagnostics stays open the check re-runs every two minutes and shows when it last ran. The check only asks the servers to answer; it reads nothing from the pages.
5. Still stuck every launch? Start ArenaDesktop with --safe-mode (it opens at the home page and skips the update check), or use the guided reset in Settings → Data — it backs your settings up before changing anything.

## How do I use the Battle Lab?

The Battle Lab (⋯ menu → **Tools** → Battle Lab, the tray menu, or Ctrl+Shift+B) opens as a pane beside the Arena page, so you can read a prompt while you write the battle it belongs to. It is where you keep battle prompts and track which side wins. It has three parts: a prompt library, a run queue, and a results journal. Everything you type is saved as you go, on this PC only.

Try this:
1. Pick a prompt from the library on the left, or add your own with "+ New prompt". Edit its name, category, and text in the middle — there is no Save button; edits are stored straight away.
2. Square brackets in the text, like [topic], are blanks. When you copy the prompt, ArenaDesktop asks you to fill each blank in, so one prompt can serve many runs. Since v0.14.0 a blank can carry its own default — `[tone=neutral]` — and the default fills in when you leave that field alone; type your own value and it wins.
3. Choose "Copy prompt & open Battle": the finished text goes to your clipboard and the main window comes forward on the Battle page. Click Arena's prompt box and paste (Ctrl+V) — ArenaDesktop never types into the page for you. The picker beside the copy button can aim the copy at Direct Chat or Side by Side instead; the button's name follows your pick.
4. To line several prompts up, use "Add to run queue", then "Use next from queue" in the Battle Lab when you're ready for each one. "Add category to queue" lines up a whole category at once.
5. After a battle, choose "+ Log a result" in the journal and record which side won (A, B, or a tie), which mode it ran in, and a note. Results are recorded by you — ArenaDesktop does not read anything from the Arena page, so a result only exists once you log it. The line above the journal is the scoreboard for the entries shown — filter by a prompt name, by mode, or by date (all time, the last 7 days, or the last 30 days) to narrow the record — and "Export journal…" saves the shown entries as a Markdown file.

Two more library tools: Duplicate (under Delete) copies a prompt so you can edit a variant without touching the original, and "Export library…" / "Import library…" move the whole prompt library in and out — importing merges, and asks per import whether a prompt whose title is already in the library should be skipped, replace yours, or be kept alongside under a "… copy" name; a prompt whose name and text both match is always skipped. Export offers three formats: JSON (the one Import reads, so it is the one to keep for backup), Markdown (readable, good for sharing), and CSV (opens straight in a spreadsheet).

When you fill in blanks, the dialog tells you which ones you left empty — anything you skip keeps its `[placeholder]` in the copied text rather than being silently dropped, and the status line names what survived after the copy. If you would rather the copied prompt not sit on the clipboard for the rest of the session, Settings → Behavior has a clipboard timeout: after 1, 2, 5, or 15 minutes ArenaDesktop clears it again — but only if it still holds exactly the text it copied, so anything you copy in the meantime is never touched.

## Windows SmartScreen warning

What you see: when you first run the ArenaDesktop installer or the portable app, Windows shows a blue screen saying "Windows protected your PC" and that it prevented an unrecognized app from starting.

Why it happens: ArenaDesktop is free and open source, and it is not code-signed. Code signing means paying for a code-signing certificate — a yearly cost for a paid identity check — and this free project does not have one. SmartScreen warns about any new app that is not code-signed; it is not a scan result, and it does not mean Windows found anything wrong with the app. Signed, well-known apps skip the warning because they are signed and widely downloaded, not because they were proven safer.

Try this:
1. If you want to check the download first (recommended), do that before running it — see the steps below.
2. On the blue SmartScreen screen, choose "More info".
3. Choose "Run anyway". The button only appears after you choose "More info". Windows remembers your choice for that file, so you should not see the warning again for the same download.

How to verify your download first:
1. Download only from the official GitHub Releases page for ArenaDesktop (https://github.com/SeanShaffer88/ArenaDesktop/releases) — not from a mirror, a file-sharing site, or a link in a message.
2. Every release carries a SHA256SUMS.txt file on its release page, listing the correct SHA-256 fingerprint for each download.
3. In PowerShell, run: Get-FileHash .\ArenaDesktop-Setup-v0.1.0-x64.exe -Algorithm SHA256 — using the actual name of the file you downloaded.
4. Check that the hash PowerShell shows matches the line for that file in SHA256SUMS.txt exactly. If it does not match, do not run the file — download it again from the official Releases page and check again.
5. The source code is public on GitHub, so anyone can read it or build the app from it. ArenaDesktop's own in-app updater also does this same SHA-256 check automatically before it offers to install an update.

## How do I use the field pass?

The field pass (⋯ menu → **Tools** → Field pass…, or Diagnostics → Field pass…) walks you through nine short checks that prove ArenaDesktop on this PC: the three layouts, the Battle Lab, Arena mode jumps, a battle with its journal entry, downloads, the tray and hotkey, the app lock, profile switching, and the update check.

Each check says exactly what to do and what working looks like. When a check is about a window, its "Open …" button opens that window for you. After trying a check, mark it Pass, "It has a problem", or Skip for now, and add a note if there's anything worth remembering — a problem note is the most useful thing you can hand over with a bug report.

Everything is saved on this PC as you go, so you can close the window at any point and carry on later; the pass reopens at the first check you haven't marked. "Copy summary" puts the whole pass — verdicts and notes — on the clipboard as plain text. The field pass only records what you saw: it doesn't test anything by itself, and nothing is sent anywhere.

## How do I pin a mode?

The pinned mode is ArenaDesktop's one-click bookmark to a part of Arena. Pin the page you are on with ⋯ menu → **Navigate** → *Pin this mode*; the status bar then carries a small "Pinned: …" label, and the same group gains *Go to pinned mode*. Click either one and you are back, from wherever you are in the app.

Try this:
1. Open the mode you want to keep handy (Leaderboard, Direct Chat, Agent — anything with its own page).
2. Choose ⋯ → **Navigate** → *Pin this mode*. The status bar's right-hand side shows *Pinned: <mode>* — that label is the button.
3. Click the label (or ⋯ → **Navigate** → *Go to pinned mode*) any time to jump back. An ordinary status message never hides it; a running download's progress does, because that is more urgent.
4. To stop pinning, choose ⋯ → **Navigate** → *Unpin mode*, or Settings → Behavior → *Unpin*.

A pinned mode is saved with your settings, so it survives a restart; a settings reset clears it. It is a shortcut, not a change of behavior — it never changes which page a launch opens.

## What is the session window?

⋯ menu → **View** → *This session…* opens a small window that counts what your current run of ArenaDesktop has actually done: how long the window has been on screen with Arena open, how many pages you visited, how many mode jumps, finished downloads and copied prompts, and a reading-time-by-mode table. "Copy summary" puts the same lines on the clipboard as plain text for a bug report.

Two honest limits: the numbers live in memory for the life of the process, so they go away when the app closes — nothing is written to disk, and nothing is sent anywhere. And the time is measured from the window being on screen, ignoring gaps longer than four hours, so it can't overstate attention after a sleep or a clock change. The app still reads nothing from the Arena page.

## How do I use the idle auto-lock?

Settings → Privacy & security → *App lock* has a **Lock after … with no input** picker below the password controls: **Never** (the default), 5, 15, 30 or 60 minutes, or 2 hours.

It uses the password or PIN the app lock already asks for, so the picker stays disabled until one is set — a timeout with no password would either do nothing or lock you out of your own app, and it does neither. When the timer trips, ArenaDesktop hides to the tray and locks; clicking the tray icon (or using *Open* from its menu) brings the lock screen forward, and the right password or PIN brings the window back exactly where you left it.

Two details worth knowing. The app checks every 30 seconds, so the lock happens within half a minute of the time you chose rather than exactly on it. And the idle time comes from Windows, not from the app: if the system can't report it, ArenaDesktop does nothing rather than guess — a quiet period you did not get locked for is better than being locked mid-sentence.

The lock never runs while the app is already locked, and it never runs while the app is in use elsewhere in the background — the check is about you being away from the keyboard, not about ArenaDesktop being unfocused.

## Why does the log viewer have level buttons?

The log records everything the app does, and that is mostly INFO. The **Errors / Warnings / Info / Unparsed** buttons above the text narrow it to the lines you came for, each showing how many lines it would show. They compose with find: with only Warnings selected, the match count describes warnings, not the whole file.

The level is read from the `[LEVEL]` marker the app writes at the start of each line, not by searching the message text — so an INFO line that happens to mention an error is not misfiled as one. A line that doesn't match the expected shape is grouped under *Unparsed* rather than hidden, and with everything selected the filter is off entirely.

Two things always work on the **whole** file, not the filtered view: *Copy redacted log* and the redaction check. A report missing the lines you filtered out would be worse than no report.

Prompts kept from the prompt pad (its **Save to Battle Lab** button, Ctrl+S) arrive here too, in a `Prompt pad` category, named after their first line — so the pad and the library are one thought apart rather than two.

## How do I use the prompt pad?

The prompt pad is a small window for one prompt at a time — the place for a prompt you want to try once, without adding it to Battle Lab's library. Open it with **Ctrl+Shift+P**, from ⋯ → **Tools** → *Prompt pad…*, from the tray menu, with `--prompt-pad`, or with an `arenadesktop://prompt-pad` link.

Write or paste the prompt, pick the Arena page beside the copy button, then choose the **Copy & open** button — it carries the page's name — or press Ctrl+Enter. ArenaDesktop puts the text on the clipboard and brings that page forward with the keyboard in it; press Ctrl+V to paste. The app never types into Arena for you — the paste is yours, the same rule Battle Lab's copy button follows.

Enter adds a new line and Esc closes the window. If the prompt has [blanks], **Fill blanks…** appears and opens the same fill-in dialog Battle Lab uses; the filled text goes back into the box, so what you see is what will be pasted. A prompt longer than 6,000 characters asks before it is copied, with its exact size.

The pad remembers the last ten prompts in `prompt-pad.json` beside your settings, and never sends them anywhere. Double-click one (or select it and press Enter) to load it back into the box. **Forget** removes the selected prompt and **Forget all** empties the list — neither touches the text in the box or anything in Battle Lab. In portable mode the file travels with your other settings; your sign-in still does not.

The pad is not a library, but it can fill one: **Save to Battle Lab** (or Ctrl+S) files the prompt in Battle Lab under a `Prompt pad` category, named after its first line, and tells you so in the line under the box. Exactly the same text is never added twice — the pad says where it already is — and at Battle Lab's 200-prompt limit it says the library is full instead of adding. The box keeps its text, so you can still copy and open the same prompt.

If Settings → Behavior has "Clear copied prompts from the clipboard after…" turned on, a pad copy is cleared on that schedule too, unless you copy something else in the meantime or the app is locked.

## ArenaDesktop showed me an error — what now?

An error box means one part of the app hit something it did not expect. Your session is not closed and nothing was sent anywhere: ArenaDesktop has no telemetry, and a report leaves the machine only if you paste it somewhere yourself.

Since v0.13.0 the box says **what** failed and **where** in the app it was thrown, and **Copy details** puts a short report on the clipboard: the exception, the app frame that threw it, and the last 25 lines of the log — passed through the same redaction check the support bundle uses, so an address, an email or anything token-shaped in the log is stripped before it is copied. Pasting that into a bug report is usually the difference between "it broke" and a fix.

**Open log folder** takes you to `arenadesktop.log` if you would rather read it yourself: plain text, one line per event, rolled to `arenadesktop.log.old` at about 1 MB.

Beside it sits `run.log`, the session log: one run's trail of what you did — windows opening, mode jumps, downloads starting and finishing, settings changes — plus the errors that interrupted it. Every line passes through the same redactor the log viewer uses before it is written, so API keys, passwords and tokens never reach the file. If ArenaDesktop ever exits because of an error, it opens `run.log` in your text editor itself, so the trail is in front of you without being asked for; a normal, clean exit never does.

If it happens **every time you open Settings**, look at the top of the Settings window: since v0.13.0 a panel that cannot be read is named in a banner ("Some settings could not be shown") and the rest of the window still works. The name in that banner is the part worth reporting.

Settings is searchable: type a word to keep matching sections and controls visible. Down and Up browse matching controls; Enter scrolls to and focuses the selected one. Since v0.15.0, each section is grouped in a card and OK/Cancel stay at the bottom while you scroll.

Since v0.16.0, Account profiles can export and restore one profile's preferences (name, start page, downloads folder, color, zoom and data cap). The export can be password-encrypted; a plain JSON export warns that local profile details are readable. Neither form contains cookies or sign-in state. The **Open this profile’s site-data folder…** button opens the selected WebView2 folder for manual copying; exit ArenaDesktop fully before copying or restoring files. Windows protects sign-in cookies for the same Windows user on the same PC, so a copied folder may not keep a sign-in on a different PC or account.

If it happens **at launch**, the app says the main window could not be created and offers the same report; `--safe-mode` starts clean at the home page with the customisations bypassed, which is the way back in.

## How do I find a command without the menus?

Press **Ctrl+K** — or use ⋯ → **Tools** → *Command palette…*, the tray menu's **Command palette**, `--palette`, or an `arenadesktop://palette` link — and type the first few letters of what you want: a mode (`side`), a window (`settings`, `downloads`, `prompt pad`, `help`), a layout (`compact`, `rail`, `cycle`), or a verb (`zoom`, `print`, `find`). Each word you type must start a word in the command's name, group or keywords — the same rule Settings and Help search by, so one habit works in all three places.

It covers the whole ⋯ menu since v0.11.0 — including the log, the support bundle, Connection security, About, Save as PDF, opening a second window, the five named zoom levels, Quick ask and Lock ArenaDesktop — so anything the menus can do, this box can do too.

Move with **↑** and **↓**, run the highlighted command with **Enter**, and close the list with **Esc**.

Since v0.14.0 five verbs take an argument, and the row for it appears first: **`zoom 125`** (a percentage the page can do), **`find cables`** (opens the find bar with that text), **`profile Work`** (switches profile by name, id, or the start of a name), **`mode side`** (one jump to that Arena mode) and, since v0.14.0, **`saved cables`** (finds that saved prompt, copies it and opens Battle — exact name first, then a name that starts with your words, then one that contains them, then a category, then a body; a tie opens Battle Lab filtered to the matches rather than choosing for you). A malformed argument — `zoom 900`, an unknown profile — is treated as a search rather than clamped or guessed at. What you type after `find` goes into the find bar and nowhere else; it is not logged. The keys printed beside a row are the keys that actually work, so a key you changed in Settings shows up here as the one to press, not the default. With an empty box the list shows every command, grouped — which is a reasonable way to find out what the app can do.

A command that cannot work is not offered: *Lock ArenaDesktop* appears only once a lock is set, and a zoom level appears only when the current range can hold it.

The palette only runs commands the menus and keys already run, plus the five verbs above. It never opens a web address from the box (links have their own policy), it does not learn your habits or keep a history, and what you type is only logged as the *kind* of argument, never the words. It will not open while ArenaDesktop is locked: unlock first. `--palette` and the link wait behind the lock like every other flag.

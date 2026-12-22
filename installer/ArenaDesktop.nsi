; ArenaDesktop installer (NSIS) — per-user install, no admin required.
;
; Build (from the repo root, with the verified release publish staged):
;   makensis /DVERSION=0.1.0 /DARCH=x64 /DSTAGE=<publish dir> /DUNINSTALL_ENTRIES=<generated include> installer\ArenaDesktop.nsi
; Produces ArenaDesktop-Setup-v<VERSION>-<ARCH>.exe next to this script.
; ARCH is x64 and must match the staged publish. ARM64 was dropped in
; v0.7.0; the parameter stays so the script still names its output.
;
; Design notes (see DECISIONS.md, 2026-10-23):
; - Per-user install to %LOCALAPPDATA%\Programs\ArenaDesktop, HKCU uninstall
;   registration: matches the app's per-user data model and needs no UAC.
; - Uninstall removes the program and shortcuts but KEEPS the user's data
;   (%APPDATA%\ArenaDesktop settings/log and every profile folder under
;   %LOCALAPPDATA%\ArenaDesktop) unless the user answers Yes to the
;   "also delete" prompt — the same folders a zip user would delete by hand.
; - arenadesktop:// links (v1.0.0, S11 #99): the install registers the
;   per-user URL protocol under HKCU Software\Classes\arenadesktop —
;   no admin, and uninstall removes it ONLY when its command still
;   points at this install (a user who moved the app or registered
;   another copy keeps what the key says). The app also keeps the
;   registration in line with its Settings toggle at runtime, which
;   is how portable (zip) installs register: the toggle, not this
;   script, owns that case.
;
; Seamless update handshake:
; - Only an ArenaDesktop process at this installation's exact executable
;   path, in the installer's Windows session, is eligible for shutdown.
; - A separate portable copy by itself is left alone. If both kinds are
;   running or a same-session process cannot be identified, abort before
;   copying/removing files. Older clients share one exit IPC endpoint.
; - A confirmed installed instance gets a graceful exit request and a
;   bounded wait. A timeout aborts the operation; never force-kill by name.
; - Relaunch: the finish page's "Run ArenaDesktop" checkbox is the
;   ONLY interactive relaunch — MUI fires it as the wizard closes, so
;   the app starts after the installer is gone, and only when the box
;   is ticked. When the app WAS running at install start,
;   AdFinishPageShow pre-ticks the box (bring back what was open);
;   the user's untick always wins, and when nothing was running the
;   box is left exactly as MUI ships it. Silent (/S) runs have no
;   finish page, so the one exception: a hidden last section
;   relaunches the app when it was running AND the run is silent —
;   in-app installs have no checkbox, and the click on Install inside
;   the app is the consent.
; - The uninstaller runs the same close chain before removing files:
;   a running instance would otherwise lock the program folder (and,
;   when the user asks to delete data, the data folders too).
;
; Installer audit (v0.13.0, S9 #86):
; - Install folder: the directory page (MUI_PAGE_DIRECTORY) offers a
;   choice, still per-user with no admin, and InstallDirRegKey reads
;   the recorded folder back on upgrade, so an upgrade installs into
;   the SAME folder the user picked before — both predate this audit.
; - Desktop shortcut: an optional Components-page section, OFF by
;   default (unchanged). The audit's one fix: the choice is recorded
;   in HKCU "Software\ArenaDesktop" DesktopShortcut and pre-selected
;   on the next install/upgrade (.onInit), so upgrading no longer
;   silently drops a desktop shortcut the user once asked for.
;   Uninstall removes the registry key with the rest.

!ifndef VERSION
  !define VERSION "0.1.0"
!endif
!ifndef ARCH
  !define ARCH "x64"
!endif
!ifndef STAGE
  !error "Pass /DSTAGE=<publish output dir>"
!endif

Unicode true
Name "ArenaDesktop"
OutFile "ArenaDesktop-Setup-v${VERSION}-${ARCH}.exe"
InstallDir "$LOCALAPPDATA\Programs\ArenaDesktop"
InstallDirRegKey HKCU "Software\ArenaDesktop" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "ArenaDesktop"
VIAddVersionKey "FileDescription" "ArenaDesktop Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "MIT License"

; MakeNSIS compiles from this installer directory, not the caller directory.
!define MUI_ICON "..\src\ArenaDesktop\arena.ico"
!define MUI_UNICON "..\src\ArenaDesktop\arena.ico"

!include "MUI2.nsh"
!include "LogicLib.nsh"

!ifndef UNINSTALL_ENTRIES
  !error "Generate the inventory with installer/Write-UninstallEntries.ps1 and pass /DUNINSTALL_ENTRIES=<file>."
!endif

; Resolve no reparse directory in the known payload locations. Missing
; folders are normal on a fresh or partial install. Other read errors stop.
!macro AD_REQUIRE_ORDINARY_FOLDER DIRECTORY
  System::Call 'Kernel32::GetFileAttributesW(w "${DIRECTORY}") i.r0 ?e'
  Pop $1
  StrCpy $2 0
  ${If} $0 == -1
    ${If} $1 != 2
    ${AndIf} $1 != 3
      StrCpy $2 1
    ${EndIf}
  ${Else}
    IntOp $1 $0 & 0x410
    ${If} $1 != 0x10
      StrCpy $2 1
    ${EndIf}
  ${EndIf}
  ${If} $2 == 1
    DetailPrint "Stopped before changing program files: a program folder could not be verified."
    SetErrorLevel 1
    IfSilent +2 0
    MessageBox MB_OK|MB_ICONEXCLAMATION "A program folder could not be verified. Setup did not change program files."
    Abort
  ${EndIf}
!macroend
!include "${UNINSTALL_ENTRIES}"


!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\ArenaDesktop.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Run ArenaDesktop"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
; Seamless update: pre-tick the finish page's Run box when the app
; was running (see AdFinishPageShow). The define must sit immediately
; before the FINISH insert — MUI consumes (and undefines) it in that
; page's SHOW hook, after the checkbox exists and before it is
; displayed.
!define MUI_PAGE_CUSTOMFUNCTION_SHOW AdFinishPageShow
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

; ── Seamless update state (see the design note) ──
Var AdWasRunning  ; set only for this installation
Var AdRunning
Var AdCheckCode
Var AdTries

; Pass the filesystem path as data, not as PowerShell source or a shell command.
; 0 = confirmed installed instance, 3 = no installed instance, all else = stop.
!macro AD_CHECK_RUNNING
  System::Call 'Kernel32::SetEnvironmentVariableW(w "ARENA_INSTALL_EXACT_EXE", w "$INSTDIR\ArenaDesktop.exe") i.r0'
  ${If} $0 == 0
    StrCpy $AdRunning 2
  ${Else}
    ; NSIS runs as 32-bit on x64 Windows; redirected PowerShell cannot
    ; read the x64 ArenaDesktop executable path. Never resolve this via PATH.
    StrCpy $3 "$WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
    IfFileExists "$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" 0 +2
    StrCpy $3 "$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
    nsExec::ExecToStack /TIMEOUT=15000 '"$3" -NoProfile -NonInteractive -WindowStyle Hidden -Command "if (-not [Environment]::Is64BitProcess) { exit 9 }; $$ErrorActionPreference=[System.Management.Automation.ActionPreference]::Stop; try { $$target=[IO.Path]::GetFullPath($$env:ARENA_INSTALL_EXACT_EXE); $$session=[Diagnostics.Process]::GetCurrentProcess().SessionId; $$owned=0; $$other=0; foreach ($$p in @(Get-Process ArenaDesktop -ErrorAction SilentlyContinue)) { $$path=$$p.Path; if (-not $$path) { if ($$p.SessionId -eq $$session) { exit 9 }; continue }; $$full=[IO.Path]::GetFullPath($$path); if ([string]::Equals($$full,$$target,[StringComparison]::OrdinalIgnoreCase)) { if ($$p.SessionId -ne $$session -or -not [string]::Equals($$full,$$target,[StringComparison]::Ordinal)) { exit 9 }; $$owned++ } elseif ($$p.SessionId -eq $$session) { $$other++ } }; if ($$owned -eq 0) { exit 3 }; if ($$owned -eq 1 -and $$other -eq 0) { exit 0 }; exit 9 } catch { exit 9 }"'
    Pop $AdCheckCode
    Pop $0
    System::Call 'Kernel32::SetEnvironmentVariableW(w "ARENA_INSTALL_EXACT_EXE", p 0) i.r0'
    ${If} $AdCheckCode == 0
      StrCpy $AdRunning 1
    ${ElseIf} $AdCheckCode == 3
      StrCpy $AdRunning 0
    ${Else}
      StrCpy $AdRunning 2
    ${EndIf}
  ${EndIf}
!macroend

!macro AD_REQUIRE_STOPPED PREFIX
  ${If} $AdRunning != 0
    DetailPrint "${PREFIX}: could not confirm the installed app is closed. No program files were changed."
    SetErrorLevel 1
    IfSilent +2 0
    MessageBox MB_OK|MB_ICONEXCLAMATION "${PREFIX} stopped. Exit ArenaDesktop from its tray menu and try again. No program files were changed."
    Abort
  ${EndIf}
!macroend

!macro AD_CLOSE_RUNNING PREFIX
  DetailPrint "${PREFIX}: asking this installation to close."
  ExecWait '"$INSTDIR\ArenaDesktop.exe" --exit-for-update'
  StrCpy $AdTries 20
  ${Do}
    !insertmacro AD_CHECK_RUNNING
    ${If} $AdRunning != 1
      ${ExitDo}
    ${EndIf}
    IntOp $AdTries $AdTries - 1
    ${If} $AdTries <= 0
      ${ExitDo}
    ${EndIf}
    Sleep 500
  ${Loop}
!macroend

Section "ArenaDesktop" SecMain
  SectionIn RO

  ; ── Seamless update: close the running app BEFORE any file is
  ; copied ── (design note at the top). No prompts: this is invisible
  ; in the wizard and in silent runs alike. The DetailPrint lines are
  ; the evidence trail: open the install details view and the close
  ; tells its own story.
  !insertmacro AD_CHECK_RUNNING
  StrCpy $AdWasRunning $AdRunning
  ${If} $AdWasRunning == 1
    !insertmacro AD_CLOSE_RUNNING "Seamless update"
  ${EndIf}
  !insertmacro AD_REQUIRE_STOPPED "Seamless update"
  !insertmacro AD_PREFLIGHT_OWNED_FOLDERS

  SetOutPath "$INSTDIR"
  File /r "${STAGE}\*.*"

  WriteRegStr HKCU "Software\ArenaDesktop" "InstallDir" "$INSTDIR"

  ; Start Menu shortcut
  CreateDirectory "$SMPROGRAMS\ArenaDesktop"
  CreateShortcut "$SMPROGRAMS\ArenaDesktop\ArenaDesktop.lnk" "$INSTDIR\ArenaDesktop.exe"

  ; arenadesktop:// protocol registration (S11 #99) — per-user, the
  ; standard URL-protocol key shape. The in-app toggle syncs the same
  ; key at runtime; the two writers always write the same values.
  WriteRegStr HKCU "Software\Classes\arenadesktop" "" "URL:ArenaDesktop Link"
  WriteRegStr HKCU "Software\Classes\arenadesktop" "URL Protocol" ""
  WriteRegStr HKCU "Software\Classes\arenadesktop\shell\open\command" "" '"$INSTDIR\ArenaDesktop.exe" "%1"'

  ; Uninstaller + Apps & Features registration (per-user)
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ArenaDesktop" "DisplayName" "ArenaDesktop"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ArenaDesktop" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ArenaDesktop" "Publisher" "Sean Shaffer"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ArenaDesktop" "DisplayIcon" "$INSTDIR\ArenaDesktop.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ArenaDesktop" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ArenaDesktop" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ArenaDesktop" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ArenaDesktop" "NoRepair" 1
SectionEnd

Section /o "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\ArenaDesktop.lnk" "$INSTDIR\ArenaDesktop.exe"
SectionEnd

; S9 #86: record the desktop-shortcut choice for the next
; install/upgrade (read back by .onInit). Always runs.
Section "-RecordChoices" SecRecord
  SectionIn RO
  SectionGetFlags ${SecDesktop} $0
  IntOp $0 $0 & 1
  WriteRegDWORD HKCU "Software\ArenaDesktop" "DesktopShortcut" $0
SectionEnd

; Seamless update: the silent-mode relaunch exception (see the
; design note). Interactively the finish page's Run checkbox is the
; ONLY relaunch and this section must not fire — a /S run has no
; finish page, so a hidden LAST section reopens the app when (and
; only when) it was running AND the run is silent. In-app installs
; are that silent path, and their consent is the Install click inside
; the app.
Section "-AdSilentRelaunch" SecSilentRelaunch
  SectionIn RO
  ${If} $AdWasRunning == 1
    ${If} ${Silent}
      Exec '"$INSTDIR\ArenaDesktop.exe"'
    ${EndIf}
  ${EndIf}
SectionEnd

; Seamless update: finish-page SHOW hook (wired by the define before
; MUI_PAGE_FINISH). MUI calls it after the finish page's controls
; exist and before the dialog shows: when the app was running at
; install start, pre-tick "Run ArenaDesktop" — the very SendMessage
; MUI itself uses to check the box by default ($mui.FinishPage.Run
; is the checkbox's handle, MUI_FinishPage state in Finish.nsh;
; BM_SETCHECK/BST_CHECKED come from WinMessages.nsh via MUI2). The
; user's untick afterwards always wins; when nothing was running,
; the box keeps its stock state and this does nothing.
Function AdFinishPageShow
  ${If} $AdWasRunning == 1
    SendMessage $mui.FinishPage.Run ${BM_SETCHECK} ${BST_CHECKED} 0
  ${EndIf}
FunctionEnd

; S9 #86: restore the recorded desktop-shortcut choice (see the audit
; note at the top) so the Components page reflects what this user
; chose last time. First install: no value recorded, the section
; keeps its default (off). Defined after the sections on purpose —
; section constants only exist once their Section command is read.
Function .onInit
  ReadRegDWORD $0 HKCU "Software\ArenaDesktop" "DesktopShortcut"
  ${If} $0 == 1
    SectionSetFlags ${SecDesktop} 1
  ${EndIf}
FunctionEnd

LangString DESC_SecMain ${LANG_ENGLISH} "ArenaDesktop program files (required)."
LangString DESC_SecDesktop ${LANG_ENGLISH} "Adds a ArenaDesktop shortcut to your desktop."
!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} $(DESC_SecMain)
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} $(DESC_SecDesktop)
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  ; Seamless update: close the running app BEFORE anything is
  ; removed — a live instance locks the program files (and, when the
  ; user asks below to delete the data, the profile folders the web
  ; view holds open). Same chain as the installer's, same no-prompt
  ; shape; the DetailPrint lines tell the story in the details view.
  !insertmacro AD_CHECK_RUNNING
  ${If} $AdRunning == 1
    !insertmacro AD_CLOSE_RUNNING "Uninstall"
  ${EndIf}
  !insertmacro AD_REQUIRE_STOPPED "Uninstall"
  !insertmacro AD_PREFLIGHT_OWNED_FOLDERS

  ; arenadesktop:// registration (S11 #99): remove it only when it is
  ; still THIS install's command — never another copy's.
  ReadRegStr $0 HKCU "Software\Classes\arenadesktop\shell\open\command" ""
  ${If} $0 == '"$INSTDIR\ArenaDesktop.exe" "%1"'
    DeleteRegKey HKCU "Software\Classes\arenadesktop"
  ${EndIf}

  ; Program files and shortcuts
  Delete "$SMPROGRAMS\ArenaDesktop\ArenaDesktop.lnk"
  RMDir "$SMPROGRAMS\ArenaDesktop"
  Delete "$DESKTOP\ArenaDesktop.lnk"
  !insertmacro AD_REMOVE_PACKAGED_FILES

  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ArenaDesktop"
  DeleteRegKey HKCU "Software\ArenaDesktop"

  ; User data is kept by default (settings, log, and every sign-in profile).
  MessageBox MB_YESNO|MB_ICONQUESTION \
    "Also delete ArenaDesktop's settings and sign-in data?$\n$\nThis removes %APPDATA%\ArenaDesktop and the profile folders under %LOCALAPPDATA%\ArenaDesktop, signing you out of Arena on this PC. Your chats are in your Arena account and are not affected." \
    /SD IDNO IDNO keepData
    RMDir /r "$APPDATA\ArenaDesktop"
    ; Profile folders: WebView2, WebView2-<id>, ... under %LOCALAPPDATA%\ArenaDesktop
    RMDir /r "$LOCALAPPDATA\ArenaDesktop"
  keepData:
SectionEnd

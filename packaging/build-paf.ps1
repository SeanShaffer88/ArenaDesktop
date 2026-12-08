# Builds the ArenaDesktop portable installer: ArenaDesktopPortable_<version>.paf.exe.
#
# What a release hands out is two files: the NSIS setup program
# (installer/ArenaDesktop.nsi) and this one, a PortableApps.com Format
# installer of the same payload. It replaces the portable zip the
# releases carried up to v0.23.0. The steps:
#
#   1. The PortableApps.com Installer, pinned as portableapps_installer
#      in packaging/portableapps.json. It is downloaded (or taken from
#      -Package) and used only if its size and SHA-256 are the ones
#      written there. What is downloaded is an NSIS package of the
#      builder, not the builder: PortableApps.comInstaller.exe is taken
#      out of it with 7-Zip (which a windows-latest runner carries) and
#      the package itself is never run.
#   1b. Branding into the wizard's own slot (the trap the 2026-12-08
#      PAF-ONLY rule names): the Installer wizard DELETES any bitmap
#      placed in the tree (InstallerWizard.nsi, "Remove any existing
#      installer files"), so a loose banner in the tree is stripped.
#      The custom banner (assets/paf-installer-banner.bmp, 328x628,
#      24-bit) and the program icon are wired through the wizard's own
#      App\installer\ files in the extracted builder package, which
#      the wizard compiles INTO the .paf.exe — never through the tree.
#   2. The tree is staged from the checked-in PortableApps.com Format
#      source in packaging/paf, with the payload copied into
#      App\ArenaDesktop, the app icon into App\AppInfo, and the version
#      stamped into appinfo.ini (PackageVersion padded to four parts,
#      DisplayVersion as written). installer.ini already states the
#      upgrade rule: App and Other are replaced, Data is preserved
#      (RemoveAppDirectory=true, RemoveDataDirectory=false,
#      RemoveOtherDirectory=true).
#   3. The launcher: ArenaDesktopPortable.exe at the package root is
#      generated IN CI from App\AppInfo\Launcher\ArenaDesktopPortable.ini
#      by the official PortableApps.com Launcher Generator (pinned as
#      portableapps_launcher in packaging/portableapps.json). The
#      generator is run with the tree directory as its argument
#      (unattended mode) and compiles the INI into the launcher exe;
#      the script verifies it is a real launcher (MZ, not the payload
#      copy, carries the program icon's 256px frame). No launcher exe
#      is committed to the repo — a committed one was the v0.24.0
#      release blocker (release workflow run 48004450943). The app
#      needs nothing from the launcher for its data: in the package
#      layout it resolves its data root to the package's Data folder
#      itself (Core SettingsLocation).
#   4. The builder runs on the tree under a timeout (an incomplete
#      tree makes it wait forever on a prompt; the timeout turns that
#      into an error). The produced file is found on disk, not taken
#      from any report: exactly one ArenaDesktopPortable_*.paf.exe must
#      sit beside the tree. The builder names it with the version as
#      written (three parts); a four-part padded name is renamed to
#      the three-part release name.
#   5. Preflight: the branding and PAL cleanup are read back OUT of
#      the BUILT .paf.exe (7-Zip): the banner as
#      $PLUGINSDIR\modern-wizard.bmp byte-identical to the source,
#      the installer PE carrying the arena.ico 256px frame, the
#      launcher.ini cleanup entries, appinfo.ini starting at the
#      launcher, and exactly one .paf.exe with no portable .zip.
#
# Example (release pipeline):
#   packaging/build-paf.ps1 -PayloadDir publish/x64 -Version 0.24.0 `
#     -OutputDir out

[CmdletBinding()]
param(
    # Folder whose CONTENTS are the payload (the dotnet publish output,
    # with ArenaDesktop.exe at its root).
    [Parameter(Mandatory = $true)]
    [string]$PayloadDir,

    # Version to stamp. Defaults to the version in the shell csproj.
    [string]$Version,

    # A copy of the PortableApps.com Installer package that is already
    # on this machine, to use instead of downloading one. It is held
    # to the same size and SHA-256.
    [string]$Package,

    # Where the built .paf.exe goes. Defaults to <repo>\out.
    [string]$OutputDir
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Sha256([string]$path) {
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant()
}

# Read a BMP's size/format from its header (no decoder needed):
# BITMAPFILEHEADER (14 bytes, "BM") + BITMAPINFOHEADER (40 bytes).
function Get-BmpInfo([string]$path) {
    $bytes = [System.IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 54 -or $bytes[0] -ne 0x42 -or $bytes[1] -ne 0x4D) {
        throw "$path is not a BMP file."
    }
    $headerSize = [System.BitConverter]::ToInt32($bytes, 14)
    if ($headerSize -ne 40) { throw "$path is not a 40-byte BITMAPINFOHEADER BMP." }
    return [pscustomobject]@{
        Width        = [System.BitConverter]::ToInt32($bytes, 18)
        Height       = [Math]::Abs([System.BitConverter]::ToInt32($bytes, 22))
        BitsPerPixel = [System.BitConverter]::ToInt16($bytes, 28)
        Compression  = [System.BitConverter]::ToInt32($bytes, 30)
    }
}

# The PNG frame of an .ico file at the requested width (width byte 0
# is the 256px frame), returned as raw bytes — the same bytes a
# compiled exe carries in its icon resources, so a byte search proves
# an exe was built from this icon. With no width given it is the
# 256px frame; with 16 or 32 it is the frame the PortableApps.com
# Installer requires as appicon_16.png / appicon_32.png.
function Get-IcoPngFrame([string]$path, [int]$width = 0) {
    # The ICO directory stores 256 as width byte 0; accept 256 as
    # well as 0 for that frame.
    if ($width -eq 256) { $width = 0 }
    $bytes = [System.IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 6 -or $bytes[0] -ne 0 -or $bytes[1] -ne 0 -or $bytes[2] -ne 1 -or $bytes[3] -ne 0) {
        throw "$path is not an .ico file."
    }
    $count = [System.BitConverter]::ToUInt16($bytes, 4)
    for ($i = 0; $i -lt $count; $i++) {
        $off = 6 + ($i * 16)
        $frameWidth = $bytes[$off]
        $size = [System.BitConverter]::ToInt32($bytes, $off + 8)
        $dataOff = [System.BitConverter]::ToInt32($bytes, $off + 12)
        if ($frameWidth -eq $width -and $size -gt 8 -and $dataOff + $size -le $bytes.Length -and
            $bytes[$dataOff] -eq 0x89 -and $bytes[$dataOff + 1] -eq 0x50 -and
            $bytes[$dataOff + 2] -eq 0x4E -and $bytes[$dataOff + 3] -eq 0x47) {
            return ,$bytes[$dataOff..($dataOff + $size - 1)]
        }
    }
    $displayWidth = if ($width -eq 0) { 256 } else { $width }
    throw "$path has no ${displayWidth}px PNG frame."
}

# The width/height of a PNG's IHDR (big-endian, offsets 16/20).
# Every byte is cast to [int] BEFORE shifting: PowerShell shifts a
# [byte] in its own 8-bit width, so [byte]1 -shl 8 is 0, not 256 —
# the 256px frame read 0x0 and the check below threw, which killed
# release run 48012845337. A 16px or 32px frame never trips it: only
# its last byte is nonzero, and that byte is never shifted.
function Get-PngSize([byte[]]$bytes) {
    if ($bytes.Length -lt 24 -or $bytes[0] -ne 0x89 -or $bytes[1] -ne 0x50 -or
        $bytes[2] -ne 0x4E -or $bytes[3] -ne 0x47) {
        throw "Not a PNG file."
    }
    return [pscustomobject]@{
        Width  = ([int]$bytes[16] -shl 24) -bor ([int]$bytes[17] -shl 16) -bor ([int]$bytes[18] -shl 8) -bor [int]$bytes[19]
        Height = ([int]$bytes[20] -shl 24) -bor ([int]$bytes[21] -shl 16) -bor ([int]$bytes[22] -shl 8) -bor [int]$bytes[23]
    }
}

# True when $needle's bytes occur verbatim inside $haystack's bytes.
function Test-BytesContain([byte[]]$haystack, [byte[]]$needle) {
    if ($needle.Length -eq 0 -or $needle.Length -gt $haystack.Length) { return $false }
    for ($i = 0; $i -le $haystack.Length - $needle.Length; $i++) {
        if ($haystack[$i] -ne $needle[0]) { continue }
        $found = $true
        for ($j = 1; $j -lt $needle.Length; $j++) {
            if ($haystack[$i + $j] -ne $needle[$j]) { $found = $false; break }
        }
        if ($found) { return $true }
    }
    return $false
}

# Run a program to the end with its output captured and a timeout: a
# windowed program is not waited for by PowerShell unless it is made
# to, and the official builder waits forever on a prompt when a tree
# is incomplete.
function Invoke-Program([string]$file, [string[]]$arguments, [int]$seconds = 600) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $file
    foreach ($a in $arguments) { $psi.ArgumentList.Add($a) }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $psi.CreateNoWindow = $true
    $process = [System.Diagnostics.Process]::Start($psi)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $finished = $process.WaitForExit($seconds * 1000)
    if (-not $finished) {
        try { $process.Kill($true) } catch { }
        return [pscustomobject]@{ Code = -1; Out = ""; Err = "timed out after $seconds s" }
    }
    $process.WaitForExit()
    return [pscustomobject]@{ Code = $process.ExitCode; Out = $stdout.Result; Err = $stderr.Result }
}

# Download one pinned file, or take the copy that is already here, and
# hold it to the pin either way. A file that is not the pinned one is
# deleted and the script stops: it is somebody else's program, and it
# is not run.
function Get-Pinned([string]$name, [string]$url, [long]$size, [string]$sha256, [string]$dest, [string]$local) {
    if ($local) {
        Copy-Item -LiteralPath (Resolve-Path $local).Path -Destination $dest
        Write-Host "  taken from $local"
    } else {
        for ($attempt = 1; $attempt -le 4 -and -not (Test-Path -LiteralPath $dest); $attempt++) {
            try {
                Invoke-WebRequest -Uri $url -OutFile $dest -UseBasicParsing -MaximumRedirection 5
                Write-Host "  downloaded from $url"
            } catch {
                Write-Host "  attempt ${attempt}: $($_.Exception.Message)"
                Remove-Item -LiteralPath $dest -Force -ErrorAction SilentlyContinue
                Start-Sleep -Seconds (5 * $attempt)
            }
        }
    }
    if (-not (Test-Path -LiteralPath $dest)) {
        throw "$name could not be downloaded from $url"
    }
    $gotSize = (Get-Item -LiteralPath $dest).Length
    $gotSum = Sha256 $dest
    Write-Host "  $gotSize bytes, sha256 $gotSum"
    if ($gotSize -ne $size -or $gotSum -ne $sha256) {
        Remove-Item -LiteralPath $dest -Force -ErrorAction SilentlyContinue
        throw "That is not the file packaging/portableapps.json names ($size bytes, sha256 $sha256). It was not run."
    }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $repoRoot 'src/ArenaDesktop/ArenaDesktop.csproj'))).SelectSingleNode('//Version').InnerText
    if (-not $Version) { throw 'Could not read the version from src/ArenaDesktop/ArenaDesktop.csproj.' }
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "The version is '$Version', not three numbers" }
$padded = "$Version.0"
$pafName = "ArenaDesktopPortable_$Version.paf.exe"
Write-Host "=== portable installer: ArenaDesktop $Version ==="

$PayloadDir = (Resolve-Path $PayloadDir).Path
if (-not (Test-Path (Join-Path $PayloadDir 'ArenaDesktop.exe'))) {
    throw "Payload $PayloadDir does not contain ArenaDesktop.exe — pass the dotnet publish folder."
}
if (-not $OutputDir) { $OutputDir = Join-Path $repoRoot 'out' }
New-Item -ItemType Directory -Force $OutputDir | Out-Null
$OutputDir = (Resolve-Path $OutputDir).Path

$pins = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'portableapps.json') | ConvertFrom-Json

$work = Join-Path ([IO.Path]::GetTempPath()) "arenadesktop-paf-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force $work | Out-Null
try {
    # ---- 1. the PortableApps.com Installer, out of its package --------
    $pin = $pins.portableapps_installer
    $pkgDir = Join-Path $work 'portableapps'
    New-Item -ItemType Directory -Force $pkgDir | Out-Null
    $pkg = Join-Path $pkgDir $pin.asset
    Write-Host "--- PortableApps.com Installer $($pin.version): $($pin.asset)"
    Get-Pinned $pin.asset $pin.url ([long]$pin.size) $pin.sha256 $pkg $Package

    $sevenZip = $null
    foreach ($candidate in @("C:\Program Files\7-Zip\7z.exe", "C:\Program Files (x86)\7-Zip\7z.exe")) {
        if (Test-Path -LiteralPath $candidate) { $sevenZip = $candidate; break }
    }
    if (-not $sevenZip) {
        $found = Get-Command '7z.exe' -ErrorAction SilentlyContinue
        if ($found) { $sevenZip = $found.Source }
    }
    if (-not $sevenZip) {
        throw '7-Zip is not on this machine, and the PortableApps.com Installer is taken out of its package with nothing else. A windows-latest runner carries it.'
    }
    $builderDir = Join-Path $pkgDir 'builder'
    Write-Host "--- take the builder out of its package: $sevenZip"
    $r = Invoke-Program $sevenZip @('x', '-y', "-o$builderDir", $pkg) 120
    if ($r.Code -ne 0) { throw "7-Zip could not open the package (exit $($r.Code)): $($r.Out) $($r.Err)" }
    $builder = Join-Path $builderDir 'PortableApps.comInstaller.exe'
    if (-not (Test-Path -LiteralPath $builder)) {
        throw "The package holds no PortableApps.comInstaller.exe at its root."
    }
    Write-Host "  builder: $((Get-Item -LiteralPath $builder).Length) bytes"

    # ---- 1b. branding into the wizard's own slot -----------------------
    # The wizard copies $EXEDIR\App\installer\*.* into the tree's
    # Other\Source and compiles PortableApps.comInstaller.bmp/.ico
    # into the .paf.exe — and deletes any bitmap of that name placed
    # in the tree first. So the custom banner and installer icon go
    # HERE, in the extracted builder package, never in the tree.
    $bannerSrc = Join-Path $repoRoot 'assets\paf-installer-banner.bmp'
    $bannerInfo = Get-BmpInfo $bannerSrc
    if ($bannerInfo.Width -ne 328 -or $bannerInfo.Height -ne 628 -or
        $bannerInfo.BitsPerPixel -ne 24 -or $bannerInfo.Compression -ne 0) {
        throw "assets/paf-installer-banner.bmp must be 328x628, 24-bit, uncompressed (got $($bannerInfo.Width)x$($bannerInfo.Height), $($bannerInfo.BitsPerPixel)-bit, compression $($bannerInfo.Compression))."
    }
    $wizardBmp = Join-Path $builderDir 'App\installer\PortableApps.comInstaller.bmp'
    $wizardIco = Join-Path $builderDir 'App\installer\PortableApps.comInstaller.ico'
    if (-not (Test-Path -LiteralPath $wizardBmp)) { throw "The builder package holds no App\installer\PortableApps.comInstaller.bmp — the pin moved; re-check the branding slot." }
    if (-not (Test-Path -LiteralPath $wizardIco)) { throw "The builder package holds no App\installer\PortableApps.comInstaller.ico — the pin moved; re-check the branding slot." }
    $bannerHash = Sha256 $bannerSrc
    $iconHash = Sha256 (Join-Path $repoRoot 'src\ArenaDesktop\arena.ico')
    Copy-Item -LiteralPath $bannerSrc -Destination $wizardBmp -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'src\ArenaDesktop\arena.ico') -Destination $wizardIco -Force
    if ((Sha256 $wizardBmp) -ne $bannerHash) { throw "The custom banner did not land in the builder package." }
    if ((Sha256 $wizardIco) -ne $iconHash) { throw "The program icon did not land in the builder package." }
    Write-Host "  branding: custom banner + arena.ico in the builder's App\installer slot"

    # ---- 2. the tree ---------------------------------------------------
    $tree = Join-Path $work 'ArenaDesktopPortable'
    Write-Host '--- stage the tree from packaging/paf'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'paf') -Destination $tree -Recurse
    # Placeholder keep-files are version-control scaffolding, not payload.
    Get-ChildItem -LiteralPath $tree -Recurse -Force -Filter '.gitkeep' | Remove-Item -Force

    $appDir = Join-Path $tree 'App\ArenaDesktop'
    New-Item -ItemType Directory -Force $appDir | Out-Null
    Copy-Item -Path (Join-Path $PayloadDir '*') -Destination $appDir -Recurse -Force
    Write-Host "  payload: $(@(Get-ChildItem -LiteralPath $appDir -Recurse -File -Force).Count) files"

    # Icons, from the app's own icon (the PAF-only rule): the installer
    # and the launcher both carry the app icon. appicon.ico is arena.ico
    # itself, so it cannot drift; appicon_128.png is the same icon at
    # 128x128 for the PortableApps.com Platform menu. The custom
    # left-side banner does NOT live in the tree: the Installer wizard
    # deletes any bitmap placed there, so it goes through the wizard's
    # own App\installer slot (step 1b) from assets/paf-installer-banner.bmp.
    Copy-Item (Join-Path $repoRoot 'src/ArenaDesktop/arena.ico') (Join-Path $tree 'App\AppInfo\appicon.ico') -Force
    if (-not (Test-Path -LiteralPath (Join-Path $tree 'App\AppInfo\appicon_128.png'))) {
        throw "The package tree is missing App\AppInfo\appicon_128.png — it is part of the PAF-only portable rule and must be in packaging/paf."
    }
    # The installer's required 16px/32px icon PNGs: the official
    # installer refuses to build without App\AppInfo\appicon_16.png
    # and appicon_32.png (CrimsonInstall src/paf.rs, the unattended
    # contract — the tree shipped without them, and the builder then
    # waited on an interactive prompt until the 600 s timeout, which
    # is what killed the v0.24.0 release run 48007880390). The 256px
    # PNG rides along for the Platform menu (DevTools
    # portableapps/checklists/package-checklist.md lists
    # 16/32/75/128/256; 75 has no frame in arena.ico and is not
    # installer-required, so it is not derived). arena.ico carries
    # PNG frames at all three sizes, so take them out of the icon
    # verbatim — no resampling, no drift — and check each frame's
    # IHDR really is the size its name claims.
    $appInfoDir = Join-Path $tree 'App\AppInfo'
    foreach ($size in @(16, 32, 256)) {
        $frame = Get-IcoPngFrame (Join-Path $repoRoot 'src\ArenaDesktop\arena.ico') $size
        $pngSize = Get-PngSize $frame
        if ($pngSize.Width -ne $size -or $pngSize.Height -ne $size) {
            throw "arena.ico's ${size}px PNG frame is $($pngSize.Width)x$($pngSize.Height), not ${size}x${size}."
        }
        [System.IO.File]::WriteAllBytes((Join-Path $appInfoDir "appicon_$size.png"), $frame)
    }
    Write-Host "  icons: appicon_16.png + appicon_32.png + appicon_256.png from arena.ico"
    if (-not (Select-String -LiteralPath (Join-Path $tree 'App\AppInfo\appinfo.ini') -Pattern 'ExtractIcon=App\\ArenaDesktop\\ArenaDesktop\.exe' -Quiet)) {
        throw "appinfo.ini has no ExtractIcon pointing at the payload exe — the installer and launcher icons would not match the app icon."
    }

    # ---- 3. the real PortableApps.com Launcher, generated in CI --------
    # The pinned Launcher 2.2.9 generator compiles the checked-in
    # launcher INI into a real PAL launcher exe at the tree root.
    # Its CLI is a directory argument: with one, the wizard skips its
    # pages and compiles unattended. No launcher exe is committed to
    # this repo — a committed one was the v0.24.0 release blocker
    # (the release workflow failed with
    # "packaging/paf/ArenaDesktopPortable.exe missing").
    $launcherPin = $pins.portableapps_launcher
    if (-not $launcherPin) { throw "packaging/portableapps.json has no portableapps_launcher pin — the launcher generator cannot be held to a pin." }
    $launcherDir = Join-Path $work 'portableapps-launcher'
    New-Item -ItemType Directory -Force $launcherDir | Out-Null
    $launcherPkg = Join-Path $launcherDir $launcherPin.asset
    Write-Host "--- PortableApps.com Launcher $($launcherPin.version): $($launcherPin.asset)"
    Get-Pinned $launcherPin.asset $launcherPin.url ([long]$launcherPin.size) $launcherPin.sha256 $launcherPkg $null
    $launcherBuilderDir = Join-Path $launcherDir 'builder'
    $r = Invoke-Program $sevenZip @('x', '-y', "-o$launcherBuilderDir", $launcherPkg) 120
    if ($r.Code -ne 0) { throw "7-Zip could not open the Launcher package (exit $($r.Code)): $($r.Out) $($r.Err)" }
    $generator = Join-Path $launcherBuilderDir 'PortableApps.comLauncherGenerator.exe'
    if (-not (Test-Path -LiteralPath $generator)) {
        throw "The Launcher package holds no PortableApps.comLauncherGenerator.exe at its root."
    }
    $payloadExe = Join-Path $appDir 'ArenaDesktop.exe'
    $payloadHash = Sha256 $payloadExe
    Write-Host '--- PortableApps.com Launcher generator'
    $r = Invoke-Program $generator @($tree) 600
    if ($r.Code -ne 0) { throw "The Launcher generator failed (exit $($r.Code)): $($r.Out) $($r.Err)" }
    $rootLauncher = Join-Path $tree 'ArenaDesktopPortable.exe'
    if (-not (Test-Path -LiteralPath $rootLauncher)) {
        throw "The generator left no ArenaDesktopPortable.exe at the tree root."
    }
    $launcherBytes = [System.IO.File]::ReadAllBytes($rootLauncher)
    if ($launcherBytes.Length -lt 2 -or $launcherBytes[0] -ne 0x4D -or $launcherBytes[1] -ne 0x5A) {
        throw "ArenaDesktopPortable.exe does not start with MZ: it is not a Windows program."
    }
    if ((Sha256 $rootLauncher) -eq $payloadHash) {
        throw "ArenaDesktopPortable.exe is still a copy of the app exe — the generator did not replace it."
    }
    $iconFrame = Get-IcoPngFrame (Join-Path $repoRoot 'src\ArenaDesktop\arena.ico')
    if (-not (Test-BytesContain $launcherBytes $iconFrame)) {
        throw "ArenaDesktopPortable.exe does not carry the program icon's 256px frame — the launcher icon does not match arena.ico."
    }
    Write-Host "  launcher: ArenaDesktopPortable.exe generated, program icon embedded"

    # The Platform launches [Control] Start. It must point at the
    # launcher, or PAL would never run. The checked-in appinfo.ini
    # already says Start=ArenaDesktopPortable.exe; refuse to rewrite
    # it blindly if that ever changes.
    $appInfoText = [System.IO.File]::ReadAllText((Join-Path $tree 'App\AppInfo\appinfo.ini'))
    if (-not $appInfoText.Contains('Start=ArenaDesktopPortable.exe')) {
        throw "appinfo.ini does not carry the expected Start line (Start=ArenaDesktopPortable.exe); refusing to rewrite it blindly."
    }

    # Stamp the version into appinfo.ini (PackageVersion is four-part).
    $appInfo = Join-Path $tree 'App\AppInfo\appinfo.ini'
    $text = Get-Content -Raw -LiteralPath $appInfo
    $text = $text -replace '(?m)^PackageVersion=.*$', "PackageVersion=$padded"
    $text = $text -replace '(?m)^DisplayVersion=.*$', "DisplayVersion=$Version"
    [IO.File]::WriteAllText($appInfo, $text, [Text.Encoding]::ASCII)

    # help.html at the tree root: the official installer expects it
    # (CrimsonInstall src/paf.rs, the unattended contract) — the same
    # minimal page paf-tree writes, with this release's version.
    $helpHtml = @"
<!DOCTYPE html>
<html>
<head>
<meta charset="utf-8">
<title>ArenaDesktop Portable Help</title>
</head>
<body>
<h1>ArenaDesktop Portable</h1>
<p>A native Windows desktop client for Arena (arena.ai)</p>
<p>Version $Version. Publisher: Sean Shaffer.</p>
</body>
</html>
"@
    [System.IO.File]::WriteAllText((Join-Path $tree 'help.html'), $helpHtml)
    Write-Host "  help: help.html at the tree root"

    # ---- verify the unattended contract before the builder runs ----
    # Every piece the official installer checks for must be in the
    # staged tree, or it stops at an interactive prompt instead of
    # exiting — on a headless runner the process then waits forever
    # (v0.24.0 run 48007880390: the builder hit the 600 s timeout
    # because help.html and appicon_16/32.png were missing from the
    # tree). Fail fast here, naming the gap, instead of timing out.
    $missing = New-Object System.Collections.Generic.List[string]
    foreach ($need in @('ArenaDesktopPortable.exe', 'help.html',
                        'App\AppInfo\appicon.ico', 'App\AppInfo\appicon_16.png',
                        'App\AppInfo\appicon_32.png', 'App\AppInfo\appicon_256.png',
                        'App\AppInfo\appinfo.ini')) {
        if (-not (Test-Path -LiteralPath (Join-Path $tree $need))) { $missing.Add($need) }
    }
    $stagedAppInfo = [System.IO.File]::ReadAllText((Join-Path $tree 'App\AppInfo\appinfo.ini'))
    foreach ($need in @('Type=PortableApps.comFormat', 'AppID=ArenaDesktopPortable',
                        "PackageVersion=$padded", "DisplayVersion=$Version",
                        'Start=ArenaDesktopPortable.exe')) {
        if (-not $stagedAppInfo.Contains($need)) { $missing.Add("appinfo.ini is missing '$need'") }
    }
    if ($missing.Count -gt 0) {
        throw "The staged tree is missing the pieces the PortableApps.com Installer needs for an unattended build: $($missing -join '; '). Fix the tree — a missing piece makes the installer wait on a prompt forever, and no timeout fixes that."
    }

    # ---- 3. build -------------------------------------------------------
    Write-Host '--- PortableApps.com Installer'
    # 900 s, MuseDesktop parity: the builder's own work takes ~2 min
    # for a comparable payload (MuseDesktop v2.6.0 release), so a
    # timeout here means a prompt, not slow compression.
    $r = Invoke-Program $builder @($tree) 900
    if ($r.Code -ne 0) { throw "The PortableApps.com Installer failed (exit $($r.Code)): $($r.Out) $($r.Err)" }
    $onDisk = @(Get-ChildItem -LiteralPath $work -Filter 'ArenaDesktopPortable_*.paf.exe' -File -Force)
    if ($onDisk.Count -ne 1) {
        throw "The builder produced $($onDisk.Count) ArenaDesktopPortable_*.paf.exe files beside the tree; exactly one was expected."
    }
    $paf = $onDisk[0].FullName
    if ($onDisk[0].Name -cne $pafName) {
        if ($onDisk[0].Name -ceq "ArenaDesktopPortable_$padded.paf.exe") {
            Write-Host "  NOTE: the builder made '$($onDisk[0].Name)'; the release name is '$pafName' — renaming."
            Move-Item -LiteralPath $paf -Destination (Join-Path $work $pafName)
            $paf = Join-Path $work $pafName
        } else {
            throw "The builder made '$($onDisk[0].Name)'; '$pafName' was expected."
        }
    }
    $bytes = [System.IO.File]::ReadAllBytes($paf)
    if ($bytes.Length -lt 2 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
        throw "$pafName does not start with MZ: it is not a Windows program."
    }

    # ---- preflight: read the branding + cleanup back out of the ------
    # BUILT .paf.exe. The wizard compiles the banner and icon INTO
    # the installer — it does not ship Other\Source in the payload,
    # so no Other\Source\... file can ever be read back. The banner
    # is read back as the NSIS reserved file 7-Zip surfaces as
    # $PLUGINSDIR\modern-wizard.bmp (byte-identical to the source
    # BMP in the official 3.9.26 package) and the icon as the
    # installer's PE file icon (its 256px PNG frame). Extract with
    # 7-Zip and check (1) the output is a .paf.exe and no portable
    # .zip was produced, (2) the launcher.ini PAL cleanup entries
    # are present, (3) installer + launcher icons match arena.ico,
    # (4) the banner image is present with the right hash. A failure
    # here is a release blocker, not a warning.
    $verifyDir = Join-Path $work 'verify'
    $r = Invoke-Program $sevenZip @('x', '-y', "-o$verifyDir", $paf) 120
    if ($r.Code -ne 0) { throw "7-Zip could not open the built $pafName (exit $($r.Code)): $($r.Out) $($r.Err)" }
    $preflight = New-Object System.Collections.Generic.List[string]
    $builtBmp = Join-Path $verifyDir '$PLUGINSDIR\modern-wizard.bmp'
    if (-not (Test-Path -LiteralPath $builtBmp)) { $preflight.Add('built .paf.exe holds no $PLUGINSDIR\modern-wizard.bmp (the compiled-in installer banner is missing)') }
    elseif ((Sha256 $builtBmp) -ne $bannerHash) { $preflight.Add('built .paf.exe banner is not assets/paf-installer-banner.bmp') }
    else {
        $builtBmpInfo = Get-BmpInfo $builtBmp
        if ($builtBmpInfo.Width -ne 328 -or $builtBmpInfo.Height -ne 628) { $preflight.Add("built .paf.exe banner is $($builtBmpInfo.Width)x$($builtBmpInfo.Height), not 328x628") }
    }
    if (-not (Test-BytesContain $bytes $iconFrame)) { $preflight.Add('built .paf.exe does not carry the program icon frame (its file icon is not arena.ico)') }
    $builtLauncherIni = Join-Path $verifyDir 'App\AppInfo\Launcher\ArenaDesktopPortable.ini'
    if (-not (Test-Path -LiteralPath $builtLauncherIni)) { $preflight.Add('built .paf.exe holds no App\AppInfo\Launcher\ArenaDesktopPortable.ini') }
    else {
        $builtLauncherText = [System.IO.File]::ReadAllText($builtLauncherIni)
        foreach ($need in @('[RegistryCleanupForce]',
                            'HKCU\Software\Classes\arenadesktop',
                            '[RegistryValueBackupDelete]',
                            'HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ArenaDesktop')) {
            if (-not $builtLauncherText.Contains($need)) { $preflight.Add("launcher.ini in the built .paf.exe is missing '$need'") }
        }
    }
    $builtAppInfo = Join-Path $verifyDir 'App\AppInfo\appinfo.ini'
    if (-not (Test-Path -LiteralPath $builtAppInfo) -or
        -not ([System.IO.File]::ReadAllText($builtAppInfo)).Contains('Start=ArenaDesktopPortable.exe')) {
        $preflight.Add('built .paf.exe appinfo.ini does not start at the launcher (Start=ArenaDesktopPortable.exe)')
    }
    if (-not (Test-Path -LiteralPath (Join-Path $verifyDir 'ArenaDesktopPortable.exe'))) {
        $preflight.Add('built .paf.exe holds no ArenaDesktopPortable.exe launcher at its root')
    }
    $zips = @(Get-ChildItem -LiteralPath $work -Filter '*.zip' -File -Force -Recurse -ErrorAction SilentlyContinue)
    if ($zips.Count -gt 0) { $preflight.Add("a portable .zip was produced ($($zips[0].Name)); the portable is a .paf.exe only") }
    if ($preflight.Count -gt 0) { throw "PAF preflight failed: $($preflight -join '; ')." }
    Write-Host '  preflight: .paf.exe only, banner + icons match, PAL cleanup present in the built artifact'

    Copy-Item -LiteralPath $paf -Destination (Join-Path $OutputDir $pafName) -Force
    Write-Host "=== $pafName  $((Get-Item $paf).Length) bytes -> $OutputDir"
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

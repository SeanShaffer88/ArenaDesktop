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
#   2. The tree is staged from the checked-in PortableApps.com Format
#      source in packaging/paf, with the payload copied into
#      App\ArenaDesktop, the app icon into App\AppInfo, and the version
#      stamped into appinfo.ini (PackageVersion padded to four parts,
#      DisplayVersion as written). installer.ini already states the
#      upgrade rule: App and Other are replaced, Data is preserved
#      (RemoveAppDirectory=true, RemoveDataDirectory=false,
#      RemoveOtherDirectory=true).
#   3. The launcher: ArenaDesktopPortable.exe at the package root is
#      generated from App\AppInfo\Launcher\ArenaDesktopPortable.ini by
#      the official PortableApps.com Launcher Generator. It is a
#      committed file (packaging/paf/ArenaDesktopPortable.exe); this
#      script refuses to build a package without it rather than ship a
#      tree that cannot start. The app needs nothing from the launcher
#      for its data: in the package layout it resolves its data root to
#      the package's Data folder itself (Core SettingsLocation).
#   4. The builder runs on the tree under a timeout (an incomplete
#      tree makes it wait forever on a prompt; the timeout turns that
#      into an error). The produced file is found on disk, not taken
#      from any report: exactly one ArenaDesktopPortable_*.paf.exe must
#      sit beside the tree. The builder names it with the version as
#      written (three parts); a four-part padded name is renamed to
#      the three-part release name.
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
    # 128x128 for the PortableApps.com Platform menu; installer.bmp is
    # the custom left-side banner (164x314, black/crimson, ArenaDesktop
    # wordmark + the arena.ico mark) the installer shows instead of the
    # generic PortableApps banner. All three are checked here so a tree
    # missing one fails the build, not the release.
    Copy-Item (Join-Path $repoRoot 'src/ArenaDesktop/arena.ico') (Join-Path $tree 'App\AppInfo\appicon.ico') -Force
    foreach ($art in @('App\AppInfo\appicon_128.png', 'App\AppInfo\installer.bmp')) {
        if (-not (Test-Path -LiteralPath (Join-Path $tree $art))) {
            throw "The package tree is missing $art — it is part of the PAF-only portable rule and must be in packaging/paf."
        }
    }
    if (-not (Select-String -LiteralPath (Join-Path $tree 'App\AppInfo\appinfo.ini') -Pattern 'ExtractIcon=App\\ArenaDesktop\\ArenaDesktop\.exe' -Quiet)) {
        throw "appinfo.ini has no ExtractIcon pointing at the payload exe — the installer and launcher icons would not match the app icon."
    }

    # The launcher, generated once from the checked-in INI by the
    # official PortableApps.com Launcher Generator and committed beside
    # the tree source. No launcher, no package.
    $launcher = Join-Path $PSScriptRoot 'paf\ArenaDesktopPortable.exe'
    if (-not (Test-Path -LiteralPath $launcher)) {
        throw "packaging/paf/ArenaDesktopPortable.exe is missing. Generate it once with the official PortableApps.com Launcher Generator from packaging/paf/App/AppInfo/Launcher/ArenaDesktopPortable.ini, commit it as packaging/paf/ArenaDesktopPortable.exe, and re-run."
    }
    Copy-Item -LiteralPath $launcher -Destination (Join-Path $tree 'ArenaDesktopPortable.exe') -Force

    # Stamp the version into appinfo.ini (PackageVersion is four-part).
    $appInfo = Join-Path $tree 'App\AppInfo\appinfo.ini'
    $text = Get-Content -Raw -LiteralPath $appInfo
    $text = $text -replace '(?m)^PackageVersion=.*$', "PackageVersion=$padded"
    $text = $text -replace '(?m)^DisplayVersion=.*$', "DisplayVersion=$Version"
    [IO.File]::WriteAllText($appInfo, $text, [Text.Encoding]::ASCII)

    # ---- 3. build -------------------------------------------------------
    Write-Host '--- PortableApps.com Installer'
    $r = Invoke-Program $builder @($tree) 600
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
    Copy-Item -LiteralPath $paf -Destination (Join-Path $OutputDir $pafName) -Force
    Write-Host "=== $pafName  $((Get-Item $paf).Length) bytes -> $OutputDir"
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

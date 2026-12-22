
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath $Stage)
if (!$root.PSIsContainer -or ($root.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Choose an ordinary staging directory.'
}
$pending = [Collections.Generic.Queue[IO.DirectoryInfo]]::new()
$pending.Enqueue($root)
$files = [Collections.Generic.List[string]]::new()
$dirs = [Collections.Generic.List[string]]::new()
while ($pending.Count) {
    $current = $pending.Dequeue()
    foreach ($item in Get-ChildItem -LiteralPath $current.FullName -Force) {
        $rel = [IO.Path]::GetRelativePath($root.FullName, $item.FullName)
        if ($rel -cnotmatch '^(?:[A-Za-z0-9_. -]+\\)*[A-Za-z0-9_. -]+$' -or
            ($rel.Split('\') | Where-Object { $_ -in @('.', '..') -or $_.EndsWith('.') -or $_.EndsWith(' ') })) {
            throw 'The staging tree contains a path outside the packaging name rules.'
        }
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'The staging tree contains a linked entry.'
        }
        if ($item.PSIsContainer) {
            $dirs.Add($rel)
            $pending.Enqueue($item)
        } else {
            $files.Add($rel)
        }
    }
}
if ($files -notcontains 'ArenaDesktop.exe') { throw 'Stage has no app executable.' }
if ($files -contains 'Uninstall.exe') { throw 'Stage contains the reserved uninstaller name.' }
$files.Sort([StringComparer]::Ordinal)
$dirs.Sort([StringComparer]::Ordinal)
$macros = [Collections.Generic.List[string]]::new()
$macros.Add('!macro AD_PREFLIGHT_OWNED_FOLDERS')
$macros.Add('  !insertmacro AD_REQUIRE_ORDINARY_FOLDER "$INSTDIR"')
foreach ($dir in $dirs) { $macros.Add(('  !insertmacro AD_REQUIRE_ORDINARY_FOLDER "$INSTDIR\{0}"' -f $dir)) }
$macros.Add('!macroend')
$macros.Add('!macro AD_REMOVE_PACKAGED_FILES')
foreach ($file in $files) { $macros.Add(('  Delete "$INSTDIR\{0}"' -f $file)) }
$dirs.Reverse()
foreach ($dir in $dirs) { $macros.Add(('  RMDir "$INSTDIR\{0}"' -f $dir)) }
$macros.Add('  Delete "$INSTDIR\Uninstall.exe"')
$macros.Add('  RMDir "$INSTDIR"')
$macros.Add('!macroend')
[IO.File]::WriteAllLines([IO.Path]::GetFullPath($Output), $macros, [Text.Encoding]::ASCII)


param(
  [Parameter(Mandatory)][ValidatePattern('^v[0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9}(-[A-Za-z0-9][A-Za-z0-9.-]{0,62})?$')][string]$ReleaseTag,
  [Parameter(Mandatory)][string]$Installer,
  [Parameter(Mandatory)][string]$PublicKey,
  [ValidateSet('x64','arm64')][string]$Architecture = 'x64',
  # Omit to verify existing artifacts. The private key belongs on the offline
  # signing machine, never in this repo, the artifact directory, or CI.
  [string]$PrivateKey
)
$ErrorActionPreference = 'Stop'
$installerFile = Get-Item -LiteralPath $Installer
$version = [Version]::Parse($ReleaseTag.Substring(1).Split('-')[0]).ToString(3)
$expectedName = "ArenaDesktop-Setup-v$version-$Architecture.exe"
if ($installerFile.PSIsContainer -or $installerFile.Name -cne $expectedName -or
    $installerFile.Length -le 0 -or $installerFile.Length -gt 512MB) {
  throw "Expected the exact release asset $expectedName (max 512 MiB)."
}
$dir = $installerFile.DirectoryName
$manifestPath = Join-Path $dir 'ARENA-UPDATE-v1.txt'
$sigPath = Join-Path $dir 'ARENA-UPDATE-v1.sig'
$hash = (Get-FileHash -LiteralPath $installerFile.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$expectedManifest = [Text.Encoding]::ASCII.GetBytes("ArenaDesktop installer authorization v1;$ReleaseTag;$expectedName;$hash;".Replace(';', [char]10))
$format = [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation
$sha = [Security.Cryptography.HashAlgorithmName]::SHA256
$verifier = [Security.Cryptography.ECDsa]::Create()
try {
  $pem = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $PublicKey).Path).Trim()
  if ($pem -cnotmatch '\A-----BEGIN PUBLIC KEY-----\r?\n[A-Za-z0-9+/=\r\n]+-----END PUBLIC KEY-----\z') {
    throw 'The trust pin must be exactly one PEM SubjectPublicKeyInfo public key.'
  }
  $verifier.ImportFromPem($pem)
  if ($verifier.ExportParameters($false).Curve.Oid.Value -ne '1.2.840.10045.3.1.7') {
    throw 'Expected the pinned NIST P-256 public key.'
  }
  if ($PrivateKey) {
    if ((Test-Path -LiteralPath $manifestPath) -or (Test-Path -LiteralPath $sigPath)) {
      throw 'Refusing to overwrite an existing authorization or signature.'
    }
    $signer = [Security.Cryptography.ECDsa]::Create()
    try {
      $signer.ImportFromPem([IO.File]::ReadAllText((Resolve-Path -LiteralPath $PrivateKey).Path))
      if ([Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo()) -cne
          [Convert]::ToBase64String($verifier.ExportSubjectPublicKeyInfo())) {
        throw 'Signing key does not match the independently pinned public key.'
      }
      $signature = $signer.SignData($expectedManifest,$sha,$format)
      if (!$verifier.VerifyData($expectedManifest,$signature,$sha,$format)) {
        throw 'Generated signature did not verify.'
      }
      foreach ($entry in @(@{path=$manifestPath; bytes=$expectedManifest},@{path=$sigPath; bytes=$signature})) {
        $stream = [IO.File]::Open($entry.path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try { $stream.Write($entry.bytes,0,$entry.bytes.Length) } finally { $stream.Dispose() }
      }
    } finally { $signer.Dispose() }
  }
  if ((Get-Item -LiteralPath $manifestPath).Length -ne $expectedManifest.Length -or
      (Get-Item -LiteralPath $sigPath).Length -ne 64) {
    throw 'Authorization files are missing or have unexpected sizes.'
  }
  $manifest = [IO.File]::ReadAllBytes($manifestPath)
  $signature = [IO.File]::ReadAllBytes($sigPath)
  if ([Convert]::ToBase64String($manifest) -cne [Convert]::ToBase64String($expectedManifest) -or
      !$verifier.VerifyData($manifest,$signature,$sha,$format)) {
    throw 'Authorization does not verify for this exact tag, installer, and pinned public key.'
  }
  Write-Output "Verified maintainer authorization for $ReleaseTag $expectedName."
} finally { $verifier.Dispose() }


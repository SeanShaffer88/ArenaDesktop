# Maintainer-signed in-app updates

Release checksums detect corruption, but whoever controls a release can replace
both its installer and checksums. In-app Setup requires ECDSA P-256 authorization
verified with an independently pinned maintainer public key. This is separate
from Windows Authenticode and does not change SmartScreen.

## Enroll the trust anchor

- Provision the dedicated signing key offline with the maintainer. Keep the
  private key and backup out of the repository, GitHub Actions, artifact store,
  and the release uploader's trust domain.
- Independently authenticate the public key with the maintainer. Put only its
  PEM SubjectPublicKeyInfo (`PUBLIC KEY`) in
  `src/ArenaDesktop/UpdateMaintainerPublicKey.pem` before building. The client
  embeds that file; a release, setting, or file beside the EXE cannot supply it.
- The current source does not enroll a production key. Until enrollment, new
  builds use the browser/manual route only. Users of older clients must receive
  the first pinned build through a separately authenticated manual channel.
  For key loss or compromise, stop using the old key and ship a separately
  authenticated client with a new pin. Signed metadata cannot rotate the pin.

## Verify final draft assets

1. Build the tagged commit and download the draft assets. Check Setup against the
   reviewed build. If applying Authenticode, do it before the authorization below.
2. On the offline signing machine, use PowerShell 7 and a reviewed checkout:
   `./scripts/Protect-UpdateAuthorization.ps1 -ReleaseTag v1.2.3 -Installer C:/Draft/ArenaDesktop-Setup-v1.2.3-x64.exe -PublicKey ./src/ArenaDesktop/UpdateMaintainerPublicKey.pem -PrivateKey <maintainer-private-key-path>`.
3. Upload only `ARENA-UPDATE-v1.txt` and `ARENA-UPDATE-v1.sig` alongside the
   unchanged draft Setup. Re-download all three to an empty folder. Run the
   same command **without** `-PrivateKey` against the redownloaded Setup and the
   reviewed source pin. Keep the ordinary checksums for manual and portable
   downloads. Do not replace Setup after authorization.
4. If no key is provisioned, mark the release manual-only rather than using
   synthetic keys or accepting checksum-only in-app installation. Portable
   builds remain notify-only.

The manifest is ASCII with four LF-terminated lines: header
`ArenaDesktop installer authorization v1`, exact Git tag, exact Setup asset
name, and lowercase SHA-256. The detached file contains a 64-byte IEEE P1363
signature over those exact bytes (SHA-256). The current release workflow has
one installer architecture, x64.

## Download and launch

ArenaDesktop authenticates the signature, release tag and asset name before
downloading Setup, then compares its bytes to the authenticated hash. Install
is an explicit click. The file is checked again immediately before launch and
kept open against ordinary write or deletion through process handoff. A kept
rollback needs its own signed authorization. Old unsigned keeps are not
eligible for in-app rollback.

This does not establish Authenticode trust, protect against hostile same-user
processes, or prevent an account from hiding new releases. No key fetched from
the release can replace the independently pinned trust anchor.


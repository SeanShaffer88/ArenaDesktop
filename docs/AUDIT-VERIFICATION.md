# ArenaDesktop audit verification

## Scope

This pass hardens the app’s trust boundaries without enrolling a production
update-signing key or changing an existing release. See [signed update
rollout](SIGNED-UPDATES.md) for enrollment and final-asset verification.

| Area | What was checked | Not established |
| --- | --- | --- |
| Shared-folder bridge | Exact HTTPS origin, explicit default port, bounded native requests, single string wrapper, and existing containment and audit tests. The native host additionally checks the current top-level origin before sending a reply. | Scripts on Arena's permitted origin are not isolated from one another; sharing is not a secret filter. |
| Browser | Navigation policy tests rule out HTTP pop-ups. Main-window WebView2 always cancels certificate failures and cannot add exceptions. | A live certificate-error session or Arena sign-in was not used as a test fixture. |
| Streamed rendering | Tests cover escaped content, invalid widget shapes, the empty iframe sandbox, and that the content policy fingerprint matches the emitted static script. No rendering message is routed to the local process runner. | Unit tests do not prove enforcement by a running WebView2 on custom streamed content. |
| Update and rollback | Both paths require maintainer-signed authorization and recheck the selected file before process handoff. Tests used synthetic signing keys; a native shell handoff used only an inert test image. | No production key, real signed update UI run, or vendor installer launch was used. No Authenticode or SmartScreen claim is made. |

## Combined draft checks

The Windows Release solution built with zero warnings and all 1,532 Core
tests passed. The self-contained x64 build from code revision `9fd86bc`
passed the native `--smoke-test` in an offline Windows 11 VM (build 26200):
the main window and Battle Lab constructed and WebView2 initialized. The
guest independently checked the staged ZIP fingerprint
`bf2d3209db77434f0f2531895c31dc9ae57cce021352ebe31d559377bc3f29d7`
before launching it. This is a startup smoke test, not an online sign-in or
a signed production update.

## Existing release

The published [v0.28.0](https://github.com/SeanShaffer88/ArenaDesktop/releases/tag/v0.28.0)
tag resolves to source commit `1fd5b41bf38e71eb784992c1c1ec201424ca81f1`.
The successful [tagged release workflow](https://github.com/SeanShaffer88/ArenaDesktop/actions/runs/48345082547)
records that source revision. All three published files were downloaded and
matched their GitHub asset digests; the two installer digests also matched
the published checksums file. That is tagged-workflow and release-readback
evidence, not an independent bit-for-bit rebuild or a maintainer signature
for that historical release.

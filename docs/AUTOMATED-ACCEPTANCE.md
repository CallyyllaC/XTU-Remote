# Automated offline camera session

No internet, Codex connection, SDK, download or FFmpeg is needed for this runner.
Use the extracted local Windows package. Manually join camera Wi-Fi, close the
GUI/vendor controllers, and double-click **Run Camera Acceptance.cmd**. Read its
readiness message and press a key. Keep the camera powered, idle, aimed at an
ordinary non-private subject, with an SD card and adequate free space.

The Nomad `.cmd` launchers explicitly target `192.168.0.1`: the saved connection
diagnostic showed the camera SSID supplying host address `192.168.0.20/24` and
gateway `192.168.0.1`, while the original `192.168.1.1` target timed out before
TCP connection. This makes `192.168.0.1` the next address to verify, not a claim
of successful application acceptance. No Windows network configuration changed.
When invoking the PowerShell scripts directly for this camera, specify
`-Address 192.168.0.1`; their generic default remains `192.168.1.1`.

The runner inventories identity/status/modes/settings/options/media, requires
idle/SDOK and the observed firmware `20.8.6.1.20261119.G`, takes one Normal Photo,
then records five seconds in Normal Video. Each capture uses the existing CLI's
temporary-mode restoration. It downloads returned capture files and available
companions, checks local lengths/SHA256, and verifies final idle state and initial
mode. It never issues a separate recording stop, replays a capture trigger,
changes Wi-Fi, deletes camera files, or changes acquisition settings.
The CLI itself checks storage readiness and owns timed recording cleanup.

Private evidence (including device identifiers) is saved in a unique directory
under `acceptance-results`: command arguments/exits, stdout JSON, stderr,
executable/script hashes, originals, `RESULT.txt`, `ISSUES.md` and `ISSUES.json`.
The issue reports are updated after each stage and list passed, recovered,
warning, failed, blocked, observed and skipped checks, with commands and error evidence.
Nothing is uploaded.
Afterward reconnect normal Wi-Fi and tell Codex the run finished. Keep all files
in place; do not publish raw identity/logs. The saved original hashes verify local
copies; no independent camera-side checksum exists.

For read-only inventory, run in PowerShell from this directory:

```powershell
.\Run-CameraAcceptance.ps1 -Address 192.168.0.1 -ReadOnly
```

For one RAW/JPEG pair instead of the normal photo, intentionally choose:

```powershell
.\Run-CameraAcceptance.ps1 -Address 192.168.0.1 -Raw
```

`-Address 192.168.1.1` can explicitly select an IPv4 address. Firmware mismatch,
unknown state, CLI nonzero exit, capture warnings, missing originals, failed
restoration or hash mismatch is recorded without ending independent checks.
Unmet preconditions or uncertain acquisition prevent further capture triggers.
No automatic firmware override.
Do not run the GUI concurrently. Another runner is blocked by an OS mutex.

## If stopped or interrupted

Failed read-only commands retry once at the wrapper level (two attempts total;
the CLI may itself retry individual reads once). Actual download failures retry
with numbered names so completed files and partials are preserved. Optional
companion lookup I/O errors after a successful original are warnings with full
HTTP details; they do not retry or redownload that original. Actual original or
confirmed-companion transfer errors remain failures and can use the original-only
fallback. Retrying actual transfer failures may leave extra preserved copies.
No acquisition trigger is replayed. Each stage has a finite
CLI deadline; collection can take longer than the old stop-on-first-error run.

After an incomplete session, use the same launcher. It automatically collects
identity, status, modes, settings, resolution options, read-only reconciliation,
catalog and final state without another capture. It tries to retrieve confirmed
prior photo files and at most eight files absent from the saved pre-capture
catalog. A catalog delta is a candidate set, not proof of recording ownership,
duration or successful completion. Retrieval requires successful read-only
idle/stable-catalog reconciliation. No automatic setting/mode restoration or
recording stop occurs. The original incomplete session remains preserved.

For the owner's requested recovery of the previous temporary mode, use
**Restore Camera Mode.cmd**. It sends no capture triggers, confirms the firmware,
idle state and stable catalog, then sends at most one mode selection for the
initial mode recorded in the incomplete session and checks readback. Other
settings are untouched. `-ReadOnly` always forbids restoration even if
`-RestorePriorMode` is supplied. Once that explicit recovery verifies the firmware,
idle/stable catalog, retrieved original lengths/hashes and the saved prior mode,
it archives the original state and clears the old physical-acquisition review
flag. Companion errors remain separately reported and are never cleared by that
state transition. Failed hashes, missing originals or unresolved mode keep the
lock set. Recovery never sends a capture trigger, even if the lock was already
resolved.

The updated core handles gyro-sidecar HEAD500 with a bounded GET-header request
at the same known file URL. A valid GET200 supplies length metadata; GET404 is
independent absence evidence. If GET also fails, presence remains unknown. The
other existing filename-case alias is still checked independently. No camera
network settings or firmware are changed.

If the first identity request times out even while Windows is joined to camera
Wi-Fi, run **Check Camera Connection.cmd** while still connected to that Wi-Fi.
It saves local Wi-Fi/IP/route information and one bounded TCP/HTTP request to the
documented identity endpoint under `connection-results`. `SUMMARY.json` separates
TCP connection failure from a connection that received no/partial HTTP bytes;
the raw response is preserved. It makes no camera or network changes. Reconnect
normal Wi-Fi afterward for review. A timeout alone does not identify its cause.

Before its first trigger the runner writes `acceptance-state.json` with
`RequiresReview: true`. Successful completion of the fresh CLI sequence, or the
explicit verified recovery described above, clears it. A new session skips captures while that flag remains true (or the
state file is malformed) and continues independent evidence collection. The flag survives
Ctrl+C, a crash, and separate CLI processes. No trigger is automatically retried.

Check the camera display and saved acquisition outcome first. A lost reply does
not establish that a photo failed; cancellation cannot physically abort it.
Do not manually replay capture commands, stop an external recording, or force mode restoration.
Preserve the state/logs/originals and reconnect to chat for review. After the owner
has explicitly reconciled idle/stable media and resolved settings/recording
ownership, the owner may edit only `RequiresReview` to `false` in the state file
to permit a deliberately new session. Keep the old evidence. A successful
read-only run alone is not proof that a missing trigger never executed.

## What still needs a person

This is a CLI acceptance subset, not full hardware acceptance. The original
[bounded checklist](ACCEPTANCE.md) remains the completion gate. GUI layout/title,
real preview scene changes/staleness, preview/record coexistence, playable native
originals, reversible setting/dependency checks, timed-mode interval selection,
transfer cancellation, Wi-Fi interruption/recovery and GUI shutdown/ownership
observations remain pending. The script deliberately avoids manufacturing
additional captures or network interruptions for these checks. No public release
is authorised.

## Offline verification of the runner

`Test-CameraAcceptance.ps1` substitutes synthetic CLI results and creates only
local synthetic evidence. It checks read-only/busy guards, single-shot failure,
stop of further captures on warnings, persistent review blocking, bounded read
retries, continued checks after failures, aggregate reports, prior catalog delta,
mode-restoration failure reporting, companion failure/original-only fallback,
and bounded photo/video/download success. These tests do not contact a camera or
establish hardware acceptance.

`Test-CliAcceptanceIntegration.ps1` runs the actual packaged CLI against a
loopback-only synthetic HTTP server and verifies the JSON contract, stderr
logging, original and hidden-DNG transfer, bytes and local SHA256. It also checks
that a companion HTTP 500 is retried, stays on the issue list and permits an
original-only fallback. Both checks
passed with Windows PowerShell 5.1; the orchestration check also passed with
PowerShell 7. No source archive is present in this extracted binary workspace,
so the original application's source build/test suite was not rerun here.

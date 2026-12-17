# Bounded real-camera acceptance — pending

Automated tests use synthetic responses, actual loopbackTCP, a synthetic preview-helper process and the native Windows UI. They are **not camera hardware acceptance**. Historical wire-behaviour verification is separate from this new application's acceptance. No new camera capture is performed by build/test scripts.

Run a short session on Windows x64 when the camera is available, externally powered and aimed at an ordinary non-private static subject. Use an SD card with space; preserve originals/companions. Close other camera controllers. No firmware update, format, reset, deletion or host/camera network reconfiguration is part of acceptance.

Record model/firmware, app/FFmpeg versions and initial active mode/settings. Direct GUI/CLI selections persist; the temporary-mode commands must restore their prior active mode. Restore intentional test-setting changes explicitly at the end and verify actual values.

- [ ] Join cameraWi-Fi manually; connectGUI at the explicit address. Identity/firmware, battery/charging, storage and actual idle state are correct. No phone/vendor app is running.
- [ ] Start preview with operator-suppliedFFmpeg. Confirm a physical scene change is reflected, Stop releases decoder and Start recovers. Native SD quality is not inferred from preview.
- [ ] Read options, change one reversible setting and inspect readback/dependent changes. Check anHDR/resolution dependency and50MP→ShutterAuto if convenient; do not force unavailable choices. Restore test settings.
- [ ] Take one normal photograph; confirm stable new filename/positive size and actual SD original. Make oneRAW request if needed to confirm hiddenDNG discovery; keepJPEG andDNG separately, with no matched-exposure assumption.
- [ ] Run a roughly5–10second ordinary video inGUI; confirm start20/stop21, newMP4 and playable original. Note whether preview needed interruption. Do not stop an external recording except by explicit user action.
- [ ] Run CLI `status --json`, `options Resolution`, and one temporary-mode `photo` or short `record timed`; verify returned files/state and prior mode restoration.
- [ ] Exercise native Timelapse Photo/Video or Night only as required to accept the exposed mapping, using the currently selected interval and enough time for at least one output. Record actual accepted shutter/interval and output; Night uses its separate trigger branch. Avoid an exhaustive settings sweep.
- [ ] Determine preview coexistence with one bounded manual Start Preview trial during a short owned recording. If it fails/stalls, verify default explicit pause/resume handles it. Do not describe coexistence as supported until observed.
- [ ] Browse enough originals to cross a page boundary if already present; do not create dozens of unnecessary files. Download selected original/DNG/GCSV where present, verify lengths/local hashes and playable/readable originals. Preserve the complete SD tree if companion access is uncertain.
- [ ] During an idle read or preview, cause/recover one ordinary Wi-Fi interruption using normal operator controls. Confirm explicit disconnected/stalled status, no phantom live frozen image, reconnect and readback. Do not deliberately interrupt a destructive operation (none exists).
- [ ] Cancel a transfer and verify only an explicitly partial file remains. Retry deliberately; existing completed files remain untouched/numbered.
- [ ] CloseGUI with no acquisition; confirm decoder termination. For one short owned recording, verify graceful close attempts stop; separately verify connecting to a pre-existing recording does not silently stop it. Avoid repeating captures merely to test edge cases already covered synthetically.
- [ ] Independently verify final idle state and restored intentional test settings. Record unresolved deviations; a capture's success is separate from a restoration failure.

Stop after this bounded session. A failure is evidence for a focused fix, not permission for protocol expansion or another photographic benchmark. Public release remains owner-approved only.

# Command reference

Run `XtuRemote.Cli.exe help` offline for syntax/examples. There is no GUI launch, environment label, benchmark/profile system or scripting language in the CLI.

Global options may appear before/after a command:

| Option | Default | Meaning |
|---|---|---|
| `--address` | `192.168.1.1` | explicit cameraIPv4; no discovery/network changes |
| `--timeout` | `10` | per read/mutation acknowledgement seconds,1–120 |
| `--capture-timeout` | `180` | complete acquisition/file waiting seconds,1–3600 |
| `--download-timeout` | `600` | total transfer seconds,1–86400; individual network-idle limit also applies |
| `--json` | absent | compact JSON; default structured output is indented JSON |
| `--port` | `80` | HTTP port, principally useful for local testing; RTSP remains554 |

Successful structured results go to stdout; diagnostics/progress/errors go to stderr. `--json` makes diagnostics/error lines JSON as well. `preview url` prints a raw URL unless `--json` is present. Unknown commands, bad counts/values and invalid combinations fail rather than silently substitute.

For `media download`, the requested original is saved before companion lookup.
An optional companion lookup I/O error is a warning after that original succeeds:
exit0, completed transfer results on stdout, and a structured `warning` record
on stderr with `stage: companions` and the original camera path. Presence remains
unknown; it is not reported as missing. Failure to transfer an original or an
already confirmed companion still returns exit6. Completed transfer results are
retained on stdout when a confirmed companion transfer fails. Cancellation is
still exit130. Successful original transfer does not prove companion availability.

| Command | Behaviour |
|---|---|
| `identity` | reported name/firmware/device fields |
| `status` | actual native mode/state, battery/AC/charging, storage |
| `reconcile` | explicit idle and stable catalog check; clears uncertainty only in this client instance |
| `modes` | all reported native modes and verified-operation flags |
| `settings [--mode MODE]` | fresh primary menu; inactive snapshots may be stale |
| `options NAME [--mode MODE]` | fresh current value and advertised choices |
| `mode MODE` | persistent verified native selection; requires idle |
| `set NAME VALUE` | persistent active-mode setting, full readback and automatic changes; mismatch exit4 |
| `photo [--mode MODE]` | single still; optional mode is temporary and restored after safe completion |
| `record start [--mode MODE]` | start and deliberately leave running; optional selected mode persists |
| `record stop` | explicit stop, including a recording started elsewhere; confirm idle and associate files only when locally owned |
| `record timed SECONDS [--mode MODE]` | start/wait/stop/verify; optional mode temporary |
| `timelapse photo SECONDS` | native Timelapse Photo under a temporary mode selection |
| `timelapse video SECONDS` | native Timelapse Video under a temporary mode selection |
| `night SECONDS` | Night Scene using the verified photo/phototimelapse command, not ordinary record |
| `media list [--companions]` | complete paginated catalog; optional slower hidden companion HEAD probes |
| `media download SD_PATH DIRECTORY [--rename] [--no-companions]` | native bytes plus available DNG/GCSV by default; fail on collisions unless numbered naming requested |
| `preview url` | verified monitoring endpoint; no process/network access |

Modes/names/values with spaces require shell quoting. Readback can show firmware aliases; e.g. selecting `4K25 SuperView` may read `4K25S`. Exact recorded/requested values are retained. AbsentHDR is not automatically assumedOFF or silently bootstrapped. Select an offered compatible resolution, query fresh options and then requestHDR.

Ctrl+C stops waiting/transfers. A photo may still complete physically. A new CLI process cannot remember a prior process's ownership or unknown outcome; inspect/reconcile before intentionally starting another capture. No acquisition trigger is automatically retried. Timed recordings attempt owned-stop cleanup with a separate25-second limit and mode restoration with a20-second limit; process termination/power loss cannot guarantee cleanup. `record start` intentionally exits without stopping—the operator must later issue an explicit stop or use camera controls.

Exit codes:0 success;2 usage;3 communication/protocol;4 state/unsupported/readback rejection;5 uncertain acquisition/restoration;6 download failure;130 caller cancellation. A successful capture can contain warnings (for example a missing hiddenDNG); inspect the returned outcome/files/warnings rather than assuming every companion exists. Neither a returned filename nor successful transfer measures photographic quality.

Once idle and stable primary originals are confirmed, an unavailable companion
HEAD becomes an explicit unknown-companion warning; confirmed capture completion
and safe temporary-mode restoration remain valid. This never converts HTTP500
to missing/404 or permits duplicate acquisition triggers.

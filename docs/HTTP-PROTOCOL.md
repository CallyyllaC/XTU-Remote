# Observed native interface and implementation notes

Read the XML/inline comments in `CameraClient.cs` and `HttpCameraTransport.cs` alongside this summary. These are observations of S7 Pro Max firmware `20.8.6.1.20261119.G`, not a manufacturer specification or a promise about other devices. Previous hardware verification establishes wire behaviour; this refactored application has partial bounded Nomad CLI acceptance; full GUI/live-preview acceptance remains pending (see NOMAD-RESULTS.md).

The camera was reached directly at IPv4 `192.168.1.1`, TCP80. CGI paths are `/cgi-bin/hi3510/NAME.cgi`. Parameters are URI-encoded. The observed server uses connection-close HTTP/1.0 and UTF-8 text. Strict HTTP-client interoperability issues motivated a bounded socket transport; malformed lengths/status, incomplete bodies, overlong headers and unexpected transfer encoding are still rejected.

| Endpoint | Parameters | Observed response / purpose |
|---|---|---|
| `getdeviceattr` | none | `var name`, `softversion`, model/hardware/device strings |
| `getcurworkmode` | none | `var workmode="Normal Video";` actual native mode |
| `getallworkmode` | none | `photo` and `video` comma-separated reported modes |
| `getcurallinfo` | none | `mode`, `state`, `pasttime`, `event`;21 idle,20 recording observed |
| `getbatterycapacity` | none | `capacity`, `charge`, `ac`; coarse reports, not endurance measurements |
| `getsdstate` | none | `sdstate="SDOK"`, `total`, `used` in cameraMB strings |
| `getprimarymenuitem` | `-workmode` | parallel `item` / `cur` lists for that mode |
| `getsecondmenuitem` | `-workmode`, `-name` | `item` choices and actual `value` |
| `setcurworkmode` | `-workmode` | literal `Success`; must verify actual mode |
| `setcurparameter` | `-workmode`, `-name`, `-value` | `Success` does not prove acceptance; read full menu |
| `photo` | `-type=photo` | single Normal/RAW/Long Exposure trigger in selected mode |
| `record` | `-cmd=start` / `stop` | Normal Video / Timelapse Video |
| `photo` | `-type=phototimelapse`, `-cmd=start` / `stop` | Timelapse Photo **and Night Scene**; Night produces video |
| `getfilecount` | none | `count`: logical catalog count, omitting some companions |
| `getfilelistinfoios` | `-start`, `-end` | JSON array of path/size/time/create; inclusive pages starting1 |
| `/sd/DCIM/.../FILE` | HTTP HEAD / GET | confirmed original length / original media bytes |

Mutating photo/record queries retain the physically used `?&` query prefix. `SvrFuncResult="-2222"` was observed for unavailable settings. Unknown/malformed responses are not treated as success. Read-only calls may retry once; mutations/triggers never do.

## Dynamic settings and dependencies

- Query options in the actual active mode. Inactive-mode snapshots can be inconsistent with options until selected; do not merge modes into a global property dictionary.
- HDR changes offered Resolution labels (for example `4K25` versus `4K25 HDR`).720p,1080p50 and native SuperView can remove HDR controls. Absence is not a proven processing state. The prototype does not silently bootstrap through another resolution: explicitly choose a compatible offered Resolution first.
- SuperView is native acquisition, not an ordinaryFOV alias. Known `4K25S`/`1080P25S` readbacks correspond to advertised SuperView labels; no arbitrary prefix matching is used.
-50MP Normal/Timelapse Photo restricts Shutter toAuto. Resolution changes can reset another setting; whole-menu readback reports those changes.
- Timelapse Photo advertised long shutter choices returnedSuccess but reverted toAuto in tested configurations, even at long intervals. The actual readback is authoritative.
- RAW/JPEG share an acquisition trigger but can differ in exposure and geometry. Bright Auto tags agreed in examples; tested requested30s/low-light DNGs did not match their JPEGs. A controlled light-window test showed the DNG did not integrate the middle illumination its JPEG recorded. Exact physical sampling/construction is unresolved. This utility neither develops nor substitutes the files.

## Acquisition completion, ownership and restoration

The client checks idle/storage, snapshots the catalog, sends a trigger once, then waits for idle and two stable positive-size new-file signatures. Exposure+processing+SD flush may outlast the shutter label. A missing reply does not justify a duplicate capture. Cancellation cannot abort physical photography; unknown completion latches mutations in the current process until explicit read-only reconciliation. Reconciliation establishes current idle/stable catalog, not a negative proof about the earlier trigger.

Only a start attempted from confirmed idle establishes local recording ownership, armed before the request. GUI shutdown and timed-CLI cancellation attempt bounded stop cleanup for that owned recording. A pre-existing recording is not adopted/stopped automatically. An explicit GUI stop requires confirmation when unowned; the CLI `record stop` is itself explicit intent. Other controllers can invalidate local assumptions; close them while using this prototype.

Direct mode/setting changes persist. `photo --mode` and timed acquisition can temporarily select a mode; they restore only that initial mode after safe completion, not all camera settings. Uncertain acquisition or failed cleanup can defer restoration and is reported. There is no destructive recovery, reboot, factory reset or network reconfiguration.

After idle and stable primary originals are confirmed, a companion HEAD failure is
reported separately in acquisition warnings. It does not turn confirmed physical
completion into an uncertain trigger or block the temporary mode's safe
restoration. Nomad exposed HTTP500 during video companion checks; the focused
handling fix is regression-tested offline; the later Nomad recovery confirmed original retrieval and prior-mode restoration without another capture. The actual sidecar remained inaccessible (see NOMAD-RESULTS.md).
Explicit companion queries remain strict: HTTP500 is unknown, never absence.

## Catalog and original retrieval

Inclusive pagination was physically checked with41 entries:1–20,21–40,41–41. Full inventory compares count before/after and rejects duplicate/missing paths. Completion reads use the observed newest-first ordering to stop at an older known entry. Count is capped at100000 logical entries to bound memory.

RAWP JPEG catalog entries can have hidden same-stem `.DNG` files. Video gyro files can use `.gcsv`/`.GCSV`; case aliases are not duplicated. HEAD404 is absence at that URL; server errors/timeouts are unknown, not absence. Companion lengths must stabilise. Preserve the entire SD directory when a required companion cannot be confirmed. No LRV/thumbnail replaces a native original.

For gyro sidecars only, HTTP500 from HEAD permits one GET-header request at the
same known SD URL within the original finite deadline. GET200 with a positive
Content-Length supplies metadata; GET404 independently establishes absence at
that URL. GET failure or invalid length remains unknown. Both existing filename
cases are checked independently after an error; one stable case alias confirms
the gyro sidecar. Metadata still has to match on two probes, and actual download
still validates GET length and transferred bytes. The fallback introduces no new
endpoint, CGI operation, redirect or mutation. It is offline-regression tested;
Nomad camera checks returned500 for GET too, so successful sidecar recovery on this camera was not established.

Downloads check original HEAD, GET Content-Length and actual copied bytes; use unique partial files and non-overwriting installation. SHA256 is local—the camera provides no independent digest. Existing local files remain untouched; collisions fail or use explicit numbered names. Cancelled/failed partials are visibly named and never promoted as completed originals.

CLI/GUI downloads save selected originals before optional companion lookup.
Optional lookup I/O failures are explicit warnings after the original succeeds;
they do not claim the companion is absent or verified. CLI emits completed
transfer results on stdout, a structured warning on stderr, and exit0. An actual
original or confirmed-companion transfer failure still returns exit6; caller
cancellation remains130. GUI logs lookup warnings and continues independent
selected files, while reporting collected actual transfer failures as errors.

## Preview

Verified stream: `rtsp://192.168.1.1:554/livestream/12`, H.2641280×720 around25Hz in the prior evidence. It is a monitoring pipeline, not the native SD output. FFmpeg handles RTSP/video decoding; the GUI consumes bounded BMP display frames and keeps only the latest. Three seconds without a decoded frame removes liveness and clears the image. Eight-second frame waits and three bounded connection attempts prevent endless apparently-live frozen output. This detects delivery stalls, not a sensor freeze that continues to send identical frames.

The GUI conservatively pauses preview for native settings/mode/acquisition operations and leaves it paused during owned recording. It resumes after safe completion. Manual Start Preview can trial coexistence, explicitly unverified until the hardware checklist is completed. Preview pause/stop only releases the owned decoder process; it does not send a camera recording-stop command.

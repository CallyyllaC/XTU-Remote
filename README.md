# XTU Remote

An unofficial, as-is Windows research prototype accompanying the Awoo XTU investigation: native camera controls, an RTSP preview and a small CLI. It is not affiliated with or endorsed by XTU. There is no promised support, maintenance programme or compatibility update service.

The independently written source is the primary deliverable. It uses MIT licensing; third-party components retain their own licences. This repository publishes the independently written source; research articles, original media and binary releases are separate deliverables.

## What works in the implementation

- Direct IPv4 HTTP control without a phone, manufacturer app, proprietary SDK, cloud service or another Awoo application.
- Identity/firmware, battery/charging, storage and actual acquisition-state reporting.
- Fresh per-mode menus/options; setting readback and automatic dependent-setting changes.
- Single Normal/RAW/Long Exposure photographs; ordinary video, Timelapse Photo/Video and the verified Night Scene command branch.
- Paginated original-file lists, hidden DNG/gyro companion probes, original-byte downloads, cancellation, collision refusal/numbered copies and local SHA256.
- A single Windows Forms window with native controls, a live preview area and diagnostic log.
- CLI commands sharing exactly the same camera client.

**Verification boundary:** the HTTP behaviours were physically observed on XTU S7 Pro Max firmware `20.8.6.1.20261119.G`. This refactored application has automated synthetic/loopback tests and a native Windows UI exercise. A bounded Nomad CLI session confirmed identity/settings/catalog reads, a normal photograph, native video retrieval and prior-mode recovery; see docs/NOMAD-RESULTS.md. Full GUI/live-preview and interruption acceptance remain pending. Do not equate simulated tests with hardware acceptance. Other models/firmware are unverified.

See [the current automated test results](docs/TEST-RESULTS.md). Synthetic/loopback tests and optional offline recorded-preview decoding remain distinct from real-camera acceptance.

## Run

This repository contains source. Build the GUI/CLI using the commands below before following the executable examples; no portable download is included.

1. Join the camera's Wi-Fi using Windows. The application does not change network settings. Native Wi-Fi must be active; USB PC Camera requires a different physical state and is not this application's interface.
2. Open `XtuRemote.exe`, enter the camera address (default `192.168.1.1`) and select **Connect**. The bounded Nomad session used `192.168.0.1`; use the actual camera address supplied by your connection. Close other camera controllers to avoid external state changes.
3. Preview needs an operator-supplied `ffmpeg.exe`. The application finds it beside the executable or on PATH; otherwise use **Browse**. FFmpeg is **not** included in the proposed binary package. See [dependencies](THIRD-PARTY-NOTICES.md).
4. Choose a verified native mode and select **Select mode**. Select a setting, retrieve its current choices, then **Apply value**. The log distinguishes requested/accepted values and automatic changes. Direct changes persist.
5. Use **Take photograph** in a photographic mode, or **Start/Stop native acquisition** in video/time-lapse/Night mode. Long exposures include processing/file-write time. Preview pauses around native operations by default and resumes after safe completion. A manual preview start during recording is an explicitly unverified coexistence trial.
6. On **Original media**, refresh the catalog, select files and find companions/download. Downloads include available DNG/gyro companions; numbered filenames preserve collisions. A partial transfer is never presented as a completed original.

Cancellation stops waiting/transfers; it cannot physically abort a photograph. A sent operation with unknown outcome is never automatically repeated. Use **Reconcile uncertain state** before another mutation. Reconciliation confirms current idle/stable catalog, not whether an earlier missing trigger never executed. Check the SD card if the outcome remains unclear.

## CLI examples

Optional offline acceptance/recovery launchers are in `tools/acceptance`. A
portable build copies these beside the executables. See
[automated acceptance](docs/AUTOMATED-ACCEPTANCE.md) for finite read retries,
warning/error reporting, verified recovery and the remaining hardware gates.

```powershell
.\XtuRemote.Cli.exe status --json
.\XtuRemote.Cli.exe modes
.\XtuRemote.Cli.exe options Resolution
.\XtuRemote.Cli.exe mode "Normal Photo"
.\XtuRemote.Cli.exe set Resolution "12MP HDR(4:3)"
.\XtuRemote.Cli.exe photo --mode "Raw Photo"
.\XtuRemote.Cli.exe record timed 10 --mode "Normal Video"
.\XtuRemote.Cli.exe timelapse photo 90
.\XtuRemote.Cli.exe night 10
.\XtuRemote.Cli.exe media list --companions --json
.\XtuRemote.Cli.exe media download sd/DCIM/100XTUDV/RAWP0001.JPG .\photos --rename
.\XtuRemote.Cli.exe preview url
```

Filenames in examples are illustrative. Use paths actually returned by your camera. [Full command reference](docs/CLI.md) covers timeouts, exits and cancellation.

## Build and test

Windows x64 and the .NET10 SDK are the intended development environment. There are no third-party NuGet package references. Runtime version10.0.12 is the prepared baseline; normal source builds need the matching installed/cached .NET targeting components. Optional self-contained publishing may retrieve official runtime packs if not cached.

```powershell
dotnet build src/XtuRemote.Desktop/XtuRemote.Desktop.csproj
dotnet build src/XtuRemote.Cli/XtuRemote.Cli.csproj
dotnet run --project tests/XtuRemote.Tests/XtuRemote.Tests.csproj
dotnet run --project src/XtuRemote.Desktop/XtuRemote.Desktop.csproj
```

The optional packaging script requires PowerShell7: `pwsh -NoProfile -File ./build.ps1` builds/tests and prepares a clean source ZIP; add `-Portable` for a self-contained Windows x64 review package. The optional decoder remains external. Test outputs are under ignored `artifacts/`; tests use synthetic camera responses, loopback HTTP and a synthetic preview-helper process. The native UI test deliberately disables real camera preview. No camera acquisition is triggered by the automated suite. To exercise the real FFmpeg display path without a camera, optionally append `-- --recorded-preview .\sample-preview.mkv` to the test command, using your own local recording and installed FFmpeg; no recording is bundled or required by the default suite.

## Source map

- `src/XtuRemote.Core/CameraClient.cs`: mode/settings/capture orchestration, actual endpoints and ownership/reconciliation rules.
- `src/XtuRemote.Core/HttpCameraTransport.cs`: bounded HTTP/1.0, media HEAD and streaming original downloads.
- `src/XtuRemote.Core/CgiReply.cs`: observed response grammar without JavaScript execution.
- `src/XtuRemote.Desktop/`: one window and external-process preview supervision.
- `src/XtuRemote.Cli/`: command parsing/output over the same core.
- `tests/`: independently authored synthetic fixtures and actual loopback/native-window checks.

Communication source contains XML/inline documentation explaining endpoint parameters, hardware observations, failure modes and verification limits. [Protocol notes](docs/HTTP-PROTOCOL.md), [known limitations/troubleshooting](docs/KNOWN-LIMITATIONS.md), [hardware checklist](docs/ACCEPTANCE.md) and [release review](docs/RELEASE-REVIEW.md) accompany it.

No image processing, benchmarking framework, deletion, formatting, factory reset, network configuration, installer, telemetry, accounts or automatic updates are included. Original JPEG/DNG exposure behaviour is not normalised or altered by this utility.

## Known cancellation issue

Cancellation during optional companion discovery after confirmed acquisition can still mark the operation uncertain and prevent a temporary mode from being restored. Inspect the actual camera state and use explicit reconciliation before another mutation. Do not automatically retrigger the acquisition. This affects the shared client used by GUI and CLI. The source is published as an as-is research prototype with this limitation; no updated portable binary is included.

# XTU Remote

A small Windows application I put together whilst investigating the XTU S7 Pro Max. I wanted to control the camera from my PC without having to use the phone app.

XTU Remote connects directly over Wi-Fi using HTTP. Both the Windows Forms GUI and CLI use the same camera communication code, with an optional RTSP preview in the GUI.

This is an unofficial research project, released as-is under the [MIT licence](LICENSE). It isn't affiliated with XTU and comes with no commitment to ongoing support, maintenance or firmware compatibility. This repository contains the source; research articles, original media and any binary releases are separate.

Originally, I wanted to see whether I could control this action camera using a Raspberry Pi Zero, which would open up quite a few interesting possibilities.

This led me to investigate its webcam functionality, which I found somewhat lacking. I've written a more detailed comparison on my website, with the evidence collected automatically using the CLI included in this project.

The GUI was originally something I put together for testing, but I never actually ended up using it. It should work, and if I find a reason to revisit it, I'll probably test it properly and fix anything I come across. No promises, though.

## What can it do?

- Read camera information, firmware, battery and charging status, storage and acquisition state.
- Change native camera modes and settings, including reading back any settings the camera changes automatically.
- Take Normal Photo, RAW and Long Exposure photographs.
- Control ordinary video, photo and video timelapses, and Night Scene recording.
- Browse the paginated media catalogue, find DNG and gyro companions, and download originals with local SHA-256 checksums.

No manufacturer app, proprietary camera SDK, internet connection or other application is required.

### Camera compatibility

I investigated the HTTP interface on my XTU S7 Pro Max running firmware `20.8.6.1.20261119.G`. Other models and firmware versions haven't been tested.

A real-camera test on my tablet pc (I have many PC's so this will be refernced as Nomad) confirmed reading camera information, settings and the catalogue, taking a normal photograph, downloading native video and restoring the previous mode.

See the [Nomad results](docs/NOMAD-RESULTS.md) and [automated test results](docs/TEST-RESULTS.md).

## Building

You'll need Windows x64 and the .NET 10 SDK. There are no third-party NuGet dependencies.
The original build used runtime version 10.0.12.

### Via Visual Studio:
Open the solution file, build and run as you normally would.

### Via cmd or ps:

From the repository root:

```powershell
dotnet build src/XtuRemote.Desktop/XtuRemote.Desktop.csproj
dotnet build src/XtuRemote.Cli/XtuRemote.Cli.csproj
```

To run the GUI directly:

```powershell
dotnet run --project src/XtuRemote.Desktop/XtuRemote.Desktop.csproj
```

The optional PowerShell 7 script builds, tests and creates a source ZIP:

```powershell
pwsh -NoProfile -File ./build.ps1
```

Add `-Portable` for a self-contained Windows x64 review package. This may retrieve missing official .NET runtime packs. No portable binary is currently available from the repository.

## Connecting to the camera

1. Enable Wi-Fi on the camera and join its network using Windows. USB PC Camera is a separate mode and isn't used by this application.
2. Open `XtuRemote.exe`, enter the camera's IP address and select **Connect**. The default is `192.168.1.1`, although my Nomad test used `192.168.0.1`. Use whichever address your camera actually exposes.
3. Close any other applications controlling the camera before making changes.

XTU Remote doesn't touch the computer's network connection.

### Live preview

For live preview, put `ffmpeg.exe` next to XTU Remote, make it available on PATH, or locate it using **Browse**. FFmpeg isn't bundled and isn't required for camera controls or downloads. See the [third-party notices](THIRD-PARTY-NOTICES.md).

### Changing settings and taking photographs

Select a native camera mode using **Select mode**. You can then choose a setting, retrieve its available values and select **Apply value**.

The camera sometimes accepts a setting only to change it back, or changes another setting as a consequence. XTU Remote reads the values back and logs these changes. Direct setting changes persist.

Use **Take photograph** for stills, or **Start/Stop native acquisition** for video, timelapses and Night Scene. Allow time for processing and saving long exposures.

Preview pauses around native operations by default and resumes after safe completion. Manually starting it during recording hasn't been verified on the camera.

### Retrieving photographs and video

In **Original media**, refresh the catalogue, select files and check for RAW or gyro companions before downloading. Files are copied without processing. Existing files aren't overwritten, downloads either refuse the collision or use numbered filenames. Incomplete transfers aren't treated as finished files.

### If the camera stops responding

Cancelling stops the application waiting or transferring data; it doesn't abort an exposure on the camera. If a shutter response is lost, the application won't automatically send another shutter command. The photograph may already have been taken.

Use **Reconcile uncertain state** before making further changes. It checks that the camera is idle and the catalogue is stable, not whether the original command succeeded. If you're unsure, check the SD card.

**Known issue:** cancelling an optional companion-file lookup after a confirmed acquisition can still leave the GUI or CLI reporting an uncertain state and prevent temporary mode restoration. Check the camera and reconcile before issuing another command.

## CLI

A few examples using the built CLI:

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

The media path above is an example, use the path returned by your own camera.

See the [CLI reference](docs/CLI.md) for commands, timeouts, exit codes and cancellation. Optional test and recovery launchers live in `tools/acceptance` and are included in portable builds; the [acceptance notes](docs/AUTOMATED-ACCEPTANCE.md) explain retries, recovery and outstanding camera tests.

## Testing

```powershell
dotnet run --project tests/XtuRemote.Tests/XtuRemote.Tests.csproj
```

Tests use simulated camera responses, local HTTP connections and a simulated preview process. The Windows UI test disables real preview. No camera acquisition is triggered; output goes to `artifacts/`.

With FFmpeg and your own local recording, you can also test decoding and display without a camera:

```powershell
dotnet run --project tests/XtuRemote.Tests/XtuRemote.Tests.csproj -- --recorded-preview .\sample-preview.mkv
```

No recording is bundled or needed for the default tests.

## Source code

The core client can be used as a reference if you're interested in talking to the camera yourself.

| Location | Purpose |
| --- | --- |
| `src/XtuRemote.Core/CameraClient.cs` | Native modes, settings, acquisition and camera state recovery |
| `src/XtuRemote.Core/HttpCameraTransport.cs` | HTTP/1.0 communication, file probing and streaming downloads |
| `src/XtuRemote.Core/CgiReply.cs` | Parsing observed camera responses without executing JavaScript |
| `src/XtuRemote.Desktop/` | Windows Forms interface and FFmpeg preview process |
| `src/XtuRemote.Cli/` | Command-line interface |
| `tests/` | Simulated camera responses, local HTTP and Windows UI tests |

The communication code also documents the endpoints, parameters and observed camera behaviour.

- [HTTP protocol notes](docs/HTTP-PROTOCOL.md)
- [Known limitations and troubleshooting](docs/KNOWN-LIMITATIONS.md)
- [Hardware testing checklist](docs/ACCEPTANCE.md)
- [Release review](docs/RELEASE-REVIEW.md)

The application doesn't process or normalise JPEG/DNG files, benchmark the camera, delete media, format storage, reset the camera or configure networks.

# Dependencies and redistribution boundary

The independently written XTU Remote source is [MIT licensed](LICENSE). No proprietary camera library, native camera SDK or other Awoo application is required.

## .NET / Windows Forms

Builds use the Microsoft .NET10 SDK and Windows Forms framework. The source projects have no third-party NuGet PackageReference dependencies. A self-contained binary includes Microsoft runtime components, which retain their licences/notices; the packaging script copies the installed runtime-pack licence and third-party notice files into `notices/` and retains any published notices.

Primary licence sources: [.NET runtime licence](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT), [.NET runtime third-party notices](https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT), [Windows Forms licence](https://github.com/dotnet/winforms/blob/main/LICENSE.TXT), [WindowsDesktop runtime](https://github.com/dotnet/windowsdesktop).

## External FFmpeg

Preview launches a separately installed/operator-selected FFmpeg executable through standard input/output process boundaries. No FFmpeg code or binary is included in the source ZIP or proposed portable ZIP. Camera controls and CLI do not require it; GUI preview does.

FFmpeg's licence depends on the components enabled in a particular build. A downloaded executable must not be assumed to be wholly LGPL or re-licensed under this project's MIT licence. If a future package bundles FFmpeg, its exact build, corresponding source, licences/notices and redistribution obligations need a separate release review. Binary packaging must not delay delivery of this source implementation.

Use [FFmpeg's official download guidance](https://ffmpeg.org/download.html) and [licence/legal page](https://ffmpeg.org/legal.html) to choose an appropriate build. [RTSP protocol documentation](https://ffmpeg.org/ffmpeg-protocols.html#rtsp) describes the TCP transport/socket-timeout options used by preview. No automatic decoder download/install or network service is present.

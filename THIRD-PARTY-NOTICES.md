# Third-party notices

XTU Remote's own source code is released under the [MIT licence](LICENSE). It does not use a proprietary camera SDK, third-party camera library or another Awoo application.

## .NET and Windows Forms

XTU Remote is built using the Microsoft .NET 10 SDK and Windows Forms. There are no third-party NuGet package dependencies.

A self-contained build includes Microsoft runtime components, which remain subject to their respective licences and notices. The packaging script copies the licence and third-party notice files from the installed runtime packs into `notices/`, and retains any notices produced during publishing.

- [.NET runtime licence](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT)
- [.NET runtime third-party notices](https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT)
- [Windows Forms licence](https://github.com/dotnet/winforms/blob/main/LICENSE.TXT)
- [Windows Desktop runtime](https://github.com/dotnet/windowsdesktop)

## FFmpeg

The optional GUI preview runs a separately installed FFmpeg executable using standard process input/output. There is no automatic download or install.

The source and proposed portable ZIPs contain no FFmpeg code or executable. Camera controls and the CLI don't require it.

FFmpeg's licence depends on how it was built. Not every build is exclusively LGPL-licensed, and XTU Remote's MIT licence does not extend to FFmpeg. Any future bundled release requires a separate review of the exact build, corresponding source, licences, notices and redistribution requirements.

- [FFmpeg downloads](https://ffmpeg.org/download.html)
- [FFmpeg legal and licensing information](https://ffmpeg.org/legal.html)
- [FFmpeg RTSP protocol documentation](https://ffmpeg.org/ffmpeg-protocols.html#rtsp) (TCP transport and socket timeout options)

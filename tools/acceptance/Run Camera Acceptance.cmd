@echo off
setlocal
cd /d "%~dp0"
echo XTU Remote - bounded offline camera acceptance
echo.
echo Manually join the camera Wi-Fi first. Internet is not needed.
echo Camera address: 192.168.0.1, from this camera Wi-Fi's observed gateway.
echo Close the XTU Remote GUI and all other camera controllers.
echo Camera: powered, idle, SD card with free space, aimed at a non-private subject.
echo Fresh sessions take one photo and one five-second video. An incomplete prior run
echo switches to evidence collection WITHOUT another capture.
echo Failed reads retry once; independent checks continue and are collected in ISSUES.md.
echo Originals and partials are preserved. No setting writes or automatic network changes.
echo Results stay in acceptance-results beside this launcher.
echo Press Ctrl+C now to cancel, or any key when ready.
pause >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run-CameraAcceptance.ps1" -Address 192.168.0.1
set "result=%errorlevel%"
echo.
echo Finished with exit code %result%. Reconnect your normal Wi-Fi to return to chat.
echo Read ISSUES.md in the new results folder for passed, recovered, failed and skipped checks.
echo Keep the logs and originals for review. Visual and GUI acceptance remain pending.
pause
exit /b %result%

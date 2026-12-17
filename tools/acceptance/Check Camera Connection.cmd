@echo off
setlocal
cd /d "%~dp0"
echo Join the camera Wi-Fi manually and close other camera controllers first.
echo This diagnostic sends ONE read-only identity request. It does not capture anything.
echo Camera address: 192.168.0.1, from this camera Wi-Fi's observed gateway.
echo Press Ctrl+C to cancel, or any key when connected and ready.
pause >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Check-CameraConnection.ps1" -Address 192.168.0.1
echo.
echo Reconnect normal Wi-Fi afterward and tell Codex the diagnostic finished.
pause

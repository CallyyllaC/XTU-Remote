@echo off
setlocal
cd /d "%~dp0"
echo Join camera Wi-Fi and close other camera controllers first.
echo This run collects evidence WITHOUT repeating the incomplete capture session.
echo After confirmed idle/stable media, it restores ONLY the prior mode saved in that session.
echo Successful reconciliation, original hashes and mode readback resolve the old capture lock.
echo Sidecar HEAD failures try GET on the same file URL; unresolved errors stay on the issue list.
echo Other settings and SD files are preserved. No new capture will be attempted.
echo Press Ctrl+C to cancel, or any key when ready.
pause >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run-CameraAcceptance.ps1" -Address 192.168.0.1 -RestorePriorMode
echo Reconnect normal Wi-Fi afterward for review of ISSUES.md.
pause

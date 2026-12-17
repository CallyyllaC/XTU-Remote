# Read-only evidence for a failed identity request. Uses only the documented
# getdeviceattr endpoint; no discovery, camera writes, or network reconfiguration.
param(
    [string]$Address='192.168.1.1',
    [ValidateRange(1,65535)][int]$Port=80,
    [string]$OutputDirectory=(Join-Path $PSScriptRoot ('connection-results\'+(Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N').Substring(0,8)))
)
$ErrorActionPreference='Stop'
$ip=$null
if (-not [Net.IPAddress]::TryParse($Address,[ref]$ip) -or $ip.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork) { throw 'An explicit IPv4 address is required.' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$summary=[ordered]@{Address=$Address; Port=$Port; Utc=[DateTime]::UtcNow.ToString('o'); TcpConnected=$false; BytesRead=0; EndReason=''; Error=$null}
# These commands inspect local configuration only. Keep SSID/IP/device evidence private.
& ipconfig.exe 2>&1 | Out-File (Join-Path $OutputDirectory 'ipconfig.txt') -Encoding utf8
& route.exe print -4 2>&1 | Out-File (Join-Path $OutputDirectory 'route.txt') -Encoding utf8
& netsh.exe wlan show interfaces 2>&1 | Out-File (Join-Path $OutputDirectory 'wifi.txt') -Encoding utf8
$client=[Net.Sockets.TcpClient]::new()
$received=[IO.MemoryStream]::new()
try {
    Write-Host "Testing TCP $Address`:$Port and one read-only identity request..."
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $connect=$client.ConnectAsync($Address,$Port)
    if (-not $connect.Wait(5000)) { throw 'TCP connect deadline expired (5 seconds).' }
    $null=$connect.GetAwaiter().GetResult()
    $summary.TcpConnected=$true
    $summary.ConnectMilliseconds=$timer.ElapsedMilliseconds
    $stream=$client.GetStream()
    $stream.WriteTimeout=5000
    $request="GET /cgi-bin/hi3510/getdeviceattr.cgi HTTP/1.0`r`nHost: $Address`:$Port`r`nConnection: close`r`n`r`n"
    [IO.File]::WriteAllText((Join-Path $OutputDirectory 'request.txt'),$request)
    $bytes=[Text.Encoding]::ASCII.GetBytes($request)
    $stream.Write($bytes,0,$bytes.Length)
    $timer.Restart()
    $buffer=New-Object byte[] 4096
    while ($received.Length -lt 65536 -and $timer.ElapsedMilliseconds -lt 10000) {
        $stream.ReadTimeout=[Math]::Max(1,10000-[int]$timer.ElapsedMilliseconds)
        try { $count=$stream.Read($buffer,0,[Math]::Min($buffer.Length,65536-[int]$received.Length)) }
        catch [IO.IOException] { $summary.EndReason='Read failed or 10-second response deadline reached'; $summary.Error=$_.Exception.Message; break }
        if ($count -eq 0) { $summary.EndReason='Server closed connection'; break }
        $received.Write($buffer,0,$count)
    }
    if (-not $summary.EndReason) { $summary.EndReason='Response size/deadline limit reached' }
} catch { $summary.Error=$_.Exception.Message; $summary.EndReason='Connection/request failed' }
finally {
    $summary.BytesRead=$received.Length
    [IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'response.bin'),$received.ToArray())
    [IO.File]::WriteAllText((Join-Path $OutputDirectory 'response.txt'),[Text.Encoding]::UTF8.GetString($received.ToArray()))
    $summary | ConvertTo-Json | Set-Content (Join-Path $OutputDirectory 'SUMMARY.json') -Encoding utf8
    $received.Dispose(); $client.Dispose()
}
Write-Host "TCP connected: $($summary.TcpConnected); response bytes: $($summary.BytesRead)"
Write-Host "Private diagnostic files: $OutputDirectory"
Write-Host 'No photo, recording, setting change or network change was attempted.'

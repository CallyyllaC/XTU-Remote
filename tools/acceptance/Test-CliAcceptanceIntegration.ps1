# Actual packaged CLI against loopback-only synthetic HTTP. No camera access.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Run-CameraAcceptance.ps1"
$Address = '127.0.0.1'
$script:Cli = Join-Path $PSScriptRoot 'XtuRemote.Cli.exe'
$script:RunDirectory = Join-Path $PSScriptRoot ('acceptance-cli-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $script:RunDirectory | Out-Null
$job = Start-Job {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $listener.LocalEndpoint.Port
    try {
        while ($true) {
            # Keep job cancellation responsive while no client is connected.
            if (-not $listener.Pending()) { Start-Sleep -Milliseconds 50; continue }
            $client=$listener.AcceptTcpClient()
            try {
                $stream=$client.GetStream()
                $reader=[IO.StreamReader]::new($stream,[Text.Encoding]::ASCII,$false,1024,$true)
                $request=$reader.ReadLine()
                while ($reader.ReadLine()) {}
                $body = switch -Regex ($request) {
                    'getdeviceattr' { 'var softversion="20.8.6.1.20261119.G";var name="Synthetic";'; break }
                    'getcurallinfo' { 'var mode="Normal Video";var state="21";var pasttime="0";var event="0";'; break }
                    'getbatterycapacity' { 'var capacity="100";var charge="0";var ac="1";'; break }
                    'getsdstate' { 'var sdstate="SDOK";var total="1000MB";var used="1MB";'; break }
                    '/sd/' { 'test'; break }
                    default { throw "Unexpected request: $request" }
                }
                $bytes=[Text.Encoding]::UTF8.GetBytes($body)
                $httpStatus='200 OK'
                if ($request -match '/RAWPFAIL\.DNG ') { $httpStatus='500 Internal Server Error' }
                if ($request -match '/NORMGET\.gcsv ' -and $request -match '^HEAD ') { $httpStatus='500 Internal Server Error' }
                if ($request -match '/NORMMISS\.gcsv ') { if($request -match '^HEAD '){$httpStatus='500 Internal Server Error'}else{$httpStatus='404 Not Found'} }
                $header=[Text.Encoding]::ASCII.GetBytes("HTTP/1.0 $httpStatus`r`nContent-Length: $($bytes.Length)`r`nConnection: close`r`n`r`n")
                $stream.Write($header,0,$header.Length)
                if ($request -notmatch '^HEAD ') { $stream.Write($bytes,0,$bytes.Length) }
            } finally { $client.Dispose() }
        }
    } finally { $listener.Stop() }
}
try {
    $port=$null
    $deadline=(Get-Date).AddSeconds(20)
    while (-not $port -and (Get-Date) -lt $deadline) {
        $port=Receive-Job $job
        if (-not $port) { Start-Sleep -Milliseconds 100 }
    }
    if (-not $port) { throw 'Loopback fixture failed to start' }
    $identity = Invoke-Xtu 'identity' @('identity','--port',"$port")
    if ($identity.softversion -ne '20.8.6.1.20261119.G') { throw 'Unexpected CLI identity JSON shape' }
    $status = Invoke-Xtu 'status' @('status','--port',"$port")
    if ($status.IsIdle -ne $true -or $status.Storage.sdstate -ne 'SDOK') { throw 'Unexpected CLI status JSON shape' }
    $download = @(Invoke-Xtu 'download' @('media','download','sd/DCIM/100XTUDV/RAWP0001.JPG',$script:RunDirectory,'--port',"$port"))
    if ($download.Count -ne 2) { throw 'Unexpected CLI original/companion JSON shape' }
    foreach ($file in $download) {
        if ($file.Bytes -ne 4 -or -not (Test-Path -LiteralPath $file.LocalPath)) { throw 'Unexpected CLI download JSON shape' }
        if ((Get-FileHash -LiteralPath $file.LocalPath).Hash -ne $file.Sha256) { throw 'CLI download hash mismatch' }
    }
    $script:Checks=[Collections.Generic.List[object]]::new()
    $partial=Invoke-Check 'companion-warning' @('media','download','sd/DCIM/100XTUDV/RAWPFAIL.JPG',$script:RunDirectory,'--rename','--port',"$port")
    if (-not $partial.Success -or $partial.Data.Bytes -ne 4) { throw 'Verified original did not succeed with optional companion warning' }
    if ($script:Checks[0].Status -ne 'Warning' -or $script:Checks[0].Attempts -ne 1 -or $script:Checks[0].Detail -notmatch 'HTTP\s*500') { throw 'Companion warning was hidden, counted as failure or retried' }
    if (@(Get-ChildItem $script:RunDirectory -Filter 'RAWPFAIL*.JPG').Count -ne 1) { throw 'Optional companion warning caused duplicate original downloads' }
    'PASS: optional companion HTTP error stays visible as warning; verified original succeeds without retry/duplicate download.'
    $gyro=@(Invoke-Xtu 'gyro-get-recovery' @('media','download','sd/DCIM/100XTUDV/NORMGET.MP4',$script:RunDirectory,'--rename','--port',"$port"))
    if ($gyro.Count -ne 2 -or -not ($gyro | Where-Object CameraPath -like '*.gcsv')) { throw 'Packaged CLI did not recover gyro HEAD500 using GET' }
    foreach($file in $gyro) { if((Get-FileHash -LiteralPath $file.LocalPath).Hash -ne $file.Sha256) { throw 'Recovered gyro hash mismatch' } }
    $missing=@(Invoke-Xtu 'gyro-get-404' @('media','download','sd/DCIM/100XTUDV/NORMMISS.MP4',$script:RunDirectory,'--rename','--port',"$port"))
    if($missing.Count -ne 1) { throw 'HEAD500/GET404 did not remain an independently confirmed absent sidecar' }
    'PASS: packaged CLI HEAD500/GET200 gyro recovery with hashes and HEAD500/GET404 confirmed absence.'
    $connectionDirectory = Join-Path $script:RunDirectory 'connection'
    & "$PSScriptRoot\Check-CameraConnection.ps1" -Address '127.0.0.1' -Port $port -OutputDirectory $connectionDirectory
    $connection = Get-Content (Join-Path $connectionDirectory 'SUMMARY.json') -Raw | ConvertFrom-Json
    if ($connection.TcpConnected -ne $true -or $connection.BytesRead -le 0 -or $connection.Error) { throw 'Read-only connection diagnostic failed against loopback fixture' }
    if ((Get-Content (Join-Path $connectionDirectory 'response.txt') -Raw) -notmatch '20\.8\.6\.1\.20261119\.G') { throw 'Diagnostic did not preserve raw identity response' }
    'PASS: actual CLI loopback identity/status/download JSON, native stderr logging, original + hidden companion bytes and SHA256.'
    'PASS: read-only raw identity diagnostic, bounded TCP/HTTP read, preserved response and summary.'
} finally {
    Stop-Job $job
    Remove-Job $job
    Write-Host "Loopback evidence: $script:RunDirectory"
}
$refusalDirectory=Join-Path $script:RunDirectory 'connection-refused'
& "$PSScriptRoot\Check-CameraConnection.ps1" -Address '127.0.0.1' -Port $port -OutputDirectory $refusalDirectory
$refused=Get-Content (Join-Path $refusalDirectory 'SUMMARY.json') -Raw | ConvertFrom-Json
if ($refused.TcpConnected -ne $false -or $refused.BytesRead -ne 0 -or -not $refused.Error) { throw 'TCP refusal was not recorded correctly' }
'PASS: refused TCP connection is recorded separately from an HTTP response.'

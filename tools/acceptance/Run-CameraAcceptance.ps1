# Local, bounded hardware acceptance. Retry reads; never replay capture triggers.
# CLI acquisition/ownership/temporary-mode restoration stays in XtuRemote.Core.
[CmdletBinding()]
param(
    [string]$Address = '192.168.1.1',
    [switch]$ReadOnly,
    [switch]$Raw,
    [switch]$RestorePriorMode
)

function Invoke-Xtu([string]$Label, [string[]]$Command) {
    Write-Host "  $Label"
    $out = Join-Path $script:RunDirectory "$Label.json"
    $err = Join-Path $script:RunDirectory "$Label.stderr.txt"
    # Windows PowerShell treats native stderr as ErrorRecords. Preserve it without
    # mistaking progress for a failed command; the documented exit code decides.
    $savedPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $PSNativeCommandUseErrorActionPreference = $false
        $text = & $script:Cli @Command --address $Address --timeout 10 --capture-timeout 180 --download-timeout 300 --json 2> $err
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $savedPreference }
    $text | Out-File -LiteralPath $out -Encoding utf8
    [ordered]@{ Command=$Command; ExitCode=$code; Utc=[DateTime]::UtcNow.ToString('o') } |
        ConvertTo-Json -Compress | Add-Content -LiteralPath (Join-Path $script:RunDirectory 'commands.jsonl') -Encoding utf8
    if ($code -ne 0) {
        $detail=Get-Content -LiteralPath $err -Raw -ErrorAction SilentlyContinue
        throw "$Label failed (exit $code). $detail Evidence: $err"
    }
    $diagnostics=Get-Content -LiteralPath $err -Raw -ErrorAction SilentlyContinue
    if ($diagnostics -match '"warning"\s*:') { $script:CommandWarnings=$diagnostics }
    try { return (($text -join "`n") | ConvertFrom-Json -ErrorAction Stop) }
    catch { throw "$Label returned invalid JSON. Stopping; preserve the logs." }
}

function Save-AcceptanceState([bool]$RequiresReview, [string]$Phase) {
    [ordered]@{
        RequiresReview=$RequiresReview; Phase=$Phase; RunDirectory=$script:RunDirectory
        Utc=[DateTime]::UtcNow.ToString('o')
    } | ConvertTo-Json | Set-Content -LiteralPath $script:StatePath -Encoding utf8
}

function Get-OptionalCompanionWarnings($Result) {
    @($Result.Warnings | Where-Object { $_ -match '^(Original confirmed, but companion presence is unknown for |JPEG completed, but hiddenDNG is not confirmed|Gyro Flow original completed but GCSV not confirmed)' })
}

function Assert-Acquisition($Result) {
    $optional=@(Get-OptionalCompanionWarnings $Result)
    $otherWarnings=@($Result.Warnings | Where-Object { $_ -and $_ -notin $optional })
    if ($Result.InitialModeRestored -ne $true -or $otherWarnings.Count -gt 0) {
        throw 'Capture reported warnings or unsuccessful mode restoration. Inspect its JSON before proceeding.'
    }
    if (@($Result.Files).Count -eq 0) { throw 'Capture did not confirm any original files.' }
    foreach ($file in $Result.Files) {
        if (-not $file.Path -or $file.Size -le 0) { throw 'Capture returned an invalid original.' }
    }
}

function Add-Check([string]$Stage,[string]$Status,[string]$Detail='',[int]$Attempts=0) {
    $script:Checks.Add([pscustomobject]@{Stage=$Stage;Status=$Status;Attempts=$Attempts;Detail=$Detail})
    # Rewrite after every stage so an interrupted run still leaves its issue list.
    ConvertTo-Json -InputObject @($script:Checks.ToArray()) -Depth 8 |
        Set-Content (Join-Path $script:RunDirectory 'ISSUES.json') -Encoding utf8
    $lines=@('# Camera session checks','','Hardware acceptance remains partial. Visual/GUI checks are pending.','')
    $lines += '## Needs attention'
    $lines += ''
    $attention=@($script:Checks | Where-Object { $_.Status -in @('Failed','Blocked','Warning') })
    if ($attention.Count) { foreach ($check in $attention) { $lines += "- $($check.Stage): $($check.Status)" } }
    else { $lines += 'No failed, blocked or warning checks recorded so far.' }
    $lines += ''
    foreach ($check in $script:Checks) {
        $lines += "## $($check.Stage)"
        $lines += "`n$($check.Status); attempts: $($check.Attempts)`n"
        if ($check.Detail) { $lines += $check.Detail; $lines += '' }
    }
    $lines | Set-Content (Join-Path $script:RunDirectory 'ISSUES.md') -Encoding utf8
    Write-Host "$Status`: $Stage"
}

function Invoke-Check([string]$Label,[string[]]$Command) {
    # Whitelist repeatable operations. Downloads use unique/numbered local files;
    # a retry can leave extra preserved copies/partials, never overwrite them.
    $repeatable=$Command[0] -in @('identity','status','modes','settings','options','reconcile') -or
        ($Command[0] -eq 'media' -and $Command[1] -in @('list','download'))
    $limit=1
    if ($repeatable) { $limit=2 }
    $errors=@()
    for ($attempt=1; $attempt -le $limit; $attempt++) {
        try {
            $script:CommandWarnings=$null
            $data=Invoke-Xtu "$Label-attempt-$attempt" $Command
            $status='Passed'; if ($errors.Count) { $status='Recovered' }
            if ($script:CommandWarnings) { $status='Warning'; $errors+=$script:CommandWarnings }
            Add-Check $Label $status ("Command: " + ($Command -join ' ') + "`n" + ($errors -join "`n")) $attempt
            return [pscustomobject]@{Success=$true;Data=$data}
        } catch {
            $errors += $_.Exception.Message
            if ($attempt -lt $limit) { Write-Host "Retrying read: $Label ($attempt/$limit)" }
        }
    }
    Add-Check $Label 'Failed' ("Command: " + ($Command -join ' ') + "`n" + ($errors -join "`n")) $limit
    return [pscustomobject]@{Success=$false;Data=$null}
}

function Invoke-Acceptance([switch]$ReadOnly,[switch]$Raw,[switch]$RestorePriorMode) {
    $script:Checks=[Collections.Generic.List[object]]::new()
    $previous=$null; $pending=$false; $baseline=@(); $priorPhoto=$null; $expectedMode=$null
    if (Test-Path -LiteralPath $script:StatePath) {
        try {
            $previous=Get-Content -LiteralPath $script:StatePath -Raw | ConvertFrom-Json
            $pending=$previous.RequiresReview -ne $false
            if ($pending -or $RestorePriorMode) {
                # Saved evidence is read only from within this extracted workspace.
                $priorDirectory=[IO.Path]::GetFullPath($previous.RunDirectory)
                $allowed=[IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\')+'\'
                if (-not $priorDirectory.StartsWith($allowed,[StringComparison]::OrdinalIgnoreCase)) { throw 'Previous evidence directory is outside this workspace.' }
                foreach ($name in @('06-initial-media','06-initial-media-attempt-1','06-initial-media-attempt-2')) {
                    $path=Join-Path $priorDirectory ($name+'.json')
                    if ((Test-Path -LiteralPath $path) -and (Get-Item $path).Length) { $baseline=Get-Content $path -Raw | ConvertFrom-Json; break }
                }
                foreach ($name in @('07-photo','07-photo-attempt-1')) {
                    $path=Join-Path $priorDirectory ($name+'.json')
                    if ((Test-Path -LiteralPath $path) -and (Get-Item $path).Length) { $priorPhoto=Get-Content $path -Raw | ConvertFrom-Json; break }
                }
                foreach ($name in @('02-initial-status','02-initial-status-attempt-1','02-initial-status-attempt-2')) {
                    $path=Join-Path $priorDirectory ($name+'.json')
                    if ((Test-Path -LiteralPath $path) -and (Get-Item $path).Length) { $expectedMode=(Get-Content $path -Raw | ConvertFrom-Json).Mode; break }
                }
            }
        } catch { $pending=$true; Add-Check 'Previous session evidence' 'Failed' $_.Exception.Message }
    }
    if ($pending) { Add-Check 'Capture safety' 'Blocked' 'Previous incomplete session: collect evidence without another capture. Explicit recovery must verify stable idle, original hashes and prior mode before resolving this lock.' }

    $identity=Invoke-Check '01-identity' @('identity')
    $initial=Invoke-Check '02-initial-status' @('status')
    $null=Invoke-Check '03-modes' @('modes')
    $null=Invoke-Check '04-initial-settings' @('settings')
    $null=Invoke-Check '05-resolution-options' @('options','Resolution')
    $initialMedia=Invoke-Check '06-initial-media' @('media','list')
    if (-not $expectedMode -and $initial.Success) { $expectedMode=$initial.Data.Mode }
    $ready=$initial.Success -and $initial.Data.IsIdle -eq $true -and $initial.Data.Storage.sdstate -eq 'SDOK'
    if (-not $ready) { Add-Check 'Idle and storage' 'Failed' 'Idle/SDOK not confirmed; no acquisition will be attempted.' }
    $compatible=$identity.Success -and $identity.Data.softversion -eq '20.8.6.1.20261119.G'
    if (-not $compatible) { Add-Check 'Firmware baseline' 'Failed' 'Identity/observed firmware not confirmed; capture skipped.' }
    $allowCapture=-not $ReadOnly -and -not $RestorePriorMode -and -not $pending -and $ready -and $compatible -and $initialMedia.Success
    $photo=$null; $video=$null; $capturesGood=$false
    if ($allowCapture) {
        Save-AcceptanceState $true 'Photo armed; session incomplete'
        $photoMode='Normal Photo'; if ($Raw) { $photoMode='Raw Photo' }
        $photo=Invoke-Check '07-photo' @('photo','--mode',$photoMode)
        $photoGood=$photo.Success
        if ($photoGood) {
            try { Assert-Acquisition $photo.Data } catch { $photoGood=$false; Add-Check 'Photo verification' 'Failed' $_.Exception.Message }
            $warnings=@(Get-OptionalCompanionWarnings $photo.Data)
            if($warnings.Count) { Add-Check 'Photo companions' 'Warning' ($warnings -join "`n") }
        }
        $between=Invoke-Check '08-between-status' @('status')
        if ($photoGood -and $between.Success -and $between.Data.IsIdle -eq $true -and $between.Data.Mode -eq $expectedMode) {
            Save-AcceptanceState $true 'Video armed; session incomplete'
            $video=Invoke-Check '09-video' @('record','timed','5','--mode','Normal Video')
            if ($video.Success) {
                try { Assert-Acquisition $video.Data; $capturesGood=$true } catch { Add-Check 'Video verification' 'Failed' $_.Exception.Message }
                $warnings=@(Get-OptionalCompanionWarnings $video.Data)
                if($warnings.Count) { Add-Check 'Video companions' 'Warning' ($warnings -join "`n") }
            }
        } else { Add-Check '09-video' 'Skipped' 'Photo completion/restoration/idle was not confirmed. No video trigger sent.' }
    } else { Add-Check 'Acquisitions' 'Skipped' 'Read-only request, prior incomplete session, or unmet preflight requirements. No capture trigger sent.' }

    # This tail always runs: a failed capture must not hide independent evidence.
    # Reconcile is read-only in a fresh CLI process; it never clears our disk flag.
    $reconciled=Invoke-Check '10-reconcile' @('reconcile')
    $finalMedia=Invoke-Check '11-final-media' @('media','list')
    $files=@()
    if ($photo -and $photo.Success) { $files+=@($photo.Data.Files) }
    if ($video -and $video.Success) { $files+=@($video.Data.Files) }
    if ($priorPhoto) { $files+=@($priorPhoto.Files) }
    if (($pending -or $RestorePriorMode) -and $baseline.Count -gt 0 -and $finalMedia.Success) {
        $known=@{}; foreach ($old in $baseline) { $known[[string]$old.Path]=$true }
        $files+=@($finalMedia.Data | Where-Object { $_.Path -and -not $known.ContainsKey([string]$_.Path) })
        Add-Check 'Recovered catalog delta' 'Observed' 'Files newer than the saved pre-capture catalog are candidates, not proof of ownership or recording duration.'
    }
    $files=@($files | Where-Object { $_ -and $_.Path } | Sort-Object Path -Unique)
    $originalsVerified=$reconciled.Success -and $files.Count -gt 0 -and $files.Count -le 8
    if ($files.Count -gt 8) {
        Add-Check 'Downloads' 'Skipped' 'More than eight candidate files; preserve SD media and review selection.'
    } elseif ($reconciled.Success) {
        $downloads=Join-Path $script:RunDirectory 'originals'
        New-Item -ItemType Directory -Path $downloads -Force | Out-Null
        $n=0
        foreach ($file in $files) {
            $n++
            $transfer=Invoke-Check "12-download-$n" @('media','download',[string]$file.Path,$downloads,'--rename')
            if (-not $transfer.Success) {
                # Companion HTTP failures remain reported, but do not prevent an
                # independent original-only transfer or the next file's check.
                $transfer=Invoke-Check "12-original-only-$n" @('media','download',[string]$file.Path,$downloads,'--rename','--no-companions')
            }
            if ($transfer.Success) {
                try {
                    if (@($transfer.Data).Count -eq 0) { throw 'No completed download returned.' }
                    foreach ($item in $transfer.Data) {
                        $local=Get-Item -LiteralPath $item.LocalPath -ErrorAction Stop
                        if ($local.Length -ne $item.Bytes -or (Get-FileHash -LiteralPath $local.FullName).Hash -ne $item.Sha256) { throw 'Local length/SHA256 mismatch.' }
                    }
                    Add-Check "Download $n local hashes" 'Passed'
                } catch { $originalsVerified=$false; Add-Check "Download $n local hashes" 'Failed' $_.Exception.Message }
            } else { $originalsVerified=$false }
        }
    } elseif ($files.Count) { Add-Check 'Downloads' 'Skipped' 'Idle/stable catalog reconciliation failed. Candidate files retained in prior logs.' }
    $final=Invoke-Check '13-final-status' @('status')
    if ($RestorePriorMode -and -not $ReadOnly -and $pending -and $reconciled.Success -and $compatible -and
        $final.Success -and $final.Data.IsIdle -eq $true -and $expectedMode -and $final.Data.Mode -ne $expectedMode) {
        # Explicit owner-requested recovery of the saved temporary mode only. The
        # mode write is single-shot and uses the CLI's own idle/readback guard.
        $null=Invoke-Check '13-restore-prior-mode' @('mode',[string]$expectedMode)
        $final=Invoke-Check '13-restored-status' @('status')
    }
    $null=Invoke-Check '14-final-settings' @('settings')
    if (-not $final.Success -or $final.Data.IsIdle -ne $true -or ($expectedMode -and $final.Data.Mode -ne $expectedMode)) {
        Add-Check 'Final idle and mode restoration' 'Failed' "Expected idle in mode '$expectedMode'. Inspect final status; no automatic restore was attempted."
    } else { Add-Check 'Final idle and mode restoration' 'Passed' }
    if ($pending -and $RestorePriorMode -and -not $ReadOnly -and $compatible -and $baseline.Count -gt 0 -and
        $originalsVerified -and $expectedMode -and $final.Success -and $final.Data.IsIdle -eq $true -and $final.Data.Mode -eq $expectedMode) {
        # The owner explicitly requested recovery. Resolve physical acquisition
        # uncertainty only after stable catalog, retrieved originals/hashes and
        # prior-mode readback. Companion availability is a separate reported issue.
        $previous | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $script:RunDirectory 'prior-acceptance-state.json') -Encoding utf8
        $previous.RequiresReview=$false
        $previous | Add-Member -NotePropertyName Phase -NotePropertyValue 'Acquisition reconciled; originals verified; prior mode restored. See review report for companion availability.' -Force
        $previous | Add-Member -NotePropertyName ReviewDirectory -NotePropertyValue $script:RunDirectory -Force
        $previous | Add-Member -NotePropertyName ReviewedUtc -NotePropertyValue ([DateTime]::UtcNow.ToString('o')) -Force
        $previous | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $script:StatePath -Encoding utf8
        $blocked=$script:Checks | Where-Object Stage -eq 'Capture safety' | Select-Object -First 1
        if ($blocked) { $blocked.Status='Resolved'; $blocked.Detail+=' Resolved in this recovery session by idle/stable reconciliation, verified originals and prior-mode readback. Companion errors remain separate.' }
        Add-Check 'Capture review resolution' 'Passed' 'Prior evidence and lock state archived; no capture trigger was sent during recovery.'
    }
    $failures=@($script:Checks | Where-Object { $_.Status -in @('Failed','Blocked') })
    if ($capturesGood -and -not $failures.Count) { Save-AcceptanceState $false 'CLI subset completed; visual acceptance still pending' }
    if ($failures.Count) { throw "$($failures.Count) failed/blocked checks collected. See ISSUES.md and ISSUES.json in $script:RunDirectory" }
}

# Dot-sourcing exposes the orchestration for synthetic tests without camera I/O.
if ($MyInvocation.InvocationName -eq '.') { return }
$ErrorActionPreference = 'Stop'
$script:Cli = Join-Path $PSScriptRoot 'XtuRemote.Cli.exe'
$script:StatePath = Join-Path $PSScriptRoot 'acceptance-state.json'
$script:RunDirectory = Join-Path $PSScriptRoot ('acceptance-results\' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
$mutex = [Threading.Mutex]::new($false, 'Local\XtuRemoteBoundedAcceptance')
$locked = $false
$exitCode = 1
try {
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked=$true }
    if (-not $locked) { throw 'Another acceptance runner is active.' }
    if (-not (Test-Path -LiteralPath $script:Cli)) { throw 'CLI executable is missing.' }
    if (Get-Process -Name XtuRemote -ErrorAction SilentlyContinue) { throw 'Close the XTU Remote GUI before running CLI acceptance.' }
    New-Item -ItemType Directory -Path $script:RunDirectory -Force | Out-Null
    Get-FileHash -LiteralPath $script:Cli,(Join-Path $PSScriptRoot 'XtuRemote.Core.dll'),$PSCommandPath |
        Select-Object Path,Hash | ConvertTo-Json | Set-Content (Join-Path $script:RunDirectory 'binary-hashes.json') -Encoding utf8
    Write-Host "Private local evidence: $script:RunDirectory"
    Invoke-Acceptance -ReadOnly:$ReadOnly -Raw:$Raw -RestorePriorMode:$RestorePriorMode
    $warningCount=@($script:Checks | Where-Object Status -eq 'Warning').Count
    $message = "Checks completed: 0 failures, $warningCount warnings. See ISSUES.md for details. Visual/GUI acceptance remains pending."
    $message | Set-Content (Join-Path $script:RunDirectory 'RESULT.txt') -Encoding utf8
    Write-Host $message -ForegroundColor Green
    $exitCode=0
} catch {
    $message = 'SESSION RESULT: ' + $_.Exception.Message
    Write-Host $message -ForegroundColor Red
    if (Test-Path -LiteralPath $script:RunDirectory) {
        $message | Set-Content (Join-Path $script:RunDirectory 'RESULT.txt') -Encoding utf8
    }
    Write-Host 'Preserve all evidence. Check the camera display. Do not blindly rerun or stop an external recording.'
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
exit $exitCode

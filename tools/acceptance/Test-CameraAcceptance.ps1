$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Run-CameraAcceptance.ps1"

function Assert($Condition, $Message) { if (-not $Condition) { throw $Message } }
$script:Calls = @()
$script:FailPhoto = $false
$script:Busy = $false
$script:Warning = $false
$script:ReadFailures = @{}
$script:FailCompanions=$false
$script:Media=@()
$script:Mode='Normal Video'
$script:BadHash=$false
$script:OptionalWarning=$false
function Invoke-Xtu([string]$Label, [string[]]$Command) {
    $script:Calls += ($Command -join ' ')
    if ($script:ReadFailures.ContainsKey($Command[0]) -and $script:ReadFailures[$Command[0]] -gt 0) {
        $script:ReadFailures[$Command[0]]--; throw 'Synthetic read failure'
    }
    switch ($Command[0]) {
        'identity' { return @{ softversion = '20.8.6.1.20261119.G' } }
        'status' { return @{ Mode = $script:Mode; IsIdle = (-not $script:Busy); Storage = @{ sdstate = 'SDOK' } } }
        'mode' { $script:Mode=$Command[1]; return @{accepted=$script:Mode} }
        'photo' {
            if ($script:FailPhoto) { throw 'Unknown trigger outcome' }
            return @{ InitialModeRestored = $true; Files = @([pscustomobject]@{Path='sd/DCIM/test.JPG';Size=4}); Warnings = @($(if ($script:Warning) {'Missing companion'} elseif($script:OptionalWarning){'Original confirmed, but companion presence is unknown for sd/DCIM/test.JPG: HTTP500'})) }
        }
        'record' { return @{ InitialModeRestored=$true; Files=@([pscustomobject]@{Path='sd/DCIM/test.MP4';Size=4}); Warnings=@() } }
        'media' {
            if ($Command[1] -eq 'download') {
                if ($script:FailCompanions -and $Command -notcontains '--no-companions') { throw 'Media HEAD returned HTTP 500' }
                $path = Join-Path $script:RunDirectory ([IO.Path]::GetFileName($Command[2]))
                [IO.File]::WriteAllText($path, 'test')
                $hash=(Get-FileHash -LiteralPath $path).Hash; if($script:BadHash){$hash='invalid'}
                return @(@{LocalPath=$path; Bytes=4; Sha256=$hash})
            }
            return $script:Media
        }
        default { return @{} }
    }
}
$root = Join-Path $PSScriptRoot ('acceptance-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $script:RunDirectory = $root
    $script:StatePath = Join-Path $root 'acceptance-state.json'
    Invoke-Acceptance -ReadOnly
    Assert (-not ($script:Calls -match '^(photo|record|set|mode) ')) 'Read-only run mutated camera'
    $script:Calls = @(); $script:Busy = $true
    try { Invoke-Acceptance; throw 'Expected busy rejection' } catch { Assert ($_.Exception.Message -ne 'Expected busy rejection') 'Busy camera accepted' }
    Assert (-not ($script:Calls -match '^photo')) 'Busy camera captured'
    $script:Busy = $false; $script:Calls = @(); $script:FailPhoto = $true
    try { Invoke-Acceptance; throw 'Expected failure' } catch { Assert ($_.Exception.Message -ne 'Expected failure') 'Failure swallowed' }
    Assert (@($script:Calls -match '^photo').Count -eq 1) 'Photo retried'
    Assert (-not ($script:Calls -match '^record')) 'Continued after uncertain photo'
    Assert (@($script:Calls -match '^reconcile').Count -gt 0) 'Did not collect reconciliation after failure'
    Assert (@($script:Calls -match '^status').Count -gt 1) 'Did not collect final status after failure'
    Assert (Test-Path (Join-Path $root 'ISSUES.json')) 'Consolidated report missing'
    Assert ((Get-Content (Join-Path $root 'acceptance-state.json') -Raw | ConvertFrom-Json).RequiresReview) 'Uncertainty flag missing'
    $script:Calls = @(); $script:FailPhoto = $false
    try { Invoke-Acceptance; throw 'Expected review block' } catch { Assert ($_.Exception.Message -ne 'Expected review block') 'Unreviewed rerun accepted' }
    Assert (-not ($script:Calls -match '^photo')) 'Rerun captured despite review flag'
    Assert (@($script:Calls -match '^settings').Count -gt 0) 'Review flag prevented independent checks'
    # Separate fresh sessions: preserved failures are deliberately not cleared by the runner.
    $script:RunDirectory = Join-Path $root 'warning'; New-Item -ItemType Directory $script:RunDirectory | Out-Null
    $script:StatePath = Join-Path $script:RunDirectory 'acceptance-state.json'
    $script:Warning=$true; $script:Calls=@()
    try { Invoke-Acceptance; throw 'Expected warning block' } catch { Assert ($_.Exception.Message -ne 'Expected warning block') 'Warning ignored' }
    Assert (-not ($script:Calls -match '^record')) 'Continued after capture warning'
    $script:RunDirectory = Join-Path $root 'success'; New-Item -ItemType Directory $script:RunDirectory | Out-Null
    $script:StatePath = Join-Path $script:RunDirectory 'acceptance-state.json'
    $script:Warning=$false; $script:Calls=@()
    Invoke-Acceptance
    Assert (@($script:Calls -match '^photo').Count -eq 1) 'Wrong photo count'
    Assert (@($script:Calls -match '^record timed 5').Count -eq 1) 'Wrong video count'
    Assert (@($script:Calls -match '^media download').Count -eq 2) 'Original downloads missing'
    Assert (-not (Get-Content (Join-Path $script:RunDirectory 'acceptance-state.json') -Raw | ConvertFrom-Json).RequiresReview) 'Success left review flag'
    $script:Calls=@(); Invoke-Acceptance -RestorePriorMode
    Assert (-not ($script:Calls -match '^(photo|record) ')) 'Recovery-only request captured without a pending session'
    $script:RunDirectory=Join-Path $root 'optional-warning'; New-Item -ItemType Directory $script:RunDirectory | Out-Null
    $script:StatePath=Join-Path $script:RunDirectory 'acceptance-state.json'
    $script:OptionalWarning=$true; $script:Calls=@()
    Invoke-Acceptance
    $warningReport=Get-Content (Join-Path $script:RunDirectory 'ISSUES.json') -Raw | ConvertFrom-Json
    Assert (@($warningReport | Where-Object Status -eq 'Warning').Count -eq 1) 'Optional acquisition warning not retained'
    Assert (@($warningReport | Where-Object Status -eq 'Failed').Count -eq 0) 'Optional acquisition warning incorrectly counted as failure'
    Assert (@($script:Calls -match '^record timed').Count -eq 1) 'Confirmed acquisition with optional warning blocked next safe operation'
    $script:OptionalWarning=$false
    $script:RunDirectory=Join-Path $root 'read-errors'; New-Item -ItemType Directory $script:RunDirectory | Out-Null
    $script:StatePath=Join-Path $script:RunDirectory 'acceptance-state.json'
    $script:ReadFailures=@{modes=1;settings=10}; $script:Calls=@()
    try { Invoke-Acceptance -ReadOnly; throw 'Expected aggregate failure' } catch { Assert ($_.Exception.Message -ne 'Expected aggregate failure') 'Read failures hidden' }
    Assert (@($script:Calls -match '^modes$').Count -eq 2) 'Transient read was not retried exactly once'
    Assert (@($script:Calls -match '^settings$').Count -eq 4) 'Persistent reads were not bounded per independent stage'
    Assert (@($script:Calls -match '^media list$').Count -gt 0) 'Persistent read error stopped independent media checks'
    $report=Get-Content (Join-Path $script:RunDirectory 'ISSUES.json') -Raw | ConvertFrom-Json
    Assert (@($report | Where-Object Status -eq 'Recovered').Count -gt 0) 'Recovered read not reported'
    Assert (@($report | Where-Object Status -eq 'Failed').Count -ge 2) 'Persistent failures not consolidated'
    Assert (-not ($script:Calls -match '^(photo|record) ')) 'Read-only error collection captured'
    $script:RunDirectory=Join-Path $root 'recovery'; New-Item -ItemType Directory $script:RunDirectory | Out-Null
    $prior=Join-Path $root 'prior'; New-Item -ItemType Directory $prior | Out-Null
    '[{"path":"sd/DCIM/old.JPG","size":4}]' | Set-Content (Join-Path $prior '06-initial-media.json')
    '{"mode":"Timelapse Video"}' | Set-Content (Join-Path $prior '02-initial-status.json')
    $script:StatePath=Join-Path $script:RunDirectory 'acceptance-state.json'
    @{RequiresReview=$true;RunDirectory=$prior} | ConvertTo-Json | Set-Content $script:StatePath
    $script:Media=@([pscustomobject]@{Path='sd/DCIM/old.JPG';Size=4},[pscustomobject]@{Path='sd/DCIM/new.MP4';Size=4})
    $script:ReadFailures=@{}; $script:FailCompanions=$true; $script:Calls=@()
    try { Invoke-Acceptance; throw 'Expected unresolved session issues' } catch { Assert ($_.Exception.Message -ne 'Expected unresolved session issues') 'Recovery issues hidden' }
    Assert (-not ($script:Calls -match '^(photo|record) ')) 'Recovery retriggered a capture'
    Assert (@($script:Calls -match '^media download sd/DCIM/new.MP4').Count -eq 3) 'Expected two companion attempts and original-only fallback'
    Assert (-not ($script:Calls -match '^media download sd/DCIM/old.JPG')) 'Recovery downloaded pre-existing media'
    Assert ((Get-Content $script:StatePath -Raw | ConvertFrom-Json).RequiresReview) 'Recovery silently cleared review flag'
    $report=Get-Content (Join-Path $script:RunDirectory 'ISSUES.json') -Raw | ConvertFrom-Json
    Assert (@($report | Where-Object Stage -eq 'Final idle and mode restoration' | Where-Object Status -eq 'Failed').Count -eq 1) 'Prior mode restoration failure not reported'
    Assert (Test-Path (Join-Path $script:RunDirectory 'new.MP4')) 'Original-only fallback did not preserve media'
    $script:Calls=@()
    try { Invoke-Acceptance -RestorePriorMode; throw 'Expected companion issues to remain' } catch { Assert ($_.Exception.Message -ne 'Expected companion issues to remain') 'Companion issue hidden during mode recovery' }
    Assert (@($script:Calls -match '^mode Timelapse Video$').Count -eq 1) 'Prior mode not restored exactly once'
    Assert (-not ($script:Calls -match '^(photo|record) ')) 'Mode recovery triggered capture'
    Assert ($script:Mode -eq 'Timelapse Video') 'Mode recovery not read back'
    Assert (-not (Get-Content $script:StatePath -Raw | ConvertFrom-Json).RequiresReview) 'Verified explicit recovery did not resolve old capture lock'
    Assert (Test-Path (Join-Path $script:RunDirectory 'prior-acceptance-state.json')) 'Original lock evidence not archived'
    $script:Mode='Normal Video'; $script:Calls=@()
    try { Invoke-Acceptance -ReadOnly -RestorePriorMode } catch {}
    Assert (-not ($script:Calls -match '^mode ')) 'Read-only recovery changed mode'
    $state=Get-Content $script:StatePath -Raw | ConvertFrom-Json; $state.RequiresReview=$true; $state | ConvertTo-Json | Set-Content $script:StatePath
    $script:BadHash=$true; $script:Calls=@()
    try { Invoke-Acceptance -RestorePriorMode } catch {}
    Assert ((Get-Content $script:StatePath -Raw | ConvertFrom-Json).RequiresReview) 'Hash failure incorrectly cleared old acquisition uncertainty'
    'PASS: bounded retries, recovered/persistent issues, continued independent reads, single triggers, crash review block, prior catalog delta, companion failure/original fallback, hash verification and mode restoration reporting.'
} finally {
    # Preserve test evidence; these files are synthetic, not camera results.
    Write-Host "Synthetic test files: $root"
}

param([switch]$Portable,[string]$RecordedPreview)
$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
Push-Location -LiteralPath $projectRoot
try {
    function Invoke-Dotnet([string[]]$Arguments) {
        & dotnet @Arguments
        if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $($Arguments -join ' ')" }
    }
    Invoke-Dotnet -Arguments @('build','src/XtuRemote.Desktop/XtuRemote.Desktop.csproj','-c','Release','--nologo')
    Invoke-Dotnet -Arguments @('build','src/XtuRemote.Cli/XtuRemote.Cli.csproj','-c','Release','--nologo')
    $testArguments = @('run','--project','tests/XtuRemote.Tests/XtuRemote.Tests.csproj','-c','Release')
    if ($RecordedPreview) { $testArguments += @('--','--recorded-preview',[IO.Path]::GetFullPath($RecordedPreview)) }
    Invoke-Dotnet -Arguments $testArguments
    $testReport = Get-Content -LiteralPath 'artifacts/test-results.json' -Raw | ConvertFrom-Json
    if ($testReport.failures -ne 0) { throw 'Tests failed; release preparation stopped.' }
    $summary = @"
# Automated test results

Generated UTC: $($testReport.utc)

$($testReport.tests.Count) test groups passed, $($testReport.assertions) assertions, zero failures.

Coverage includes response parsing, dynamic HDR/50MP dependencies/readback, safe read retry, single-shot ambiguous triggers, reconciliation, ownership, cancellation/cleanup, inclusive pagination, hidden DNG probes, original bytes/checksum/collisions/partials, CLI handling, actual loopback HTTP, preview-helper process freshness/cleanup and native Windows UI photo/video/media/shutdown workflows with a synthetic camera. When requested, an additional test decodes an operator-supplied local preview recording with realFFmpeg without modifying that original. No recording is bundled.

These are automated synthetic/loopback/native-window checks, NOT physical camera acceptance. The new application's bounded hardware session remains pending in ACCEPTANCE.md. Previous physical wire-behaviour verification is separate. No real camera acquisition occurs in the automated suite.
"@
    Set-Content -LiteralPath 'docs/TEST-RESULTS.md' -Value $summary -Encoding utf8
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')
    $releaseRoot = Join-Path $projectRoot "artifacts/review-$stamp"
    $sourceStage = Join-Path $releaseRoot 'XtuRemote-source'
    New-Item -ItemType Directory -Path $sourceStage -Force | Out-Null
    $sourceFiles = @()
    foreach ($dir in @('src','tests','docs','tools')) {
        $sourceFiles += Get-ChildItem -LiteralPath (Join-Path $projectRoot $dir) -Recurse -File | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
    }
    foreach ($name in @('README.md','LICENSE','THIRD-PARTY-NOTICES.md','Directory.Build.props','NuGet.Config','.gitignore','.gitattributes','build.ps1')) {
        $sourceFiles += Get-Item -LiteralPath (Join-Path $projectRoot $name)
    }
    $findings = @()
    foreach ($file in $sourceFiles) {
        $relative = [IO.Path]::GetRelativePath($projectRoot,$file.FullName)
        if ($file.Extension -in @('.apk','.dex','.dng','.jpg','.jpeg','.mp4','.mkv','.gcsv','.lrv','.thm','.zip','.pdb','.png','.bmp','.tif','.tiff','.exr','.wav','.pdf','.dll','.exe','.cube')) { $findings += "Unexpected source file type: $relative" }
        $text = Get-Content -LiteralPath $file.FullName -Raw
        if ($text -match '[A-Z]:\\Users\\[^\\]+\\|[A-Z]:\\(?:Documents|Downloads)\\') { $findings += "Private path/device marker: $relative" }
        $destination = Join-Path $sourceStage $relative
        New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($destination)) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $destination
    }
    # The scanner uses generic user-path patterns, not literal research-unit identifiers.
    # Generic path patterns are meaningful; research-unit identifiers must never be copied into this script.
    if ($findings.Count -gt 0) { throw ($findings -join "`n") }
    Compress-Archive -LiteralPath $sourceStage -DestinationPath (Join-Path $releaseRoot 'XtuRemote-source.zip')
    $portableStage = $null
    if ($Portable) {
        $portableStage = Join-Path $releaseRoot 'XtuRemote-win-x64'
        # Official runtime packages are resolved from cache, or NuGet's official feed when building online.
        # No third-party camera SDK or decoder package is added.
        Invoke-Dotnet -Arguments @('publish','src/XtuRemote.Desktop/XtuRemote.Desktop.csproj','-c','Release','-r','win-x64','--self-contained','true','--source','https://api.nuget.org/v3/index.json','-o',$portableStage,'--nologo')
        Invoke-Dotnet -Arguments @('publish','src/XtuRemote.Cli/XtuRemote.Cli.csproj','-c','Release','-r','win-x64','--self-contained','true','--source','https://api.nuget.org/v3/index.json','-o',$portableStage,'--nologo')
        Copy-Item -LiteralPath 'README.md','LICENSE','THIRD-PARTY-NOTICES.md' -Destination $portableStage
        Copy-Item -LiteralPath 'docs' -Destination (Join-Path $portableStage 'docs') -Recurse
        Get-ChildItem -LiteralPath 'tools/acceptance' -File | Where-Object { $_.Extension -in @('.ps1','.cmd') } | Copy-Item -Destination $portableStage
        $packageRoot = (& dotnet nuget locals global-packages --list) -replace '^global-packages:\s*',''
        if ($LASTEXITCODE -ne 0) { throw 'Could not locate runtime package notices.' }
        $noticeDir = Join-Path $portableStage 'notices'
        New-Item -ItemType Directory -Path $noticeDir -Force | Out-Null
        $notices = @(
            @('microsoft.netcore.app.runtime.win-x64/10.0.12/LICENSE.TXT','dotnet-runtime-LICENSE.txt'),
            @('microsoft.netcore.app.runtime.win-x64/10.0.12/THIRD-PARTY-NOTICES.TXT','dotnet-runtime-THIRD-PARTY-NOTICES.txt'),
            @('microsoft.windowsdesktop.app.runtime.win-x64/10.0.12/LICENSE','windowsdesktop-LICENSE.txt')
        )
        foreach ($entry in $notices) { Copy-Item -LiteralPath (Join-Path $packageRoot $entry[0]) -Destination (Join-Path $noticeDir $entry[1]) }
        Set-Content -LiteralPath (Join-Path $portableStage 'OPEN-FIRST.txt') -Encoding utf8 -Value 'Unofficial as-is research prototype; owner-review package, not public-release approved. Open XtuRemote.exe for GUI or XtuRemote.Cli.exe help for commands. Microsoft runtime is included. Preview needs your separately supplied ffmpeg.exe (Browse or PATH); no decoder is bundled. Hardware acceptance remains pending; read docs/ACCEPTANCE.md and THIRD-PARTY-NOTICES.md.'
        & (Join-Path $portableStage 'XtuRemote.Cli.exe') help | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Portable CLI help smoke test failed.' }
        Compress-Archive -LiteralPath $portableStage -DestinationPath (Join-Path $releaseRoot 'XtuRemote-win-x64.zip')
    }
    $inventory = Get-ChildItem -LiteralPath $releaseRoot -File -Recurse | ForEach-Object {
        [ordered]@{ path=[IO.Path]::GetRelativePath($releaseRoot,$_.FullName); bytes=$_.Length; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    }
    $review = [ordered]@{ utc=[DateTime]::UtcNow.ToString('o'); sourceDisclosureFindings=$findings; sourceFiles=$sourceFiles.Count; portablePrepared=[bool]$Portable; decoderBundled=$false; hardwareAccepted=$false; publicReleaseApproved=$false; tests=$testReport; inventory=$inventory }
    $review | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $releaseRoot 'review-manifest.json') -Encoding utf8
    Set-Content -LiteralPath 'artifacts/latest-review.txt' -Value $releaseRoot -Encoding utf8
    Write-Output "Internal owner-review artifacts: $releaseRoot"
} finally { Pop-Location }

# Scan release archives with Microsoft Defender before they are published.
# Usage: powershell -ExecutionPolicy Bypass -File Common\build\scan-defender.ps1 -Path CPClipboard\bin\release\*.zip
#   -SkipSignatureUpdate: scan with the installed security intelligence (no download).
# Exit code: 0 = clean, 1 = a file was detected or could not be scanned.
# Written for Windows PowerShell 5.1 (no && / ??). Keep this file ASCII-only so it needs no BOM.
#
# Limits: this catches detections that the runner's Defender can reproduce. Cloud-delivered
# verdicts (names ending in !ml) depend on the cloud service and the user's settings, so a clean
# result here lowers the risk of shipping a flagged archive but does not rule it out.
param(
    [Parameter(Mandatory = $true)]
    [string[]]$Path,
    [switch]$SkipSignatureUpdate
)
$ErrorActionPreference = 'Stop'

function Find-MpCmdRun {
    # The platform folder holds the current engine; Program Files can hold an older copy.
    $platform = Join-Path $env:ProgramData 'Microsoft\Windows Defender\Platform'
    if (Test-Path $platform) {
        $latest = Get-ChildItem $platform -Directory |
            Where-Object { Test-Path (Join-Path $_.FullName 'MpCmdRun.exe') } |
            Sort-Object { try { [version]($_.Name -replace '-.*$', '') } catch { [version]'0.0' } } |
            Select-Object -Last 1
        if ($latest) { return (Join-Path $latest.FullName 'MpCmdRun.exe') }
    }
    $fallback = Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe'
    if (Test-Path $fallback) { return $fallback }
    throw 'MpCmdRun.exe was not found. Microsoft Defender is required for this scan.'
}

$mp = Find-MpCmdRun
Write-Host "Defender: $mp"

if (-not $SkipSignatureUpdate) {
    & $mp -SignatureUpdate | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Security intelligence update failed (exit code $LASTEXITCODE). Scanning with the installed version."
    }
}
try {
    $status = Get-MpComputerStatus
    Write-Host ("Security intelligence: {0} ({1:u}), engine {2}" -f $status.AntivirusSignatureVersion, $status.AntivirusSignatureLastUpdated, $status.AMEngineVersion)
}
catch {
    Write-Warning "Get-MpComputerStatus failed: $_"
}

$files = @()
foreach ($p in $Path) {
    $found = @(Get-Item -Path $p -ErrorAction SilentlyContinue | Where-Object { -not $_.PSIsContainer })
    if ($found.Count -eq 0) { throw "No file matches: $p" }
    $files += $found
}

$failed = @()
foreach ($file in $files) {
    Write-Host "==> $($file.FullName)"
    & $mp -Scan -ScanType 3 -File $file.FullName -DisableRemediation | ForEach-Object { Write-Host "    $_" }
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        # 2 = threat found. Other non-zero codes mean the scan itself failed; do not publish either way.
        Write-Host "    MpCmdRun exit code: $code"
        $failed += $file.FullName
        continue
    }
    # Real-time protection can block or remove the file without failing the on-demand scan.
    try {
        $stream = [IO.File]::OpenRead($file.FullName)
        $stream.Dispose()
    }
    catch {
        Write-Host "    The file cannot be read after the scan: $($_.Exception.Message)"
        $failed += $file.FullName
    }
}

if ($failed.Count -gt 0) {
    try {
        Get-MpThreatDetection | Sort-Object InitialDetectionTime -Descending | Select-Object -First 5 | ForEach-Object {
            $name = (Get-MpThreat -ThreatID $_.ThreatID -ErrorAction SilentlyContinue).ThreatName
            Write-Host ("Detection: {0}  {1}  {2}" -f $_.InitialDetectionTime, $name, ($_.Resources -join ' | '))
        }
    }
    catch {
        Write-Warning "Get-MpThreatDetection failed: $_"
    }
    Write-Error ("Microsoft Defender flagged or could not scan: " + ($failed -join ', '))
    exit 1
}
Write-Host ("Microsoft Defender: {0} file(s) clean" -f $files.Count)

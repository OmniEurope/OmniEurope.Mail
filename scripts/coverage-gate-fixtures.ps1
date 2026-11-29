# Proves the coverage gate (scripts/coverage-gate.ps1) both ways on hand-written Cobertura reports under
# scripts/fixtures/coverage-gate: the pass fixture, exactly on both floors, is accepted; every other fixture holds
# exactly one fault the gate must reject for that fault. The gate runs with its own floors, never overridden.

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$gate = Join-Path $PSScriptRoot 'coverage-gate.ps1'
$root = Join-Path $PSScriptRoot 'fixtures/coverage-gate'
$pwsh = (Get-Process -Id $PID).Path

# Runs the gate in a child process on one fixture and returns its exit code and its raw messages (an exception
# message is written whole: the console error view would wrap it at the host width).
function Invoke-Gate([string]$Name) {
    $command = "try { & '$gate' -CoverageRoot '$(Join-Path $root $Name)'; exit `$LASTEXITCODE } catch { [Console]::Error.WriteLine(`$_.Exception.Message); exit 1 }"
    $output = & $pwsh -NoProfile -Command $command 2>&1
    $code = $LASTEXITCODE
    # An expected failure must not leave its exit code to the CI step that runs this script.
    $global:LASTEXITCODE = 0
    return [pscustomobject]@{ Code = $code; Output = ($output | ForEach-Object { "$_" }) -join "`n" }
}

$pass = Invoke-Gate 'pass'
if ($pass.Code -ne 0 -or $pass.Output -notmatch 'Coverage gate passed') { throw "The coverage gate rejected the pass fixture: $($pass.Output)" }
Write-Host "Accepted, pass: $($pass.Output -replace "`n", ' | ')"

$faults = [ordered]@{
    'line-floor'   = 'Line coverage: 94[.,]90% \(949/1000\), floor 95%: FAILED'
    'branch-floor' = 'Branch coverage: 84[.,]90% \(849/1000\), floor 85%: FAILED'
    'two-reports'  = 'Expected one Cobertura report under .*found 2'
    'no-report'    = 'Expected one Cobertura report under .*found 0'
    'no-lines'     = 'The report has no measurable line'
}
foreach ($fault in $faults.Keys) {
    $result = Invoke-Gate $fault
    if ($result.Code -eq 0) { throw "The coverage gate accepted the $fault fixture." }
    if ($result.Output -notmatch $faults[$fault]) { throw "The coverage gate rejected the $fault fixture for another reason: $($result.Output)" }
    Write-Host "Rejected, ${fault}: $([regex]::Match($result.Output, $faults[$fault]).Value)"
}

Write-Host "Coverage gate fixtures passed: pass accepted; $($faults.Keys -join ', ') rejected."

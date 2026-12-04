# Proves the coverage gate (scripts/coverage-gate.ps1) both ways on hand-written Cobertura reports under
# scripts/fixtures/coverage-gate: the pass fixture, exactly on both floors with every file fully covered except one
# admitted within its maxima, is accepted; every other fixture holds exactly one fault the gate must reject for that
# fault. Each fixture passes its own exceptions file; the floors are the gate's own, never overridden.

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$gate = Join-Path $PSScriptRoot 'coverage-gate.ps1'
$root = Join-Path $PSScriptRoot 'fixtures/coverage-gate'
$pwsh = (Get-Process -Id $PID).Path

# Runs the gate in a child process on one fixture and returns its exit code and its raw messages (an exception
# message is written whole: the console error view would wrap it at the host width).
function Invoke-Gate([string]$Name) {
    $fixture = Join-Path $root $Name
    $exceptions = Join-Path $fixture 'exceptions.json'
    $command = "try { & '$gate' -CoverageRoot '$fixture' -ExceptionsPath '$exceptions'; exit `$LASTEXITCODE } catch { [Console]::Error.WriteLine(`$_.Exception.Message); exit 1 }"
    $output = & $pwsh -NoProfile -Command $command 2>&1
    $code = $LASTEXITCODE
    # An expected failure must not leave its exit code to the CI step that runs this script.
    $global:LASTEXITCODE = 0
    return [pscustomobject]@{ Code = $code; Output = ($output | ForEach-Object { "$_" }) -join "`n" }
}

$pass = Invoke-Gate 'pass'
if ($pass.Code -ne 0 -or $pass.Output -notmatch 'Coverage gate passed: 2 source files') { throw "The coverage gate rejected the pass fixture: $($pass.Output)" }
Write-Host "Accepted, pass: $($pass.Output -replace "`n", ' | ')"

$faults = [ordered]@{
    'unadmitted-gap'     = 'Covered\.cs leaves 1 line\(s\) and 0 branch outcome\(s\) unrun: cover them'
    'over-maxima'        = 'Gapped\.cs leaves 2 line\(s\) and 0 branch outcome\(s\) unrun, its exception admits at most 1 and 1'
    'unadmitted-branch'  = 'Covered\.cs leaves 0 line\(s\) and 1 branch outcome\(s\) unrun: cover them'
    'over-branch-maxima' = 'Gapped\.cs leaves 1 line\(s\) and 2 branch outcome\(s\) unrun, its exception admits at most 2 and 1'
    'covered-exception'  = 'Gapped\.cs is now fully covered: remove its coverage exception'
    'no-reason'          = 'The coverage exception of Gapped\.cs gives no reason'
    'unknown-file'       = 'The coverage exception of Removed\.cs names no file of the report'
    'line-floor'         = 'Line coverage: 94[.,]90% \(949/1000\), floor 95%: FAILED'
    'branch-floor'       = 'Branch coverage: 84[.,]90% \(849/1000\), floor 85%: FAILED'
    'two-reports'        = 'Expected one Cobertura report under .*found 2'
    'no-report'          = 'Expected one Cobertura report under .*found 0'
    'no-lines'           = 'The report has no measurable line'
}
foreach ($fault in $faults.Keys) {
    $result = Invoke-Gate $fault
    if ($result.Code -eq 0) { throw "The coverage gate accepted the $fault fixture." }
    if ($result.Output -notmatch $faults[$fault]) { throw "The coverage gate rejected the $fault fixture for another reason: $($result.Output)" }
    # One fault per fixture: a second failure line would mean the fixture proves less than it claims.
    if ($result.Output -match 'Coverage gate failed \((\d+)\)' -and [int]$Matches[1] -ne 1) {
        throw "The $fault fixture holds $($Matches[1]) faults, not one: $($result.Output)"
    }
    Write-Host "Rejected, ${fault}: $([regex]::Match($result.Output, $faults[$fault]).Value)"
}

Write-Host "Coverage gate fixtures passed: pass accepted; $($faults.Keys -join ', ') rejected."

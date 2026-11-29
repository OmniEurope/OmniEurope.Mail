# Proves the CRAP gate (scripts/crap-gate.ps1) both ways on hand-written Cobertura reports under
# scripts/fixtures/crap-gate: the pass fixture is accepted, generated code, an admitted async method and an
# excluded file included; every other fixture holds exactly one fault the gate must reject for that fault.

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$gate = Join-Path $PSScriptRoot 'crap-gate.ps1'
$root = Join-Path $PSScriptRoot 'fixtures/crap-gate'
$pwsh = (Get-Process -Id $PID).Path

# Runs the gate in a child process on one fixture and returns its exit code and its raw messages.
function Invoke-Gate([string]$Name) {
    $fixture = Join-Path $root $Name
    $command = "try { & '$gate' -CoverageRoot '$fixture' -ExceptionsPath '$(Join-Path $fixture 'exceptions.json')' } catch { [Console]::Error.WriteLine(`$_.Exception.Message); exit 1 }"
    $output = & $pwsh -NoProfile -Command $command 2>&1
    $code = $LASTEXITCODE
    # An expected failure must not leave its exit code to the CI step that runs this script.
    $global:LASTEXITCODE = 0
    return [pscustomobject]@{ Code = $code; Output = ($output | ForEach-Object { "$_" }) -join "`n" }
}

$pass = Invoke-Gate 'pass'
if ($pass.Code -ne 0) { throw "The CRAP gate rejected the pass fixture: $($pass.Output)" }
Write-Host "Accepted, pass: $($pass.Output)"

$faults = [ordered]@{
    'unadmitted'       = 'Fixture\.Table::Load scores 240[.,]0 .*split it or cover it'
    'stale'            = 'Fixture\.Table::Load no longer scores above 30'
    'grown'            = 'Fixture\.Table::Load grew to complexity 40, above its admitted ceiling 30'
    'loose'            = 'Fixture\.Table::Load is down to complexity 40: lower its ceiling from 50'
    'unjustified'      = 'Fixture\.Table::Load is admitted without a reason'
    'unused-exclusion' = "Excluded file 'Missing\.cs' matches no scored file"
    'empty'            = 'Cobertura report without any class'
}
foreach ($fault in $faults.Keys) {
    $result = Invoke-Gate $fault
    if ($result.Code -eq 0) { throw "The CRAP gate accepted the $fault fixture." }
    if ($result.Output -notmatch $faults[$fault]) { throw "The CRAP gate rejected the $fault fixture for another reason: $($result.Output)" }
    Write-Host "Rejected, ${fault}: $([regex]::Match($result.Output, $faults[$fault]).Value)"
}

Write-Host "CRAP gate fixtures passed: pass accepted; $($faults.Keys -join ', ') rejected."

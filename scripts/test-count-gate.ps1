# Test count gate: every suite run left its TRX, ran at least its minimum number of tests, and passed them all.
# A run that wrote no result file, or quietly ran fewer tests (a filter, a discovery failure, a lost target
# framework), fails here whatever its exit code. The minimums only ever rise with the suites.

[CmdletBinding()]
param(
    # The --results-directory of each unit test run (one per target framework).
    [Parameter(Mandatory = $true)][string[]]$UnitResults,
    # The --results-directory of each integration test run (one per target framework).
    [Parameter(Mandatory = $true)][string[]]$IntegrationResults,
    [int]$MinimumUnitTests = 114,
    [int]$MinimumIntegrationTests = 13
)

$ErrorActionPreference = 'Stop'

$runs = @($UnitResults | ForEach-Object { @{ Root = $_; Suite = 'unit'; Minimum = $MinimumUnitTests } }) +
    @($IntegrationResults | ForEach-Object { @{ Root = $_; Suite = 'integration'; Minimum = $MinimumIntegrationTests } })
$failures = [Collections.Generic.List[string]]::new()
foreach ($run in $runs) {
    if (-not (Test-Path -LiteralPath $run.Root -PathType Container)) { $failures.Add("The $($run.Suite) run wrote no results directory: $($run.Root)."); continue }
    $trx = @(Get-ChildItem -LiteralPath $run.Root -Filter '*.trx' -Recurse -File)
    if ($trx.Count -ne 1) { $failures.Add("Expected one TRX under $($run.Root), found $($trx.Count)."); continue }
    $counters = ([xml](Get-Content -LiteralPath $trx[0].FullName -Raw)).TestRun.ResultSummary.Counters
    $executed = [int]$counters.executed
    $passed = [int]$counters.passed
    $line = "Tests ($($run.Suite), $($run.Root)): $passed passed of $executed executed, minimum $($run.Minimum)."
    Write-Host $line
    if ($executed -lt $run.Minimum) { $failures.Add("The $($run.Suite) suite under $($run.Root) ran $executed tests, fewer than its minimum of $($run.Minimum).") }
    if ($passed -ne $executed) { $failures.Add("The $($run.Suite) suite under $($run.Root) passed $passed of its $executed tests.") }
}
if ($failures.Count -gt 0) {
    throw ("Test count gate failed ($($failures.Count)):`n  " + ($failures -join "`n  "))
}
Write-Host "Test count gate passed: $($runs.Count) runs."

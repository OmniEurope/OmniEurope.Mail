# Coverage gate: fails when the library's line or branch coverage falls under its floor, or when a source file leaves a
# line or a branch outcome unrun that .config/coverage-exceptions.json does not admit.
#
# Reads exactly one Cobertura report under -CoverageRoot: the merged report of the launcher
# (TestResults/CoverageReport/Cobertura.xml) locally, or in CI the report merged from the unit and integration suites
# (artifacts/coverage-merged). Several reports are refused rather than summed, since two suites covering the same library
# would count its lines twice.
# The floors below are the only definition: the launcher and CI call the script without overriding them.
#
# Zero blind spot: a source file absent from the exceptions must have every line and every branch outcome run. An
# exception gives the most gaps a file may keep (lines never run, branch outcomes never taken) and its reason: maxima,
# since Debug and Release builds do not count the same sequence points. A file over its maxima fails, and so does an
# entry whose file is now fully covered, so the list only shrinks.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$CoverageRoot,
    [double]$MinLine = 95,
    [double]$MinBranch = 85,
    [string]$ExceptionsPath = (Join-Path (Split-Path -Parent $PSScriptRoot) '.config/coverage-exceptions.json')
)

$ErrorActionPreference = 'Stop'

$reports = @(Get-ChildItem -LiteralPath (Resolve-Path -LiteralPath $CoverageRoot) -Recurse -File -Filter '*.xml' |
    Where-Object { $_.Name -match 'cobertura' -and $_.FullName -notmatch '[\\/](In|Out)[\\/]' })
if ($reports.Count -ne 1) {
    throw "Expected one Cobertura report under ${CoverageRoot}, found $($reports.Count): merge them before the gate."
}

$coverage = ([xml](Get-Content -LiteralPath $reports[0].FullName -Raw)).coverage
$results = foreach ($measure in @(
        @{ Name = 'Line'; Covered = [long]$coverage.'lines-covered'; Valid = [long]$coverage.'lines-valid'; Floor = $MinLine },
        @{ Name = 'Branch'; Covered = [long]$coverage.'branches-covered'; Valid = [long]$coverage.'branches-valid'; Floor = $MinBranch })) {
    if ($measure.Valid -le 0) { throw "The report has no measurable $($measure.Name.ToLowerInvariant())." }
    $rate = 100.0 * $measure.Covered / $measure.Valid
    [pscustomobject]@{ Name = $measure.Name; Rate = $rate; Covered = $measure.Covered; Valid = $measure.Valid; Floor = $measure.Floor; Passed = $rate -ge $measure.Floor }
}

foreach ($result in $results) {
    Write-Host ("{0} coverage: {1:N2}% ({2}/{3}), floor {4}%: {5}" -f $result.Name, $result.Rate, $result.Covered, $result.Valid, $result.Floor,
        $(if ($result.Passed) { 'passed' } else { 'FAILED' }))
}
$failures = [System.Collections.Generic.List[string]]::new()
foreach ($result in $results | Where-Object { -not $_.Passed }) {
    $failures.Add("$($result.Name) coverage is under its floor.")
}

# Gaps per source file, keyed by the path under src/OmniEurope.Mail/ so that local and CI reports agree. A line is
# counted once even when several classes (nested or compiler-generated) report it.
$lines = @{}
foreach ($class in @($coverage.packages.package.classes.class)) {
    $path = ([string]$class.filename).Replace('\', '/')
    if ($path -match 'src/OmniEurope\.Mail/(.+)$') { $path = $Matches[1] }
    foreach ($line in @($class.lines.line)) {
        $key = "$path|$($line.number)"
        $missedBranches = 0
        if ([string]$line.'condition-coverage' -match '\((\d+)/(\d+)\)') { $missedBranches = [int]$Matches[2] - [int]$Matches[1] }
        $entry = $lines[$key]
        if ($null -eq $entry) {
            $lines[$key] = [pscustomobject]@{ File = $path; Run = [long]$line.hits -gt 0; MissedBranches = $missedBranches }
        } else {
            $entry.Run = $entry.Run -or ([long]$line.hits -gt 0)
            $entry.MissedBranches = [Math]::Min($entry.MissedBranches, $missedBranches)
        }
    }
}
$gaps = @{}
foreach ($group in $lines.Values | Group-Object File) {
    $gaps[$group.Name] = [pscustomobject]@{
        Lines = @($group.Group | Where-Object { -not $_.Run }).Count
        Branches = ($group.Group | Measure-Object MissedBranches -Sum).Sum
    }
}

$exceptions = @()
if (Test-Path -LiteralPath $ExceptionsPath) {
    $exceptions = @((Get-Content -LiteralPath $ExceptionsPath -Raw | ConvertFrom-Json).exceptions)
}
$admitted = @{}
foreach ($exception in $exceptions) {
    if ([string]::IsNullOrWhiteSpace($exception.reason)) { $failures.Add("The coverage exception of $($exception.file) gives no reason.") }
    $admitted[[string]$exception.file] = $exception
}

foreach ($file in $gaps.Keys | Sort-Object) {
    $gap = $gaps[$file]
    $exception = $admitted[$file]
    if ($null -eq $exception) {
        if ($gap.Lines -gt 0 -or $gap.Branches -gt 0) {
            $failures.Add("$file leaves $($gap.Lines) line(s) and $($gap.Branches) branch outcome(s) unrun: cover them, or record an exception with its reason.")
        }
    } elseif ($gap.Lines -gt [int]$exception.lines -or $gap.Branches -gt [int]$exception.branches) {
        $failures.Add("$file leaves $($gap.Lines) line(s) and $($gap.Branches) branch outcome(s) unrun, its exception admits at most $($exception.lines) and $($exception.branches): cover the new gaps.")
    } elseif ($gap.Lines -eq 0 -and $gap.Branches -eq 0) {
        $failures.Add("$file is now fully covered: remove its coverage exception.")
    }
}
foreach ($file in $admitted.Keys | Where-Object { -not $gaps.ContainsKey($_) }) {
    $failures.Add("The coverage exception of $file names no file of the report: remove it.")
}

if ($failures.Count -gt 0) {
    Write-Host ("Coverage gate failed ($($failures.Count)):`n  " + ($failures -join "`n  ")) -ForegroundColor Red
    exit 1
}
Write-Host ("Coverage gate passed: {0} source files, each fully covered outside the {1} justified exception(s)." -f $gaps.Count, $exceptions.Count)
exit 0

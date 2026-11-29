# Provenance gate: the packages in -PackageDirectory are the ones the expected CI run validated for the expected
# commit. Reads the provenance.json written by scripts/write-package-provenance.ps1 and requires the repository,
# the commit, the workflow, the run id and attempt to match, the package list to be exactly the files present,
# and the SHA-256 of each file to be the recorded one.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackageDirectory,
    [Parameter(Mandatory = $true)][string]$ExpectedRepository,
    [Parameter(Mandatory = $true)][string]$ExpectedCommit,
    [Parameter(Mandatory = $true)][long]$ExpectedRunId,
    [Parameter(Mandatory = $true)][long]$ExpectedRunAttempt,
    [string]$ExpectedWorkflow = 'CI'
)

$ErrorActionPreference = 'Stop'
$directory = (Resolve-Path -LiteralPath $PackageDirectory).Path
$path = Join-Path $directory 'provenance.json'
if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Package provenance is missing: $path" }

$provenance = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
if ($provenance.schemaVersion -ne 1) { throw "Unsupported provenance schema: $($provenance.schemaVersion)" }
if ([string]$provenance.repository -cne $ExpectedRepository) { throw "Provenance repository mismatch: expected $ExpectedRepository, found $($provenance.repository)." }
if ([string]$provenance.commit -cne $ExpectedCommit) { throw "Provenance commit mismatch: expected $ExpectedCommit, found $($provenance.commit)." }
if ([string]$provenance.workflow -cne $ExpectedWorkflow) { throw "Provenance workflow mismatch: expected $ExpectedWorkflow, found $($provenance.workflow)." }
if ([long]$provenance.runId -ne $ExpectedRunId) { throw "Provenance run id mismatch: expected $ExpectedRunId, found $($provenance.runId)." }
if ([long]$provenance.runAttempt -ne $ExpectedRunAttempt) { throw "Provenance run attempt mismatch: expected $ExpectedRunAttempt, found $($provenance.runAttempt)." }

$entries = @($provenance.packages | Where-Object { $_ })
$recorded = @($entries | ForEach-Object { [string]$_.name } | Sort-Object)
$present = @(Get-ChildItem -LiteralPath $directory -File | Where-Object Name -Match '\.(nupkg|snupkg)$' | ForEach-Object Name | Sort-Object)
if ($entries.Count -ne 2 -or (Compare-Object $recorded $present -CaseSensitive)) {
    throw "The provenance lists $($recorded -join ', '); the directory holds $($present -join ', ')."
}
foreach ($entry in $entries) {
    $name = [string]$entry.name
    if ([IO.Path]::GetFileName($name) -cne $name) { throw "Unsafe provenance package name: $name" }
    if ([string]$entry.sha256 -cnotmatch '^[0-9a-f]{64}$') { throw "Invalid provenance hash for $name." }
    $actual = (Get-FileHash -LiteralPath (Join-Path $directory $name) -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -cne [string]$entry.sha256) { throw "Package hash mismatch for ${name}: recorded $($entry.sha256), found $actual." }
}

Write-Host "Package provenance passed: $($recorded -join ', ') from $ExpectedRepository commit $ExpectedCommit, $ExpectedWorkflow run $ExpectedRunId attempt $ExpectedRunAttempt."

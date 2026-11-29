# Writes provenance.json next to the packages CI validated: the repository, the commit, the workflow, the run and
# its attempt, and the SHA-256 of the package and of its symbol package. The publish workflow checks it with
# scripts/package-provenance-gate.ps1 before anything leaves for NuGet.org.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackageDirectory,
    [Parameter(Mandatory = $true)][string]$Repository,
    [Parameter(Mandatory = $true)][string]$Commit,
    [Parameter(Mandatory = $true)][long]$RunId,
    [Parameter(Mandatory = $true)][long]$RunAttempt,
    [string]$Workflow = 'CI'
)

$ErrorActionPreference = 'Stop'
$directory = (Resolve-Path -LiteralPath $PackageDirectory).Path
if ($Repository -cnotmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw "Invalid repository: $Repository" }
if ($Commit -cnotmatch '^[0-9a-f]{40}$') { throw "Invalid commit SHA: $Commit" }
if ($RunId -le 0 -or $RunAttempt -le 0) { throw 'The run id and the run attempt must be positive.' }
$packages = @(Get-ChildItem -LiteralPath $directory -File | Where-Object Name -Match '\.(nupkg|snupkg)$' | Sort-Object Name)
if (@($packages | Where-Object Extension -eq '.nupkg').Count -ne 1 -or @($packages | Where-Object Extension -eq '.snupkg').Count -ne 1) {
    throw "Expected one package and one symbol package in $directory, found: $(@($packages.Name) -join ', ')."
}

$provenance = [ordered]@{
    schemaVersion = 1
    repository    = $Repository
    commit        = $Commit
    workflow      = $Workflow
    runId         = $RunId
    runAttempt    = $RunAttempt
    packages      = @($packages | ForEach-Object {
            [ordered]@{ name = $_.Name; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
        })
}
$provenance | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $directory 'provenance.json') -Encoding utf8
Write-Host "Provenance written for $Repository commit $Commit, $Workflow run $RunId attempt ${RunAttempt}: $(@($packages.Name) -join ', ')."

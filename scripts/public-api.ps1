# Public API guard: fails when the public surface of the package differs from docs/public-api.txt.
#
# The package ships lib/net10.0 and lib/net11.0 with one public surface: the guard tool is built once per target
# framework, each build loads the library of its own framework, and both must equal the one baseline.
# -Update writes the baseline from net11.0, then checks net10.0 against it, so a surface that differs between the
# two frameworks fails instead of being recorded. -NoBuild reuses binaries already built (CI builds the solution
# first).

[CmdletBinding()]
param(
    [switch]$Update,
    [switch]$NoBuild,
    [string]$BaselinePath = (Join-Path $PSScriptRoot '..\docs\public-api.txt'),
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot '..\tools\PublicApiGuard\PublicApiGuard.csproj'
$baseline = [IO.Path]::GetFullPath($BaselinePath)
$frameworks = @('net11.0', 'net10.0')

foreach ($framework in $frameworks) {
    if (-not $NoBuild) {
        & dotnet build $project --configuration $Configuration --framework $framework --nologo --verbosity quiet
        if ($LASTEXITCODE -ne 0) {
            throw "Building the public API guard for $framework failed."
        }
    }

    $tool = Join-Path $PSScriptRoot "..\tools\PublicApiGuard\bin\$Configuration\$framework\PublicApiGuard.dll"
    if (-not (Test-Path -LiteralPath $tool)) {
        throw "Public API guard binary for $framework is missing: build OmniEurope.Mail.slnx in $Configuration first."
    }
}

foreach ($framework in $frameworks) {
    $tool = Join-Path $PSScriptRoot "..\tools\PublicApiGuard\bin\$Configuration\$framework\PublicApiGuard.dll"
    $arguments = @($tool, '--baseline', $baseline)
    if ($Update -and $framework -eq $frameworks[0]) {
        $arguments += '--update'
    }

    Write-Host "Public API of lib/${framework}:"
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Public API guard failed for lib/$framework."
        exit $LASTEXITCODE
    }
}

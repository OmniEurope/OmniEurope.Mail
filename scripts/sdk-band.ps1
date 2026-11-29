[CmdletBinding()]
param(
    # The global.json to check; the repository's own by default.
    [string]$GlobalJsonPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'global.json'),
    # The resolved SDK version; `dotnet --version` by default.
    [string]$SdkVersion
)

# global.json declares an SDK floor with rollForward latestFeature. The resolved SDK must be on the same
# major.minor line and at least the floor: any later feature band or patch of that line is accepted.
$ErrorActionPreference = 'Stop'

$sdk = (Get-Content -LiteralPath $GlobalJsonPath -Raw | ConvertFrom-Json).sdk
if ($null -eq $sdk -or [string]::IsNullOrWhiteSpace([string]$sdk.version)) {
    throw "$GlobalJsonPath declares no sdk.version floor."
}
if ([string]$sdk.rollForward -ne 'latestFeature') {
    throw "global.json must declare rollForward latestFeature over its SDK floor, found '$($sdk.rollForward)'."
}
$floor = [version][string]$sdk.version

if ([string]::IsNullOrWhiteSpace($SdkVersion)) {
    $SdkVersion = (dotnet --version)
    if ($LASTEXITCODE -ne 0) { throw 'dotnet --version failed: no SDK resolves for global.json.' }
}
$parsed = $null
if (-not [version]::TryParse(([string]$SdkVersion).Trim(), [ref]$parsed)) {
    throw "The resolved SDK '$SdkVersion' is not a stable version (a preview SDK is refused)."
}
$actual = $parsed

if ($actual.Major -ne $floor.Major -or $actual.Minor -ne $floor.Minor) {
    throw "SDK $actual is outside the $($floor.Major).$($floor.Minor) line declared by global.json ($floor)."
}
if ($actual -lt $floor) {
    throw "SDK $actual is below the floor declared by global.json ($floor)."
}

Write-Host "SDK $actual satisfies the floor declared by global.json ($floor, latestFeature)."

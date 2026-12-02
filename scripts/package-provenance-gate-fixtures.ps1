# Proves the provenance gate both ways: a directory whose provenance.json was written for the expected run passes,
# and each copy holding exactly one fault (a changed package byte, an extra package, another commit, another run
# attempt, no provenance at all) is rejected for that fault.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][string]$SymbolPackagePath
)

$ErrorActionPreference = 'Stop'

$writer = Join-Path $PSScriptRoot 'write-package-provenance.ps1'
$gate = Join-Path $PSScriptRoot 'package-provenance-gate.ps1'
$package = (Resolve-Path -LiteralPath $PackagePath).Path
$symbols = (Resolve-Path -LiteralPath $SymbolPackagePath).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ('package-provenance-fixtures-' + [Guid]::NewGuid().ToString('N'))
$expected = @{
    ExpectedRepository = 'example/OmniEurope.Mail'
    ExpectedCommit     = '0123456789abcdef0123456789abcdef01234567'
    ExpectedRunId      = 1000
    ExpectedRunAttempt = 2
}

# A copy of the two packages with a provenance.json written for the expected run, then changed by $Change, which
# receives the fixture directory.
function New-Fixture([string]$Name, [scriptblock]$Change) {
    $directory = Join-Path $work $Name
    New-Item -ItemType Directory -Path $directory | Out-Null
    Copy-Item -LiteralPath $package, $symbols -Destination $directory
    & $writer -PackageDirectory $directory -Repository $expected.ExpectedRepository -Commit $expected.ExpectedCommit `
        -RunId $expected.ExpectedRunId -RunAttempt $expected.ExpectedRunAttempt 6>$null | Out-Null
    if ($Change) { & $Change $directory }
    return $directory
}

# Runs the gate and returns the exception message, or $null when the gate accepted the directory.
function Invoke-Gate([string]$Directory, [hashtable]$Overrides = @{}) {
    $arguments = $expected.Clone()
    foreach ($key in $Overrides.Keys) { $arguments[$key] = $Overrides[$key] }
    try {
        & $gate -PackageDirectory $Directory @arguments 6>$null | Out-Null
        return $null
    } catch {
        return $_.Exception.Message
    }
}

New-Item -ItemType Directory -Path $work | Out-Null
try {
    $baseline = Invoke-Gate (New-Fixture 'pass' $null)
    if ($null -ne $baseline) { throw "The provenance gate rejected the packages of the expected run: $baseline" }
    Write-Host 'The packages of the expected run pass the provenance gate.'

    $cases = @(
        @{ Name = 'a changed package byte'; Expected = '^Package hash mismatch for .+\.nupkg'; Change = {
                param($d)
                $file = @(Get-ChildItem -LiteralPath $d -Filter '*.nupkg')[0].FullName
                $bytes = [IO.File]::ReadAllBytes($file)
                $bytes[$bytes.Length - 1] = $bytes[$bytes.Length - 1] -bxor 0xFF
                [IO.File]::WriteAllBytes($file, $bytes) } },
        @{ Name = 'an extra package'; Expected = 'the directory holds .*Extra\.1\.0\.0\.nupkg'; Change = {
                param($d) Copy-Item -LiteralPath $package -Destination (Join-Path $d 'Extra.1.0.0.nupkg') } },
        @{ Name = 'no provenance'; Expected = '^Package provenance is missing'; Change = {
                param($d) Remove-Item -LiteralPath (Join-Path $d 'provenance.json') } },
        @{ Name = 'another commit'; Expected = '^Provenance commit mismatch'; Overrides = @{ ExpectedCommit = 'fedcba9876543210fedcba9876543210fedcba98' } },
        @{ Name = 'another run attempt'; Expected = '^Provenance run attempt mismatch'; Overrides = @{ ExpectedRunAttempt = 3 } }
    )
    $index = 0
    foreach ($case in $cases) {
        $index++
        $directory = New-Fixture "fixture-$index" $case.Change
        $overrides = if ($case.Overrides) { $case.Overrides } else { @{} }
        $message = Invoke-Gate $directory $overrides
        if ($null -eq $message) { throw "The provenance gate accepted $($case.Name)." }
        if ($message -cnotmatch $case.Expected) { throw "The provenance gate rejected $($case.Name) for another reason: $message" }
        Write-Host "Rejected, $($case.Name): $message"
    }
    Write-Host "Provenance gate fixtures passed: the expected run accepted, $($cases.Count) faulty copies rejected."
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}

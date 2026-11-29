# Deterministic pack: packs the same Release build a second time, into a fresh folder, and requires the .nupkg
# and the .snupkg to be byte for byte identical to the first ones. Deterministic (Directory.Build.props) and the
# DeterministicTimestamp the library project takes from the HEAD commit time leave nothing that depends on the
# time of the pack.

[CmdletBinding()]
param(
    # The packages already packed from the Release build (artifacts/packages in CI).
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][string]$SymbolPackagePath
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot 'src/OmniEurope.Mail/OmniEurope.Mail.csproj'
$second = Join-Path ([IO.Path]::GetTempPath()) ('deterministic-pack-' + [Guid]::NewGuid().ToString('N'))
try {
    # Two packs within the two-second resolution of ZIP times could match by chance on a time-stamped archive:
    # waiting past it rules that out.
    Start-Sleep -Seconds 3
    dotnet pack $project --configuration Release --no-build --no-restore --output $second --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw "The second pack failed (exit $LASTEXITCODE)." }

    foreach ($first in @($PackagePath, $SymbolPackagePath)) {
        $name = Split-Path -Leaf $first
        $other = Join-Path $second $name
        if (-not (Test-Path -LiteralPath $other)) { throw "The second pack produced no $name." }
        $firstHash = (Get-FileHash -LiteralPath $first -Algorithm SHA256).Hash
        $otherHash = (Get-FileHash -LiteralPath $other -Algorithm SHA256).Hash
        if ($firstHash -ne $otherHash) {
            throw "$name differs between two packs of the same build: $firstHash then $otherHash."
        }
        Write-Host "$name is identical over two packs: SHA-256 $firstHash"
    }
}
finally {
    if (Test-Path -LiteralPath $second) { Remove-Item -LiteralPath $second -Recurse -Force }
}

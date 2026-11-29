# Proves the package gate both ways: the real package passes, and each contaminated copy of it, holding exactly
# one fault, is rejected for that fault.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][string]$SymbolPackagePath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$gate = Join-Path $PSScriptRoot 'package-gate.ps1'
$package = (Resolve-Path -LiteralPath $PackagePath).Path
$symbols = (Resolve-Path -LiteralPath $SymbolPackagePath).Path
$pwsh = (Get-Process -Id $PID).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ('package-gate-fixtures-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null

# Runs the gate in a child process and returns its exit code and the raw exception message: the console error
# view wraps a long message at the host width, which would split the text the fixture looks for.
function Invoke-Gate([string]$Package, [string]$Symbols) {
    $command = "try { & '$gate' -PackagePath '$Package' -SymbolPackagePath '$Symbols' } catch { [Console]::Error.WriteLine(`$_.Exception.Message); exit 1 }"
    $output = & $pwsh -NoProfile -Command $command 2>&1
    $code = $LASTEXITCODE
    # A rejected fixture is the expected outcome: its exit code must not become the exit code of the CI step,
    # which ends with "exit $LASTEXITCODE".
    $global:LASTEXITCODE = 0
    return [pscustomobject]@{ Code = $code; Output = ($output | ForEach-Object { "$_" }) -join "`n" }
}

# A copy of the package (or of the symbol package) changed by $Change, which receives the open archive.
function New-Fixture([string]$Name, [string]$Source, [scriptblock]$Change) {
    $path = Join-Path $work $Name
    Copy-Item -LiteralPath $Source -Destination $path
    $archive = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Update)
    try { & $Change $archive } finally { $archive.Dispose() }
    return $path
}

function Set-EntryText([IO.Compression.ZipArchive]$Archive, [string]$Name, [string]$Text) {
    $old = $Archive.GetEntry($Name)
    if ($null -ne $old) { $old.Delete() }
    $writer = [IO.StreamWriter]::new($Archive.CreateEntry($Name).Open(), [Text.UTF8Encoding]::new($false))
    try { $writer.Write($Text) } finally { $writer.Dispose() }
}

function Get-EntryText([IO.Compression.ZipArchive]$Archive, [string]$Name) {
    $reader = [IO.StreamReader]::new($Archive.GetEntry($Name).Open())
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}

# Replaces the first match of $Pattern in the nuspec, failing when the package under test has no such text.
function Edit-Nuspec([IO.Compression.ZipArchive]$Archive, [string]$Pattern, [string]$Replacement) {
    $name = @($Archive.Entries | Where-Object { $_.FullName -cmatch '^[^/]+\.nuspec$' })[0].FullName
    $text = Get-EntryText $Archive $name
    $edited = [regex]::new($Pattern).Replace($text, $Replacement, 1)
    if ($edited -ceq $text) { throw "The nuspec of the package under test has no text matching $Pattern." }
    Set-EntryText $Archive $name $edited
}

try {
    $baseline = Invoke-Gate $package $symbols
    if ($baseline.Code -ne 0) { throw "The package gate rejected the real package: $($baseline.Output)" }
    Write-Host 'The real package passes the package gate.'

    $cases = @(
        @{ Name = 'an extra file'; Expected = 'unexpected files: lib/net10\.0/payload\.pdb'; Package = {
                param($a) Set-EntryText $a 'lib/net10.0/payload.pdb' 'BSJB' } },
        @{ Name = 'a missing documentation file'; Expected = 'Package entry missing: lib/net11\.0/OmniEurope\.Mail\.xml'; Package = {
                param($a) $a.GetEntry('lib/net11.0/OmniEurope.Mail.xml').Delete() } },
        @{ Name = 'an extra target framework folder'; Expected = 'unexpected files: lib/net9\.0/OmniEurope\.Mail\.dll'; Package = {
                param($a) Set-EntryText $a 'lib/net9.0/OmniEurope.Mail.dll' 'MZ' } },
        @{ Name = 'another licence'; Expected = 'not the expression EUPL-1\.2'; Package = {
                param($a) Edit-Nuspec $a '>EUPL-1\.2</license>' '>MIT</license>' } },
        @{ Name = 'no repository commit'; Expected = 'names no commit'; Package = {
                param($a) Edit-Nuspec $a ' commit="[0-9a-f]{40}"' '' } },
        @{ Name = 'a framework reference'; Expected = 'reference no shared framework'; Package = {
                param($a) Edit-Nuspec $a '</dependencies>' '</dependencies><frameworkReferences><group targetFramework="net10.0"><frameworkReference name="Microsoft.AspNetCore.App" /></group></frameworkReferences>' } },
        @{ Name = 'an 11.0 dependency in the net10.0 group'; Expected = 'for net10\.0 is 11\.0\.0, the central version is 10\.0\.'; Package = {
                param($a) Edit-Nuspec $a '(?s)(?<=<group targetFramework="net10\.0">(?:(?!</group>).)*?)version="10\.0\.\d+"' 'version="11.0.0"' } },
        @{ Name = 'an unexpected dependency'; Expected = 'Unexpected dependencies for net11\.0: Newtonsoft\.Json'; Package = {
                param($a) Edit-Nuspec $a '(?<=<group targetFramework="net11\.0">)' '<dependency id="Newtonsoft.Json" version="13.0.3" />' } },
        @{ Name = 'another version'; Expected = 'Package version mismatch'; Package = {
                param($a) Edit-Nuspec $a '<version>[^<]+</version>' '<version>0.0.1</version>' } },
        @{ Name = 'a symbol package without the net11.0 pdb'; Expected = 'Symbol package entry missing: lib/net11\.0/OmniEurope\.Mail\.pdb'; Symbols = {
                param($a) $a.GetEntry('lib/net11.0/OmniEurope.Mail.pdb').Delete() } }
    )
    $index = 0
    foreach ($case in $cases) {
        $index++
        $fixturePackage = if ($case.Package) { New-Fixture "fixture-$index.nupkg" $package $case.Package } else { $package }
        $fixtureSymbols = if ($case.Symbols) { New-Fixture "fixture-$index.snupkg" $symbols $case.Symbols } else { $symbols }
        $result = Invoke-Gate $fixturePackage $fixtureSymbols
        if ($result.Code -eq 0) { throw "The package gate accepted a package with $($case.Name)." }
        if ($result.Output -notmatch $case.Expected) {
            throw "The package with $($case.Name) was rejected for another reason: $($result.Output)"
        }
        Write-Host "Rejected, $($case.Name): $(($result.Output -split "`n")[0])"
    }
    Write-Host "Package gate fixtures passed: the real package accepted, $($cases.Count) contaminated copies rejected."
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}

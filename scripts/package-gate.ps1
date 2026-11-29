# Package gate: what a consumer receives from NuGet, checked against the library project.
#
# The expectations are read from MSBuild, never repeated here: the package id, the version, the repository URL
# and the target frameworks of src/OmniEurope.Mail/OmniEurope.Mail.csproj, and for each target framework its
# PackageReference items at the central version Directory.Packages.props gives that framework. A reference the
# target framework itself provides (a PrunePackageReference of the SDK at that version or above) is pruned from
# the package by NuGet and must therefore be absent from that group.
#
# The package must hold exactly: its nuspec, the README, lib/<tfm>/<id>.dll and <id>.xml for each target
# framework, and the OPC files NuGet writes. Its nuspec carries the EUPL-1.2 licence expression, the README, the
# repository (git, URL, commit), one dependency group per target framework and no framework reference. The
# symbol package holds lib/<tfm>/<id>.pdb for each target framework and nothing else.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][string]$SymbolPackagePath,
    # Defaults to the Version of the library project (src/Directory.Build.props); a leading 'v' is ignored.
    [string]$ExpectedVersion
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot 'src/OmniEurope.Mail/OmniEurope.Mail.csproj'

function Invoke-MSBuildQuery([string[]]$Arguments) {
    $output = & dotnet msbuild $project -nologo @Arguments
    if ($LASTEXITCODE -ne 0) { throw "MSBuild could not evaluate the library project: $($output -join ' ')" }
    return ($output -join "`n") | ConvertFrom-Json
}

function Read-EntryText([IO.Compression.ZipArchive]$Archive, [string]$Name) {
    $entry = $Archive.GetEntry($Name)
    if ($null -eq $entry) { throw "Package entry missing: $Name" }
    $reader = [IO.StreamReader]::new($entry.Open(), [Text.Encoding]::UTF8, $true)
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}

# The files NuGet adds to every package (Open Packaging Conventions).
function Test-PackagingEntry([string]$Name) {
    return $Name -ceq '[Content_Types].xml' -or $Name -ceq '_rels/.rels' -or
        $Name -cmatch '^package/services/metadata/core-properties/[^/]+\.psmdcp$'
}

$properties = (Invoke-MSBuildQuery @('-getProperty:TargetFrameworks', '-getProperty:Version', '-getProperty:PackageId',
        '-getProperty:RepositoryUrl', '-getProperty:PackageProjectUrl')).Properties
$id = [string]$properties.PackageId
$frameworks = @(([string]$properties.TargetFrameworks).Split(';', [StringSplitOptions]::RemoveEmptyEntries) | ForEach-Object { $_.Trim() })
if (-not $id -or $frameworks.Count -eq 0) { throw 'The library project declares no PackageId or no TargetFrameworks.' }
$version = if ($ExpectedVersion) { $ExpectedVersion.TrimStart('v') } else { [string]$properties.Version }

# Target framework -> dependency id -> version expected in its nuspec group.
$expectedGroups = [ordered]@{}
foreach ($framework in $frameworks) {
    $items = (Invoke-MSBuildQuery @("-p:TargetFramework=$framework", '-t:AddPrunePackageReferences',
            '-getItem:PackageReference', '-getItem:PackageVersion', '-getItem:PrunePackageReference')).Items
    $central = @{}
    foreach ($row in @($items.PackageVersion | Where-Object { $_ })) {
        if ($central.ContainsKey([string]$row.Identity)) { throw "Directory.Packages.props gives $($row.Identity) two versions for $framework." }
        $central[[string]$row.Identity] = [string]$row.Version
    }
    $pruned = @{}
    foreach ($row in @($items.PrunePackageReference | Where-Object { $_ })) { $pruned[[string]$row.Identity] = [string]$row.Version }
    $expected = [ordered]@{}
    foreach ($reference in @($items.PackageReference | Where-Object { $_ })) {
        $dependency = [string]$reference.Identity
        if (-not $central.ContainsKey($dependency)) { throw "Directory.Packages.props has no version of $dependency for $framework." }
        $centralVersion = $central[$dependency]
        if ($pruned.ContainsKey($dependency) -and [version]$pruned[$dependency] -ge [version]$centralVersion) { continue }
        $expected[$dependency] = $centralVersion
    }
    $expectedGroups[$framework] = $expected
}

$resolvedPackage = (Resolve-Path -LiteralPath $PackagePath).Path
$archive = [IO.Compression.ZipFile]::OpenRead($resolvedPackage)
try {
    $entries = @($archive.Entries | ForEach-Object FullName | Where-Object { -not $_.EndsWith('/') })
    $required = @("$id.nuspec", 'README.md') + @($frameworks | ForEach-Object { "lib/$_/$id.dll", "lib/$_/$id.xml" })
    foreach ($file in $required) {
        if ($entries -cnotcontains $file) { throw "Package entry missing: $file" }
    }
    $unexpected = @($entries | Where-Object { $required -cnotcontains $_ -and -not (Test-PackagingEntry $_) })
    if ($unexpected.Count -gt 0) { throw "Package carries unexpected files: $($unexpected -join ', ')" }
    $libFolders = @($entries | Where-Object { $_ -cmatch '^lib/' } | ForEach-Object { ($_ -split '/')[1] } | Sort-Object -Unique)
    if (Compare-Object @($frameworks | Sort-Object) $libFolders -CaseSensitive) {
        throw "Package lib folders ($($libFolders -join ', ')) differ from the target frameworks ($($frameworks -join ', '))."
    }
    [xml]$nuspec = Read-EntryText $archive "$id.nuspec"
} finally {
    $archive.Dispose()
}

$metadata = $nuspec.package.metadata
if ([string]$metadata.id -cne $id) { throw "Package id mismatch: expected $id, found $($metadata.id)." }
if ([string]$metadata.version -cne $version) { throw "Package version mismatch: expected $version, found $($metadata.version)." }
$license = $metadata.license
if ($null -eq $license -or [string]$license.type -cne 'expression' -or [string]$license.InnerText -cne 'EUPL-1.2') {
    throw 'The package licence is not the expression EUPL-1.2.'
}
if ([string]$metadata.readme -cne 'README.md') { throw "The package readme is '$($metadata.readme)', not README.md." }
$repository = $metadata.repository
if ($null -eq $repository -or [string]$repository.type -cne 'git' -or [string]$repository.url -cne [string]$properties.RepositoryUrl) {
    throw "The package repository is not git at $($properties.RepositoryUrl)."
}
if ([string]$repository.commit -cnotmatch '^[0-9a-f]{40}$') { throw "The package repository names no commit: '$($repository.commit)'." }
if ([string]$metadata.projectUrl -cne [string]$properties.PackageProjectUrl) { throw "The package project URL is '$($metadata.projectUrl)'." }

$frameworkReferences = @($nuspec.SelectNodes("//*[local-name()='frameworkReference' or local-name()='frameworkAssembly']"))
if ($frameworkReferences.Count -gt 0) {
    throw "The package must reference no shared framework: $(@($frameworkReferences | ForEach-Object { [string]$_.name + [string]$_.assemblyName }) -join ', ')"
}
if (@($nuspec.SelectNodes("//*[local-name()='dependencies']/*[local-name()='dependency']")).Count -gt 0) {
    throw 'The package declares dependencies outside a target framework group.'
}
$groups = @($nuspec.SelectNodes("//*[local-name()='dependencies']/*[local-name()='group']"))
$groupFrameworks = @($groups | ForEach-Object { [string]$_.targetFramework } | Sort-Object)
if ($groups.Count -ne $frameworks.Count -or (Compare-Object @($frameworks | Sort-Object) $groupFrameworks -CaseSensitive)) {
    throw "Dependency groups ($($groupFrameworks -join ', ')) differ from the target frameworks ($($frameworks -join ', '))."
}
$summary = foreach ($framework in $frameworks) {
    $group = @($groups | Where-Object { [string]$_.targetFramework -ceq $framework })[0]
    $actual = [ordered]@{}
    foreach ($dependency in @($group.SelectNodes("*[local-name()='dependency']"))) {
        if ($actual.Contains([string]$dependency.id)) { throw "Dependency $($dependency.id) is declared twice for $framework." }
        $actual[[string]$dependency.id] = [string]$dependency.version
    }
    $expected = $expectedGroups[$framework]
    foreach ($dependency in $expected.Keys) {
        if (-not $actual.Contains($dependency)) { throw "Dependency $dependency $($expected[$dependency]) is missing for $framework." }
        if ($actual[$dependency] -cne $expected[$dependency]) {
            throw "Dependency $dependency for $framework is $($actual[$dependency]), the central version is $($expected[$dependency])."
        }
    }
    $extra = @($actual.Keys | Where-Object { -not $expected.Contains($_) })
    if ($extra.Count -gt 0) { throw "Unexpected dependencies for ${framework}: $($extra -join ', ')" }
    "$framework ($(@($expected.Keys | ForEach-Object { "$_ $($expected[$_])" }) -join ', '))"
}

$resolvedSymbols = (Resolve-Path -LiteralPath $SymbolPackagePath).Path
$symbols = [IO.Compression.ZipFile]::OpenRead($resolvedSymbols)
try {
    $symbolEntries = @($symbols.Entries | ForEach-Object FullName | Where-Object { -not $_.EndsWith('/') })
    $requiredSymbols = @("$id.nuspec") + @($frameworks | ForEach-Object { "lib/$_/$id.pdb" })
    foreach ($file in $requiredSymbols) {
        if ($symbolEntries -cnotcontains $file) { throw "Symbol package entry missing: $file" }
    }
    $unexpectedSymbols = @($symbolEntries | Where-Object { $requiredSymbols -cnotcontains $_ -and -not (Test-PackagingEntry $_) })
    if ($unexpectedSymbols.Count -gt 0) { throw "Symbol package carries unexpected files: $($unexpectedSymbols -join ', ')" }
    [xml]$symbolNuspec = Read-EntryText $symbols "$id.nuspec"
} finally {
    $symbols.Dispose()
}
$symbolMetadata = $symbolNuspec.package.metadata
if ([string]$symbolMetadata.id -cne $id -or [string]$symbolMetadata.version -cne $version) {
    throw "The symbol package is $($symbolMetadata.id) $($symbolMetadata.version), not $id $version."
}

Write-Host "Package gate passed: $id $version, lib $($frameworks -join ' + ') with documentation, README, EUPL-1.2, repository commit $($repository.commit)."
Write-Host "Dependencies: $($summary -join '; ')."
Write-Host "Symbols: $(@($frameworks | ForEach-Object { "lib/$_/$id.pdb" }) -join ', ')."

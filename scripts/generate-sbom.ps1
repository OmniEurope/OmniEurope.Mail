<#
.SYNOPSIS
    Generates the CycloneDX SBOM, the third-party package registry and NOTICE.md from the committed lock files.
.DESCRIPTION
    Reads every packages.lock.json of the repository and the nuspec of each resolved package in the global
    NuGet folder. Packages in the runtime closure of the shipped library are recorded with the scope
    "shipped"; every other locked package (tests, tools) with the scope "development". The output carries no
    timestamp and no local path, and is sorted, so two runs on the same lock files are byte-identical.
    Writes docs/sbom.cdx.json, docs/third-party-packages.json, NOTICE.md and, for a package that ships its
    licence as a file, a copy of that file under docs/third-party-licenses/.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'sbom-inventory.ps1')
$repoRoot = Split-Path -Parent $PSScriptRoot
$docsRoot = Join-Path $repoRoot 'docs'
$licenseRoot = Join-Path $docsRoot 'third-party-licenses'

function Get-GlobalPackagesFolder {
    if ($env:NUGET_PACKAGES) { return $env:NUGET_PACKAGES }
    $listed = @(& dotnet nuget locals global-packages --list)
    if ($LASTEXITCODE -eq 0) {
        $line = @($listed | Where-Object { $_ -match '^global-packages:\s*(.+)$' })
        if ($line.Count -gt 0 -and ($line[0] -match '^global-packages:\s*(.+)$')) { return $Matches[1].Trim() }
    }
    # USERPROFILE only exists on Windows; GetFolderPath resolves to HOME elsewhere.
    $userProfile = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
    if ([string]::IsNullOrWhiteSpace($userProfile)) {
        throw 'Cannot locate the global NuGet package folder: neither NUGET_PACKAGES nor the user profile is set.'
    }
    return (Join-Path $userProfile '.nuget/packages')
}

$packageRoot = Get-GlobalPackagesFolder
$root = Get-SbomRootComponent $repoRoot
$inventory = Get-SbomInventory $repoRoot
$expectedLicenseFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$registry = [Collections.Generic.List[object]]::new()
$components = [Collections.Generic.List[object]]::new()

foreach ($package in $inventory.Packages) {
    $packageDirectory = Join-Path $packageRoot ($package.Id.ToLowerInvariant() + '/' + $package.Version.ToLowerInvariant())
    $nuspecPath = Join-Path $packageDirectory ($package.Id.ToLowerInvariant() + '.nuspec')
    if (-not (Test-Path -LiteralPath $nuspecPath -PathType Leaf)) {
        throw "NuGet metadata is missing for $($package.Id) $($package.Version): run dotnet restore first."
    }

    [xml]$nuspec = Get-Content -LiteralPath $nuspecPath -Raw
    $metadata = $nuspec.package.metadata
    $licenseNode = $metadata.license
    $licenseUrl = $null
    $localLicense = $null
    $localLicenseHash = $null
    if ($null -ne $licenseNode -and -not [string]::IsNullOrWhiteSpace([string]$licenseNode.InnerText)) {
        $licenseKind = [string]$licenseNode.type
        $licenseValue = ([string]$licenseNode.InnerText).Trim()
        if ($licenseKind -eq 'file') {
            $canonicalDirectory = [IO.Path]::GetFullPath($packageDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
            $sourceLicense = [IO.Path]::GetFullPath((Join-Path $packageDirectory $licenseValue))
            if (-not $sourceLicense.StartsWith($canonicalDirectory, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Declared licence file escapes the package directory for $($package.Id) $($package.Version): $licenseValue"
            }
            if (-not (Test-Path -LiteralPath $sourceLicense -PathType Leaf)) {
                throw "Declared licence file is missing for $($package.Id) $($package.Version): $licenseValue"
            }
            New-Item -ItemType Directory -Path $licenseRoot -Force | Out-Null
            $safeId = $package.Id -replace '[^A-Za-z0-9._-]', '_'
            $safeVersion = $package.Version -replace '[^A-Za-z0-9._-]', '_'
            $safeName = [IO.Path]::GetFileName($licenseValue) -replace '[^A-Za-z0-9._-]', '_'
            $targetName = "$safeId--$safeVersion--$safeName"
            $targetLicense = Join-Path $licenseRoot $targetName
            Copy-Item -LiteralPath $sourceLicense -Destination $targetLicense -Force
            # NuGet extracts package content with the executable bit on Unix and Copy-Item keeps it; git tracks
            # that bit, so the mode of these licence texts is forced back to a plain file.
            if (-not $IsWindows) {
                [IO.File]::SetUnixFileMode($targetLicense, [IO.UnixFileMode]'UserRead,UserWrite,GroupRead,OtherRead')
            }
            [void]$expectedLicenseFiles.Add($targetName)
            $localLicense = "docs/third-party-licenses/$targetName"
            $localLicenseHash = (Get-FileHash -LiteralPath $targetLicense -Algorithm SHA256).Hash.ToLowerInvariant()
        } elseif ($licenseKind -ne 'expression') {
            throw "Unsupported licence type '$licenseKind' for $($package.Id) $($package.Version)."
        }
    } elseif (-not [string]::IsNullOrWhiteSpace([string]$metadata.licenseUrl)) {
        $licenseKind = 'url'
        $licenseValue = ([string]$metadata.licenseUrl).Trim()
        $licenseUrl = $licenseValue
    } else {
        throw "No licence declaration exists for $($package.Id) $($package.Version)."
    }

    $key = "$($package.Id)|$($package.Version)"
    $isShipped = $package.ShippedFrameworks.Count -gt 0
    $scope = if ($isShipped) { 'shipped' } else { 'development' }
    $lockFiles = @($package.LockFiles)
    $frameworks = @($package.ShippedFrameworks)
    $registry.Add([ordered]@{
            id = $package.Id
            version = $package.Version
            scope = $scope
            shippedFrameworks = $frameworks
            license = [ordered]@{
                kind = $licenseKind
                value = $licenseValue
                url = $licenseUrl
                localFile = $localLicense
                localFileSha256 = $localLicenseHash
            }
            lockFiles = $lockFiles
        })

    $licenseChoice = if ($licenseKind -eq 'expression') {
        [ordered]@{ expression = $licenseValue }
    } else {
        $license = [ordered]@{ name = $licenseValue }
        if ($licenseUrl) { $license.url = $licenseUrl }
        [ordered]@{ license = $license }
    }
    $properties = [Collections.Generic.List[object]]::new()
    $properties.Add([ordered]@{ name = 'omnieurope-mail:license-kind'; value = $licenseKind })
    $properties.Add([ordered]@{ name = 'omnieurope-mail:lock-files'; value = ($lockFiles -join ';') })
    if ($isShipped) { $properties.Add([ordered]@{ name = 'omnieurope-mail:target-frameworks'; value = ($frameworks -join ';') }) }
    if ($localLicense) {
        $properties.Add([ordered]@{ name = 'omnieurope-mail:license-file'; value = $localLicense })
        $properties.Add([ordered]@{ name = 'omnieurope-mail:license-file-sha256'; value = $localLicenseHash })
    }
    $purl = Get-SbomPurl $package.Id $package.Version
    # CycloneDX "required": part of what consumers receive; "excluded": used to build and test, never shipped.
    $components.Add([ordered]@{
            type = 'library'
            name = $package.Id
            version = $package.Version
            scope = if ($isShipped) { 'required' } else { 'excluded' }
            'bom-ref' = $purl
            purl = $purl
            licenses = @($licenseChoice)
            properties = @($properties)
        })
}

# A licence copy whose package left the lock files is stale.
if (Test-Path -LiteralPath $licenseRoot -PathType Container) {
    foreach ($existing in @(Get-ChildItem -LiteralPath $licenseRoot -File)) {
        if (-not $expectedLicenseFiles.Contains($existing.Name)) { Remove-Item -LiteralPath $existing.FullName -Force }
    }
}

# Dependency graph of the shipped closure, per resolved version.
$rootPurl = Get-SbomPurl $root.Id $root.Version
$directRefs = @($inventory.DirectShipped | ForEach-Object { Get-SbomPurl ($_.Split('|')[0]) ($_.Split('|')[1]) })
[Array]::Sort($directRefs, [StringComparer]::Ordinal)
$dependencies = [Collections.Generic.List[object]]::new()
$dependencies.Add([ordered]@{ ref = $rootPurl; dependsOn = $directRefs })
foreach ($package in $inventory.Packages) {
    $key = "$($package.Id)|$($package.Version)"
    if (-not $inventory.Edges.ContainsKey($key)) { continue }
    $targets = @($inventory.Edges[$key] | ForEach-Object { Get-SbomPurl ($_.Split('|')[0]) ($_.Split('|')[1]) })
    [Array]::Sort($targets, [StringComparer]::Ordinal)
    $dependencies.Add([ordered]@{ ref = (Get-SbomPurl $package.Id $package.Version); dependsOn = $targets })
}

$sbom = [ordered]@{
    bomFormat = 'CycloneDX'
    specVersion = '1.6'
    version = 1
    metadata = [ordered]@{
        component = [ordered]@{
            type = 'library'
            name = $root.Id
            version = $root.Version
            'bom-ref' = $rootPurl
            purl = $rootPurl
            licenses = @([ordered]@{ expression = $root.License })
        }
        properties = @(
            [ordered]@{ name = 'omnieurope-mail:source'; value = 'packages.lock.json' },
            [ordered]@{ name = 'omnieurope-mail:generator'; value = 'scripts/generate-sbom.ps1' }
        )
    }
    components = @($components)
    dependencies = @($dependencies)
}

Write-SbomText (Join-Path $docsRoot 'sbom.cdx.json') ($sbom | ConvertTo-Json -Depth 12)
Write-SbomText (Join-Path $docsRoot 'third-party-packages.json') (
    [ordered]@{ schemaVersion = 1; generatedFrom = 'packages.lock.json'; packages = @($registry) } | ConvertTo-Json -Depth 10)

$shipped = @($registry | Where-Object { $_.scope -eq 'shipped' })
$development = @($registry | Where-Object { $_.scope -eq 'development' })
$notice = [Collections.Generic.List[string]]::new()
$notice.Add('# Third-party notices')
$notice.Add('')
$notice.Add("$($root.Id) is licensed under $($root.License). The package depends on the third-party components below;")
$notice.Add('they are not embedded in it, NuGet restores each of them under its own licence.')
$notice.Add('')
$notice.Add('This file is generated by `scripts/generate-sbom.ps1` from the committed `packages.lock.json` files and the')
$notice.Add('licence declared in each NuGet package. The full inventory is `docs/third-party-packages.json` and the')
$notice.Add('CycloneDX SBOM is `docs/sbom.cdx.json`. A licence shipped as a file by a package is preserved under')
$notice.Add('`docs/third-party-licenses/`.')
$notice.Add('')
$notice.Add('## Runtime dependencies of the package')
$notice.Add('')
$notice.Add('| Package | Version | Licence | Kind | Target frameworks | Local licence text |')
$notice.Add('|---|---:|---|---|---|---|')
foreach ($item in $shipped) {
    $value = ([string]$item.license.value).Replace('|', '\|')
    $local = if ($item.license.localFile) { "``$($item.license.localFile)``" } else { '-' }
    $notice.Add("| ``$($item.id)`` | ``$($item.version)`` | $value | ``$($item.license.kind)`` | $($item.shippedFrameworks -join ', ') | $local |")
}
$notice.Add('')
$notice.Add('## Build and test packages')
$notice.Add('')
$notice.Add("The tests and the development tools use $($development.Count) further packages. They are not part of the")
$notice.Add('published package and are listed with the scope `development` in `docs/third-party-packages.json`.')
Write-SbomText (Join-Path $repoRoot 'NOTICE.md') ($notice -join "`n")

Write-Host "SBOM and licence registry written: $($registry.Count) packages ($($shipped.Count) shipped, $($development.Count) development)."

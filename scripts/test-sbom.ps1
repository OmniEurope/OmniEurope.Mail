<#
.SYNOPSIS
    Verifies the SBOM, the third-party package registry and NOTICE.md against the committed lock files.
.DESCRIPTION
    Fails when the registry or the SBOM does not list exactly the packages of the lock files at their resolved
    versions, when the shipped/development split differs from the runtime closure of the shipped library, when
    a package has no licence declaration, when a preserved licence text is missing, stale or altered, or when a
    runtime dependency of the published package carries a licence outside .config/license-policy.json.
    Run scripts/generate-sbom.ps1 first; CI then checks that the generated files are unchanged.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'sbom-inventory.ps1')
$repoRoot = Split-Path -Parent $PSScriptRoot
$registryPath = Join-Path $repoRoot 'docs/third-party-packages.json'
$sbomPath = Join-Path $repoRoot 'docs/sbom.cdx.json'
$noticePath = Join-Path $repoRoot 'NOTICE.md'
$policyPath = Join-Path $repoRoot '.config/license-policy.json'
$licenseRoot = Join-Path $repoRoot 'docs/third-party-licenses'
foreach ($path in @($registryPath, $sbomPath, $noticePath, $policyPath)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing file: $(Get-SbomRelativePath $repoRoot $path)" }
}

$policy = Get-Content -LiteralPath $policyPath -Raw | ConvertFrom-Json
if ([int]$policy.schemaVersion -ne 1) { throw 'Unsupported licence policy schema.' }
$allowed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($entry in @($policy.allowed)) {
    if (-not $entry.id -or -not $entry.reason) { throw 'Every allowed licence needs an id and a reason.' }
    [void]$allowed.Add([string]$entry.id)
}

function Test-LicenseExpression([string]$Expression) {
    # SPDX expression: AND binds tighter than OR; an exception (WITH) is never accepted automatically.
    $tokens = [Collections.Generic.List[string]]::new()
    foreach ($match in [regex]::Matches($Expression, '\(|\)|[^\s()]+')) { $tokens.Add($match.Value) }
    $script:position = 0
    function Read-Or {
        $value = Read-And
        while ($script:position -lt $tokens.Count -and $tokens[$script:position] -ceq 'OR') {
            $script:position++
            $right = Read-And
            $value = $value -or $right
        }
        return $value
    }
    function Read-And {
        $value = Read-Term
        while ($script:position -lt $tokens.Count -and $tokens[$script:position] -ceq 'AND') {
            $script:position++
            $right = Read-Term
            $value = $value -and $right
        }
        return $value
    }
    function Read-Term {
        if ($script:position -ge $tokens.Count) { throw "Incomplete licence expression: $Expression" }
        $token = $tokens[$script:position++]
        if ($token -eq '(') {
            $value = Read-Or
            if ($script:position -ge $tokens.Count -or $tokens[$script:position++] -ne ')') { throw "Unbalanced licence expression: $Expression" }
            return $value
        }
        if ($token -in @(')', 'AND', 'OR', 'WITH')) { throw "Malformed licence expression: $Expression" }
        if ($script:position -lt $tokens.Count -and $tokens[$script:position] -ceq 'WITH') {
            $script:position += 2
            return $false
        }
        return $allowed.Contains($token)
    }
    $result = Read-Or
    if ($script:position -ne $tokens.Count) { throw "Malformed licence expression: $Expression" }
    return [bool]$result
}

$root = Get-SbomRootComponent $repoRoot
$inventory = Get-SbomInventory $repoRoot
$expected = @{}
foreach ($package in $inventory.Packages) { $expected["$($package.Id)|$($package.Version)".ToLowerInvariant()] = $package }

# Registry: exactly the locked packages, each classified and licensed.
$registry = Get-Content -LiteralPath $registryPath -Raw | ConvertFrom-Json
if ([int]$registry.schemaVersion -ne 1) { throw 'Unsupported third-party registry schema.' }
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$referencedLicenseFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$failures = [Collections.Generic.List[string]]::new()
foreach ($package in @($registry.packages)) {
    $key = "$($package.id)|$($package.version)"
    if (-not $seen.Add($key)) { $failures.Add("Duplicate package in the registry: $key"); continue }
    $locked = $expected[$key.ToLowerInvariant()]
    if ($null -eq $locked) { $failures.Add("Registry package absent from the lock files: $key"); continue }
    $expectedScope = if ($locked.ShippedFrameworks.Count -gt 0) { 'shipped' } else { 'development' }
    if ([string]$package.scope -cne $expectedScope) {
        $failures.Add("Scope of $key is '$($package.scope)', the lock files give '$expectedScope'.")
    }
    $frameworks = @($package.shippedFrameworks) -join ';'
    if ($frameworks -cne (@($locked.ShippedFrameworks) -join ';')) {
        $failures.Add("Shipped target frameworks of $key differ from the lock files.")
    }
    if ((@($package.lockFiles) -join ';') -cne (@($locked.LockFiles) -join ';')) {
        $failures.Add("Lock files of $key differ from the repository.")
    }
    $kind = [string]$package.license.kind
    $value = [string]$package.license.value
    if ([string]::IsNullOrWhiteSpace($kind) -or [string]::IsNullOrWhiteSpace($value)) {
        $failures.Add("Missing licence for $key"); continue
    }
    if (@('expression', 'file', 'url') -notcontains $kind) { $failures.Add("Unknown licence kind for ${key}: $kind"); continue }
    if ($kind -eq 'file') {
        $localFile = [string]$package.license.localFile
        $localPath = Join-Path $repoRoot $localFile
        if (-not $localFile -or -not (Test-Path -LiteralPath $localPath -PathType Leaf)) {
            $failures.Add("Missing preserved licence text for $key")
        } else {
            [void]$referencedLicenseFiles.Add((Split-Path -Leaf $localPath))
            $hash = (Get-FileHash -LiteralPath $localPath -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($hash -ne [string]$package.license.localFileSha256) { $failures.Add("Licence text hash mismatch for $key") }
        }
    }
    if ($expectedScope -eq 'shipped') {
        if ($kind -eq 'expression') {
            if (-not (Test-LicenseExpression $value)) { $failures.Add("Licence not allowed for the shipped dependency ${key}: $value") }
        } else {
            # A licence file or URL cannot be classified automatically: it needs a reviewed entry with an allowed licence.
            $review = @($policy.reviewed | Where-Object { $_.id -ieq $package.id -and $_.version -ieq $package.version })
            if ($review.Count -ne 1 -or -not $review[0].reason -or -not (Test-LicenseExpression ([string]$review[0].license))) {
                $failures.Add("Shipped dependency $key declares its licence as a $kind; it needs a reviewed entry in .config/license-policy.json.")
            }
        }
    }
}
foreach ($key in $expected.Keys) {
    $package = $expected[$key]
    if (-not $seen.Contains("$($package.Id)|$($package.Version)")) { $failures.Add("Locked package absent from the registry: $($package.Id)|$($package.Version)") }
}
if (Test-Path -LiteralPath $licenseRoot -PathType Container) {
    foreach ($file in @(Get-ChildItem -LiteralPath $licenseRoot -File)) {
        if (-not $referencedLicenseFiles.Contains($file.Name)) { $failures.Add("Stale licence text: docs/third-party-licenses/$($file.Name)") }
    }
}

# SBOM: CycloneDX 1.6, the same packages with the same scope and licence, a root matching the package.
$sbom = Get-Content -LiteralPath $sbomPath -Raw | ConvertFrom-Json
if ($sbom.bomFormat -ne 'CycloneDX' -or $sbom.specVersion -ne '1.6') { $failures.Add('The SBOM is not CycloneDX 1.6.') }
$rootPurl = Get-SbomPurl $root.Id $root.Version
if ([string]$sbom.metadata.component.name -cne $root.Id -or [string]$sbom.metadata.component.version -cne $root.Version -or
    [string]$sbom.metadata.component.purl -cne $rootPurl) {
    $failures.Add("SBOM root mismatch: expected $($root.Id) $($root.Version).")
}
$components = @{}
foreach ($component in @($sbom.components)) {
    $key = "$($component.name)|$($component.version)"
    if ($components.ContainsKey($key.ToLowerInvariant())) { $failures.Add("Duplicate SBOM component: $key"); continue }
    $components[$key.ToLowerInvariant()] = $component
    $purl = Get-SbomPurl ([string]$component.name) ([string]$component.version)
    if ([string]$component.'bom-ref' -cne $purl -or [string]$component.purl -cne $purl) { $failures.Add("SBOM purl mismatch for $key") }
    if (@($component.licenses).Count -eq 0) { $failures.Add("SBOM component without licence: $key") }
}
if ($components.Count -ne $expected.Count) {
    $failures.Add("SBOM component count mismatch: expected $($expected.Count), found $($components.Count).")
}
$refs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
[void]$refs.Add($rootPurl)
foreach ($package in @($registry.packages)) {
    $component = $components["$($package.id)|$($package.version)".ToLowerInvariant()]
    if ($null -eq $component) { $failures.Add("Registry package absent from the SBOM: $($package.id)|$($package.version)"); continue }
    [void]$refs.Add([string]$component.purl)
    $expectedScope = if ($package.scope -eq 'shipped') { 'required' } else { 'excluded' }
    if ([string]$component.scope -cne $expectedScope) { $failures.Add("SBOM scope mismatch for $($package.id)|$($package.version)") }
    $license = @($component.licenses)[0]
    $sbomValue = if ($package.license.kind -eq 'expression') { [string]$license.expression } else { [string]$license.license.name }
    if ($sbomValue -cne [string]$package.license.value) { $failures.Add("SBOM licence mismatch for $($package.id)|$($package.version)") }
}
foreach ($dependency in @($sbom.dependencies)) {
    foreach ($ref in @([string]$dependency.ref) + @($dependency.dependsOn)) {
        if (-not $refs.Contains([string]$ref)) { $failures.Add("SBOM dependency refers to an unknown component: $ref") }
    }
}

# NOTICE: every runtime dependency of the package with its version and licence.
$notice = Get-Content -LiteralPath $noticePath -Raw
foreach ($package in @($registry.packages | Where-Object scope -EQ 'shipped')) {
    $row = "| ``$($package.id)`` | ``$($package.version)`` | $(([string]$package.license.value).Replace('|', '\|')) |"
    if (-not $notice.Contains($row)) { $failures.Add("NOTICE.md does not list $($package.id) $($package.version) with its licence.") }
}

# No local path may leak into a generated file.
foreach ($path in @($registryPath, $sbomPath, $noticePath)) {
    $text = Get-Content -LiteralPath $path -Raw
    if ($text -match '(^|[\s"''(`])[A-Za-z]:[\\/]|/home/|/Users/|\.nuget[\\/]packages') {
        $failures.Add("$(Get-SbomRelativePath $repoRoot $path) contains a local path.")
    }
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host "FAIL: $_" }
    throw "SBOM and licence registry check failed: $($failures.Count) problem(s)."
}
$shippedCount = @($registry.packages | Where-Object scope -EQ 'shipped').Count
Write-Host "SBOM and licence registry verified: $($expected.Count) locked packages ($shippedCount shipped), licences allowed."

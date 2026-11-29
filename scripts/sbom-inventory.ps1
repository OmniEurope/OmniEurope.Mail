# Shared by generate-sbom.ps1 and test-sbom.ps1 (dot-sourced): the package inventory of every committed
# packages.lock.json and the runtime closure of the shipped library.

$script:ShippedProject = 'src/OmniEurope.Mail/OmniEurope.Mail.csproj'

function Get-SbomRelativePath([string]$RepoRoot, [string]$Path) {
    return [IO.Path]::GetRelativePath($RepoRoot, $Path).Replace('\', '/')
}

function Get-SbomLockFiles([string]$RepoRoot) {
    # The exclusion applies to the path relative to the repository root, so a checkout under a hidden
    # directory keeps its lock files.
    $locks = @(Get-ChildItem -LiteralPath $RepoRoot -Recurse -File -Filter 'packages.lock.json' |
        Where-Object { [IO.Path]::GetRelativePath($RepoRoot, $_.FullName) -notmatch '(^|[\\/])(bin|obj|artifacts|\.[^\\/]+)[\\/]' } |
        ForEach-Object { Get-SbomRelativePath $RepoRoot $_.FullName })
    if ($locks.Count -eq 0) { throw "No packages.lock.json found under ${RepoRoot}: the lock inventory cannot be empty." }
    [Array]::Sort($locks, [StringComparer]::Ordinal)
    return $locks
}

function Get-SbomPrivateReferences([string]$RepoRoot) {
    # A reference with PrivateAssets="all" (or a global package reference) never flows to consumers of the package.
    $private = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    [xml]$project = Get-Content -LiteralPath (Join-Path $RepoRoot $script:ShippedProject) -Raw
    foreach ($reference in @($project.SelectNodes('//PackageReference'))) {
        $assets = [string]$reference.GetAttribute('PrivateAssets')
        if (-not $assets) { $assets = [string]$reference.PrivateAssets }
        if ($assets -match '(^|;)\s*all\s*(;|$)') { [void]$private.Add($reference.GetAttribute('Include')) }
    }
    $centralPath = Join-Path $RepoRoot 'Directory.Packages.props'
    if (Test-Path -LiteralPath $centralPath -PathType Leaf) {
        [xml]$central = Get-Content -LiteralPath $centralPath -Raw
        foreach ($reference in @($central.SelectNodes('//GlobalPackageReference'))) {
            [void]$private.Add($reference.GetAttribute('Include'))
        }
    }
    return , $private
}

function Get-SbomInventory([string]$RepoRoot) {
    $records = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
    $edges = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
    $directShipped = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $shippedLock = (Split-Path -Parent $script:ShippedProject).Replace('\', '/') + '/packages.lock.json'
    $private = Get-SbomPrivateReferences $RepoRoot
    $lockFiles = Get-SbomLockFiles $RepoRoot
    if ($lockFiles -notcontains $shippedLock) { throw "The lock file of the shipped library is missing: $shippedLock" }

    foreach ($relativeLock in $lockFiles) {
        $document = Get-Content -LiteralPath (Join-Path $RepoRoot $relativeLock) -Raw | ConvertFrom-Json
        foreach ($section in $document.dependencies.PSObject.Properties) {
            $framework = $section.Name.Split('/')[0]
            foreach ($package in $section.Value.PSObject.Properties) {
                $version = [string]$package.Value.resolved
                if ([string]::IsNullOrWhiteSpace($version)) { continue }
                $key = "$($package.Name)|$version"
                if (-not $records.ContainsKey($key)) {
                    $records[$key] = [pscustomobject]@{
                        Id = $package.Name
                        Version = $version
                        LockFiles = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
                        ShippedFrameworks = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
                    }
                }
                [void]$records[$key].LockFiles.Add($relativeLock)
            }
        }
    }

    # Runtime closure of the shipped library: its direct references (private ones excepted) and everything
    # they depend on, resolved within the same target framework of its own lock file.
    $shipped = Get-Content -LiteralPath (Join-Path $RepoRoot $shippedLock) -Raw | ConvertFrom-Json
    foreach ($section in $shipped.dependencies.PSObject.Properties) {
        $framework = $section.Name.Split('/')[0]
        $resolved = @{}
        foreach ($package in $section.Value.PSObject.Properties) {
            if ($package.Value.resolved) { $resolved[$package.Name.ToLowerInvariant()] = $package }
        }
        $queue = [Collections.Generic.Queue[object]]::new()
        foreach ($package in $section.Value.PSObject.Properties) {
            if ($package.Value.type -eq 'Direct' -and $package.Value.resolved -and -not $private.Contains($package.Name)) {
                [void]$directShipped.Add("$($package.Name)|$($package.Value.resolved)")
                $queue.Enqueue($package)
            }
        }
        $visited = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        while ($queue.Count -gt 0) {
            $package = $queue.Dequeue()
            $key = "$($package.Name)|$($package.Value.resolved)"
            if (-not $visited.Add($key)) { continue }
            [void]$records[$key].ShippedFrameworks.Add($framework)
            if (-not $edges.ContainsKey($key)) {
                $edges[$key] = [Collections.Generic.SortedSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            }
            if ($null -eq $package.Value.dependencies) { continue }
            foreach ($dependency in $package.Value.dependencies.PSObject.Properties) {
                $target = $resolved[$dependency.Name.ToLowerInvariant()]
                if ($null -eq $target) {
                    throw "$($package.Name) depends on $($dependency.Name), absent from $shippedLock ($framework)."
                }
                [void]$edges[$key].Add("$($target.Name)|$($target.Value.resolved)")
                $queue.Enqueue($target)
            }
        }
    }

    $list = [Collections.Generic.List[object]]::new()
    foreach ($record in $records.Values) { $list.Add($record) }
    $list.Sort([Comparison[object]] {
            param($left, $right)
            $byId = [StringComparer]::OrdinalIgnoreCase.Compare($left.Id, $right.Id)
            if ($byId -ne 0) { return $byId }
            return [StringComparer]::Ordinal.Compare($left.Version, $right.Version)
        })
    return [pscustomobject]@{
        Packages = $list
        DirectShipped = $directShipped
        Edges = $edges
    }
}

function Get-SbomRootComponent([string]$RepoRoot) {
    [xml]$project = Get-Content -LiteralPath (Join-Path $RepoRoot $script:ShippedProject) -Raw
    [xml]$props = Get-Content -LiteralPath (Join-Path $RepoRoot 'src/Directory.Build.props') -Raw
    $id = [string]@($project.Project.PropertyGroup.PackageId | Where-Object { $_ })[0]
    $version = [string]@($props.Project.PropertyGroup.Version | Where-Object { $_ })[0]
    $license = [string]@($props.Project.PropertyGroup.PackageLicenseExpression | Where-Object { $_ })[0]
    if (-not $id -or -not $version -or -not $license) {
        throw 'The package id, version or licence expression of the shipped library is missing.'
    }
    return [pscustomobject]@{ Id = $id; Version = $version; License = $license }
}

function Get-SbomPurl([string]$Id, [string]$Version) {
    return "pkg:nuget/$([Uri]::EscapeDataString($Id))@$([Uri]::EscapeDataString($Version))"
}

function Write-SbomText([string]$Path, [string]$Text) {
    # LF line endings and UTF-8 without BOM on every platform, so the output is byte-identical everywhere.
    $normalized = $Text.Replace("`r`n", "`n")
    if (-not $normalized.EndsWith("`n")) { $normalized += "`n" }
    [IO.File]::WriteAllText($Path, $normalized, [Text.UTF8Encoding]::new($false))
}

[CmdletBinding()]
param(
    # The reviewed policy; the repository's own by default.
    [string]$PolicyPath = (Join-Path (Split-Path -Parent $PSScriptRoot) '.config/dependency-policy.json'),
    # Skip the nuget.org lookups (offline run); the pins, the policy entries and the actions stay checked.
    [switch]$SkipCatalogCheck
)

# Every central package version and every local tool is reviewed in the policy (version, status, source),
# a 'latest-stable' entry is the latest stable version on nuget.org, and every action of the workflows is
# pinned to a full commit SHA with its version in a comment. Every violation is listed before failing.
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$failures = [System.Collections.Generic.List[string]]::new()

$policy = Get-Content -LiteralPath $PolicyPath -Raw | ConvertFrom-Json
[xml]$central = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Packages.props') -Raw
[xml]$build = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw
$tools = (Get-Content -LiteralPath (Join-Path $repoRoot '.config/dotnet-tools.json') -Raw | ConvertFrom-Json).tools
$targetFrameworks = @(([string]$build.Project.PropertyGroup.TargetFrameworks).Split(';', [StringSplitOptions]::RemoveEmptyEntries) | ForEach-Object Trim)
if ($targetFrameworks.Count -eq 0) { throw 'Directory.Build.props declares no TargetFrameworks.' }

# A reviewed entry: a version, a known status, a reason for any status other than latest-stable.
$statuses = @('latest-stable', 'latest-stable-patch', 'held')
function Test-Entry([string]$name, $entry) {
    if ([string]::IsNullOrWhiteSpace([string]$entry.version)) { $failures.Add("Policy entry $name has no version.") }
    if ([string]$entry.status -cnotin $statuses) {
        $failures.Add("Policy entry $name has the status '$($entry.status)'; expected one of $($statuses -join ', ').")
    }
    elseif ([string]$entry.status -ne 'latest-stable' -and [string]::IsNullOrWhiteSpace([string]$entry.reason)) {
        $failures.Add("Policy entry $name has the status '$($entry.status)' without a reason.")
    }
}
function Test-Source([string]$name, $entry) {
    if ([string]$entry.source -notmatch '^https://\S+$') { $failures.Add("Policy entry $name has no https source URL.") }
}

# Directory.Packages.props: a row is unconditional, or one row per target framework with the condition
# '$(TargetFramework)' == '<tfm>'. Any other condition is refused, so no row escapes the guard.
$declared = @{}
foreach ($row in @($central.Project.ItemGroup.PackageVersion)) {
    $id = [string]$row.Include
    $condition = [string]$row.Condition
    if (-not $declared.ContainsKey($id)) { $declared[$id] = @{} }
    if ([string]::IsNullOrWhiteSpace($condition)) { $key = '' }
    elseif ($condition -match "^\s*'\`$\(TargetFramework\)'\s*==\s*'([^']+)'\s*$") { $key = $Matches[1] }
    else { $failures.Add("Unsupported PackageVersion condition for ${id}: $condition"); continue }
    if ($declared[$id].ContainsKey($key)) { $failures.Add("Directory.Packages.props declares $id twice$(if ($key) { " for $key" }).") }
    $declared[$id][$key] = [string]$row.Version
}
foreach ($id in $declared.Keys) {
    $keys = @($declared[$id].Keys)
    if ($keys -contains '' -and $keys.Count -gt 1) {
        $failures.Add("$id mixes an unconditional row with per-framework rows in Directory.Packages.props.")
    }
    elseif ($keys -notcontains '') {
        $missing = @($targetFrameworks | Where-Object { $_ -notin $keys })
        $extra = @($keys | Where-Object { $_ -notin $targetFrameworks })
        if ($missing.Count -or $extra.Count) {
            $failures.Add("$id must have one row per target framework ($($targetFrameworks -join ', ')), found $($keys -join ', ').")
        }
    }
}

# The policy covers exactly the declared rows, at the same versions.
$reviewedPackages = @{}
foreach ($package in @($policy.packages.PSObject.Properties)) {
    $id = $package.Name
    $entry = $package.Value
    $reviewedPackages[$id] = $true
    Test-Source $id $entry
    if (-not $declared.ContainsKey($id)) { $failures.Add("Policy package $id is absent from Directory.Packages.props."); continue }
    $rows = $declared[$id]
    if ($entry.frameworkVersions) {
        $reviewedFrameworks = @($entry.frameworkVersions.PSObject.Properties)
        foreach ($framework in $reviewedFrameworks) {
            $name = "$id ($($framework.Name))"
            Test-Entry $name $framework.Value
            if (-not $rows.ContainsKey($framework.Name)) { $failures.Add("Policy drift for ${name}: no such row in Directory.Packages.props.") }
            elseif ($rows[$framework.Name] -cne [string]$framework.Value.version) {
                $failures.Add("Policy drift for ${name}: reviewed $($framework.Value.version), Directory.Packages.props has $($rows[$framework.Name]).")
            }
        }
        foreach ($key in $rows.Keys) {
            if ($key -notin @($reviewedFrameworks.Name)) { $failures.Add("Directory.Packages.props row $id$(if ($key) { " ($key)" } else { ' (unconditional)' }) is not reviewed in the policy.") }
        }
    }
    else {
        Test-Entry $id $entry
        if (-not $rows.ContainsKey('')) { $failures.Add("Policy drift for ${id}: reviewed as one version, Directory.Packages.props splits it per framework.") }
        elseif ($rows[''] -cne [string]$entry.version) {
            $failures.Add("Policy drift for ${id}: reviewed $($entry.version), Directory.Packages.props has $($rows['']).")
        }
    }
}
foreach ($id in $declared.Keys) {
    if (-not $reviewedPackages.ContainsKey($id)) { $failures.Add("Package $id of Directory.Packages.props is not reviewed in the policy.") }
}

# The local tools: the same coverage, at the same versions.
$reviewedTools = @{}
foreach ($tool in @($policy.tools.PSObject.Properties)) {
    $reviewedTools[$tool.Name] = $true
    Test-Entry $tool.Name $tool.Value
    Test-Source $tool.Name $tool.Value
    $manifest = $tools.PSObject.Properties[$tool.Name]
    if ($null -eq $manifest) { $failures.Add("Policy tool $($tool.Name) is absent from .config/dotnet-tools.json.") }
    elseif ([string]$manifest.Value.version -cne [string]$tool.Value.version) {
        $failures.Add("Policy drift for tool $($tool.Name): reviewed $($tool.Value.version), .config/dotnet-tools.json has $($manifest.Value.version).")
    }
}
foreach ($tool in @($tools.PSObject.Properties)) {
    if (-not $reviewedTools.ContainsKey($tool.Name)) { $failures.Add("Tool $($tool.Name) of .config/dotnet-tools.json is not reviewed in the policy.") }
}

# nuget.org (warnings): a 'latest-stable' entry should be the newest stable version, a 'latest-stable-patch' entry the newest
# stable patch of its own major.minor line. The flat container index lists the versions in ascending order.
if ($SkipCatalogCheck) {
    Write-Host 'nuget.org check skipped (-SkipCatalogCheck).'
}
else {
    $checks = @(
        foreach ($package in @($policy.packages.PSObject.Properties)) {
            if ($package.Value.frameworkVersions) {
                foreach ($framework in @($package.Value.frameworkVersions.PSObject.Properties)) {
                    [pscustomobject]@{ Id = $package.Name; Name = "$($package.Name) ($($framework.Name))"; Entry = $framework.Value }
                }
            }
            else { [pscustomobject]@{ Id = $package.Name; Name = $package.Name; Entry = $package.Value } }
        }
        foreach ($tool in @($policy.tools.PSObject.Properties)) {
            [pscustomobject]@{ Id = $tool.Name; Name = "tool $($tool.Name)"; Entry = $tool.Value }
        }
    )
    $catalogs = @{}
    $catalogDrift = 0
    foreach ($check in $checks) {
        $status = [string]$check.Entry.status
        if ($status -notin 'latest-stable', 'latest-stable-patch') { continue }
        $id = $check.Id.ToLowerInvariant()
        if (-not $catalogs.ContainsKey($id)) {
            $catalogs[$id] = @((Invoke-RestMethod -Uri "https://api.nuget.org/v3-flatcontainer/$id/index.json" -TimeoutSec 30).versions |
                Where-Object { $_ -notmatch '-' })
        }
        $stable = $catalogs[$id]
        $reviewed = [string]$check.Entry.version
        if ($status -eq 'latest-stable-patch') {
            $parts = $reviewed.Split('.')
            $line = "$($parts[0]).$($parts[1])."
            $stable = @($stable | Where-Object { $_.StartsWith($line) })
        }
        $latest = if ($stable.Count) { [string]$stable[-1] } else { '(none)' }
        if ($latest -cne $reviewed) {
            # A new upstream release is a warning, not a failure: it calls for an update without turning red a
            # build whose sources did not change.
            $drift = "nuget.org has a newer version for $($check.Name): reviewed $reviewed ($status), latest stable $latest."
            if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host "::warning::$drift" } else { Write-Warning $drift }
            $catalogDrift++
        }
    }
}

# Workflows: every action is pinned to a full 40-hex commit SHA, followed by a version comment.
$actionPattern = '^\s*-?\s*uses:\s*([^\s#]+)\s*(#.*)?$'
function Test-ActionLine([string]$line) {
    if ($line -notmatch $actionPattern) { return $null }
    $reference = $Matches[1]
    $comment = [string]$Matches[2]
    if ($reference.StartsWith('./')) { return 'local' }
    if ($reference -notmatch '^[^@\s]+@[0-9a-f]{40}$') { return "is not pinned by a full commit SHA: $reference" }
    if ($comment -notmatch '^#\s*v\d') { return "has no version comment after its SHA: $reference" }
    return 'pinned'
}
foreach ($fixture in @(
    @{ Line = '      - uses: owner/action@0123456789abcdef0123456789abcdef01234567 # v1.2.3'; Valid = $true },
    @{ Line = '        uses: owner/action@0123456789abcdef0123456789abcdef01234567 # v1'; Valid = $true },
    @{ Line = '      - uses: owner/action@0123456789abcdef0123456789abcdef01234567'; Valid = $false },
    @{ Line = '      - uses: owner/action@v1 # v1'; Valid = $false },
    @{ Line = '      - uses: owner/action@0123456 # v1'; Valid = $false }
)) {
    $verdict = Test-ActionLine $fixture.Line
    if ($null -eq $verdict) { throw "Action parser fixture was not recognized: $($fixture.Line)" }
    if (($verdict -eq 'pinned') -ne $fixture.Valid) { throw "Action parser fixture produced the wrong verdict: $($fixture.Line)" }
}
$actionCount = 0
foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $repoRoot '.github/workflows') -File | Where-Object Extension -In '.yml', '.yaml')) {
    $lineNumber = 0
    foreach ($line in Get-Content -LiteralPath $file.FullName) {
        $lineNumber++
        $verdict = Test-ActionLine $line
        if ($null -eq $verdict -or $verdict -eq 'local') { continue }
        $actionCount++
        if ($verdict -ne 'pinned') { $failures.Add("Action in $($file.Name):$lineNumber $verdict") }
    }
}

if ($failures.Count) {
    foreach ($failure in $failures) {
        if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host "::error::$failure" } else { Write-Host "ERROR: $failure" }
    }
    throw "Dependency policy failed: $($failures.Count) violation(s)."
}
Write-Host "Dependency policy passed: $($declared.Count) packages, $(@($tools.PSObject.Properties).Count) tool(s), $actionCount pinned action(s)."

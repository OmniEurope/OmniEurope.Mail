# Licence policy evaluation shared by scripts/test-sbom.ps1 and scripts/license-expression-fixtures.ps1 (dot-sourced).
#
# Read-LicensePolicy loads a policy file (.config/license-policy.json) and the set of its allowed licence ids;
# Test-LicenseExpression decides whether an SPDX expression is allowed by that set; Test-ReviewedLicense decides whether
# a dependency whose licence is a file or a URL has exactly one reviewed entry, with a reason and an allowed licence.

function Read-LicensePolicy([string]$Path) {
    $policy = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ([int]$policy.schemaVersion -ne 1) { throw 'Unsupported licence policy schema.' }
    $allowed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in @($policy.allowed)) {
        if (-not $entry.id -or -not $entry.reason) { throw 'Every allowed licence needs an id and a reason.' }
        [void]$allowed.Add([string]$entry.id)
    }
    return [pscustomobject]@{ Policy = $policy; Allowed = $allowed }
}

function Test-LicenseExpression([string]$Expression, [Collections.Generic.HashSet[string]]$Allowed) {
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
        return $Allowed.Contains($token)
    }
    $result = Read-Or
    if ($script:position -ne $tokens.Count) { throw "Malformed licence expression: $Expression" }
    return [bool]$result
}

function Test-ReviewedLicense($Policy, [string]$Id, [string]$Version, [Collections.Generic.HashSet[string]]$Allowed) {
    # A licence file or URL cannot be classified automatically: it needs a reviewed entry with an allowed licence.
    $review = @($Policy.reviewed | Where-Object { $_.id -ieq $Id -and $_.version -ieq $Version })
    return -not ($review.Count -ne 1 -or -not $review[0].reason -or -not (Test-LicenseExpression ([string]$review[0].license) $Allowed))
}

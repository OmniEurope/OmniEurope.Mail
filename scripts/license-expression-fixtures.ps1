# Proves the licence gate of scripts/test-sbom.ps1 both ways through the functions it dot-sources from
# scripts/license-expression.ps1: SPDX expressions judged against the allowed licences of the real
# .config/license-policy.json (OR, AND and their precedence, parentheses, WITH, unknown ids, malformed expressions), and
# the reviewed entries of a dependency whose licence is a file or a URL, judged against
# scripts/fixtures/license-expression/reviewed-policy.json.

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'license-expression.ps1')
$repoRoot = Split-Path -Parent $PSScriptRoot
$allowed = (Read-LicensePolicy (Join-Path $repoRoot '.config/license-policy.json')).Allowed
$failures = [System.Collections.Generic.List[string]]::new()

# Expected verdict of each expression (a list, not a hashtable: 'mit' and 'MIT' are distinct cases): true (allowed), false (rejected) or the message the gate throws on it.
$expressions = @(
    ,@('MIT',                                      $true)
    ,@('Apache-2.0',                               $true)
    ,@('mit',                                      $true)
    ,@('MIT OR GPL-3.0-only',                      $true)
    ,@('GPL-3.0-only OR MIT',                      $true)
    ,@('(MIT AND Apache-2.0)',                     $true)
    ,@('MIT AND (Apache-2.0 OR GPL-3.0-only)',     $true)
    ,@('GPL-3.0-only AND MIT OR Apache-2.0',       $true)
    ,@('GPL-3.0-only',                             $false)
    ,@('MIT AND GPL-3.0-only',                     $false)
    ,@('GPL-3.0-only AND (MIT OR Apache-2.0)',     $false)
    ,@('GPL-2.0-only OR LGPL-2.1-only',            $false)
    ,@('Not-A-Licence',                            $false)
    ,@('Apache-2.0 WITH LLVM-exception',           $false)
    ,@('MIT OR Apache-2.0 WITH LLVM-exception',    $true)
    ,@('',                                         'Incomplete licence expression')
    ,@('MIT OR',                                   'Incomplete licence expression')
    ,@('(MIT',                                     'Unbalanced licence expression')
    ,@('MIT)',                                     'Malformed licence expression')
    ,@('AND MIT',                                  'Malformed licence expression')
    ,@('MIT Apache-2.0',                           'Malformed licence expression')
    ,@('MIT or Apache-2.0',                        'Malformed licence expression')
)
foreach ($case in $expressions) {
    $expression, $expected = $case
    try {
        $actual = Test-LicenseExpression $expression $allowed
    } catch {
        $actual = $_.Exception.Message
    }
    $verdict = if ($actual -is [bool]) { $(if ($actual) { 'allowed' } else { 'rejected' }) } else { "thrown: $actual" }
    $matched = if ($expected -is [bool]) { $actual -is [bool] -and $actual -eq $expected } else { $actual -isnot [bool] -and $actual -like "$expected*" }
    if (-not $matched) { $failures.Add("Expression '$expression' expected $expected, got $verdict.") }
    Write-Host "Expression '$expression': $verdict"
}

$reviewedPolicy = Read-LicensePolicy (Join-Path $PSScriptRoot 'fixtures/license-expression/reviewed-policy.json')
$reviews = @(
    @{ Id = 'Reviewed.Package'; Version = '1.0.0'; Expected = $true; Why = 'one entry, a reason, an allowed licence' }
    @{ Id = 'reviewed.package'; Version = '1.0.0'; Expected = $true; Why = 'the id is compared without case' }
    @{ Id = 'Reviewed.Package'; Version = '2.0.0'; Expected = $false; Why = 'no entry for this version' }
    @{ Id = 'Copyleft.Package'; Version = '1.0.0'; Expected = $false; Why = 'the reviewed licence is not allowed' }
    @{ Id = 'Unexplained.Package'; Version = '1.0.0'; Expected = $false; Why = 'the entry gives no reason' }
    @{ Id = 'Twice.Package'; Version = '1.0.0'; Expected = $false; Why = 'two entries for the same package' }
)
foreach ($review in $reviews) {
    $actual = Test-ReviewedLicense $reviewedPolicy.Policy $review.Id $review.Version $reviewedPolicy.Allowed
    if ($actual -ne $review.Expected) { $failures.Add("Reviewed $($review.Id) $($review.Version) ($($review.Why)) expected $($review.Expected), got $actual.") }
    Write-Host "Reviewed $($review.Id) $($review.Version): $(if ($actual) { 'allowed' } else { 'rejected' }) ($($review.Why))"
}

if ($failures.Count -gt 0) {
    throw "License expression fixtures failed ($($failures.Count)):`n  $($failures -join "`n  ")"
}
Write-Host "License expression fixtures passed: $($expressions.Count) expressions and $($reviews.Count) reviewed entries judged as expected."

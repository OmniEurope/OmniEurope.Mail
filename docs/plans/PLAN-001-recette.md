<!-- SPDX-License-Identifier: EUPL-1.2 -->
# PLAN-001 - Acceptance

Reserved acceptance file: everything requested that is not finished, item by item, with its state (`[ ]` to do,
`[~]` in progress, `[x]` done with its proof, `[!]` blocked with the reason). A done item keeps its proof until the
owner closes it.

## Acceptance

| No. | State | Request | Acceptance criterion |
| --- | --- | --- | --- |
| 1 | `[x]` done (develop 735ac11: CI run 46297125510 green with 0 `hint:` line, 0 warning line and 0 annotation; locally `git init` prints 0 hint lines instead of 10) | Zero warnings in CI (2026-11-29): `actions/checkout` runs `git init`, which prints a multi-line hint about the default branch name in every job log. Both workflows now name it (`init.defaultBranch=main` through `GIT_CONFIG_*`). | The checkout step of the CI and publish jobs prints no `hint:` line. |
| 2 | `[x]` done (2026-12-06 local coverage run: 246 library tests and 26 integration tests counted over both targets, one TRX per target and per suite, 0 `already exists` line, 0 warning, 0 error; line coverage 99.15 %, branch coverage 100 %) | Zero warnings in the local test runs (2026-11-29): a local run gave each suite one TRX file name, so the two target frameworks of a test project wrote the same file. The test platform printed `Trx file ... already exists and will be overwritten`, and the summary counted one target only (114 library tests and 13 integration tests instead of 228 and 26). CI was not affected: each target writes its own results directory. | A local coverage run prints no `already exists` warning, and its summary counts every target (each test once per target framework). |
| 3 | `[!]` blocked (waits for the next release: no publish run has started since 2026-11-29, and a release is the owner's call) | Provenance check before publishing (2026-11-29): `scripts/package-provenance-gate.ps1` and the package gate run in every CI build and are proven both ways on faulty copies (`scripts/package-provenance-gate-fixtures.ps1` and `scripts/package-gate-fixtures.ps1`), but the step that runs them in `publish-nuget.yml` has never run yet. | The first publish run after 2026-11-29 passes its step "Verify the provenance and the content of the packages" before pushing to NuGet.org. |
| 4 | `[!]` blocked (outside this repository: the change belongs to each consuming application) | From [PLAN-002](PLAN-002-initial-smtp-package.md): the applications that send mail use the package and drop their local SMTP classes. | Each consuming application references `OmniEurope.Mail` and holds no SMTP client code of its own. |
- [x] D16-30 Code-quality grade B (1 Low duplication finding, two duplicated blocks in `SmtpEmailSenderTests.cs`): aim for A. Done on branch wt/nx1v: red before, jscpd 5.4.2 on the tree found 2 clones (13 lines, 0.43 %); green after, 0 clones; 246 unit tests pass over both targets, 0 warning, 0 error.
- [x] D17-om01 Quality grade A, finding #6856 (jscpd duplicate-block, `SmtpEmailSenderTests.cs:197`): already fixed on develop by fa7e349 (shared retry setup, merged 0f98364); the finding predates that merge. Proof on develop 028293c: `npx jscpd@5.4.3 src tests --format csharp` = 0 clones (28 files, 2615 lines, 0.00 %); unit tests pass; verify-rules PASS. No further duplication to remove at the default thresholds.

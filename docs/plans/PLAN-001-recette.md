<!-- SPDX-License-Identifier: EUPL-1.2 -->
# PLAN-001 - Acceptance

Reserved acceptance file: everything requested that is not finished, item by item, with its state (`[ ]` to do,
`[~]` in progress, `[x]` done with its proof, `[!]` blocked with the reason). A done item keeps its proof until the
owner closes it.

## Acceptance
| No. | State | Request | Acceptance criterion |
| --- | --- | --- | --- |
| 3 | `[!]` blocked (waits for the next release: no publish run has started since 2026-11-29, and a release is the owner's call) | Provenance check before publishing (2026-11-29): `scripts/package-provenance-gate.ps1` and the package gate run in every CI build and are proven both ways on faulty copies (`scripts/package-provenance-gate-fixtures.ps1` and `scripts/package-gate-fixtures.ps1`), but the step that runs them in `publish-nuget.yml` has never run yet. | The first publish run after 2026-11-29 passes its step "Verify the provenance and the content of the packages" before pushing to NuGet.org. |
| 4 | `[!]` blocked (outside this repository: the change belongs to each consuming application) | From [PLAN-002](PLAN-002-initial-smtp-package.md): the applications that send mail use the package and drop their local SMTP classes. | Each consuming application references `OmniEurope.Mail` and holds no SMTP client code of its own. |

- [ ] D17-om01b Platform mirror: the quality analysis run oe-mail-quality 5369 analyzed commit 8f6b25f, before the fix of D17-om01 (archived), because the platform mirror of the repository still served develop at 8f6b25f while GitHub develop is 9beec12 (ba0ea7f now). Action (production pipeline): synchronize the mirror with GitHub develop, rerun the quality analysis and record the grade. (to verify: the mirror state and the new grade)

# Do not ship a dependency update bot configuration

**Status:** Accepted

## Context

The template shipped a reference `.github/dependabot.yml` with five ecosystems (NuGet, GitHub Actions, npm, Docker and Docker Compose). Dependabot reads that file from the repository's default branch, which is `main`, so every pull request it opened targeted `main`. That bypasses the documented `develop` -> `staging` -> `main` flow: merging one would publish a stable release without a release candidate. Seventeen such pull requests accumulated within days of the first stable release, several of them major jumps (the .NET SDK and ASP.NET images 10 to 11, Aspire 13 to 17, PostgreSQL 17 to 19, Gotenberg 8 to 9) that the template deliberately validates by hand against its compatibility holds.

Dependabot has no per-repository switch for version updates: they are on exactly when the file exists on the default branch. `template.json` does not exclude `.github`, so the file also reached every project generated from the template.

Alternatives considered:

- **Keep the file and set `target-branch: develop`.** Fixes the flow, but keeps the volume of proposals, including major jumps, that the maintainers do not want to review as they arrive.
- **Keep the file with `open-pull-requests-limit: 0`.** Silences it, but ships an inert file that suggests a feature that is off and must be re-enabled by editing it.
- **Remove the file and document manual updates (chosen).**

## Decision

- Delete `.github/dependabot.yml` and the architecture test that pinned it.
- Dependency updates are manual: versions change only in `Directory.Packages.props`, then the vulnerability gate and the test suites run. The compatibility holds (xunit, MessagePack, Microsoft.OpenApi) stay documented beside their central package entries.
- The vulnerability controls are unchanged: the CI gate (`scripts/check-vulnerable-packages.sh`), the weekly `security-scheduled.yml` scan and NuGet restore auditing. Host-level alerts and security updates are repository settings and are not touched by this decision.
- An adopter who wants an update bot adds its own configuration to their project and points it at the branch where changes are integrated.

## Consequences

- No automatic pull requests: package, image and action updates happen only when someone chooses to make them. The weekly scan still reports advisories published after a merge.
- Stale dependencies are the maintainers' responsibility. A scheduled reminder or a documented review cadence is a possible follow-up.
- Pull requests that Dependabot already opened against `main` must be closed by hand. Until this change reaches `main`, the old file is still the one Dependabot reads.
- Generated projects no longer receive a Dependabot reference configuration.

## Evidence

- [Security automation guide](../operations/security-automation.md), [dependency management](../development/dependency-management.md)
- `Directory.Packages.props` (compatibility holds), `scripts/check-vulnerable-packages.sh`, `.github/workflows/security-scheduled.yml`

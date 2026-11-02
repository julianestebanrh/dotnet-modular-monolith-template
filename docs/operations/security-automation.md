# Dependency security and private reporting

Adopt the reference checks, assign an owner for failures, and complete [SECURITY.md](../../SECURITY.md) before publishing. These files automate repository checks, not the security operation of a deployment. This focused operations guide keeps response procedures separate from the [package-version rules](../development/dependency-management.md).

## Quick path

1. Enable/adapt the chosen CI provider and make its vulnerability gate a required check in host-side branch protection. GitHub and Jenkins are references, not managed infrastructure.
2. Review `.github/dependabot.yml` on the default branch, enable updates where the host requires it, and assign reviewers. On another host, configure equivalent update automation.
3. Run `CI=true bash scripts/check-vulnerable-packages.sh` locally or in your pipeline with the .NET 10 SDK and access to the NuGet vulnerability feed.
4. Set the reporting contact, response targets and escalation owner in [SECURITY.md](../../SECURITY.md), then enable the host-side protections below.

## Audit policy: explicit settings versus SDK defaults

`Directory.Build.props` explicitly sets `TreatWarningsAsErrors=true`. It does **not** explicitly set `NuGetAudit`, `NuGetAuditMode`, `NuGetAuditLevel` or a separate `WarningsAsErrors` list for `NU1901`–`NU1904`. The repository has no advisory suppression list. With the .NET 10 SDK/net10.0 targets, the NuGet defaults enable audit (`true`), audit direct **and transitive** packages (`all`), and report severity `low` and above. The global warnings-as-errors policy includes `NU1901`–`NU1904`; those warnings have not been exempted. These defaults are inherited, not pinned properties; recheck them when changing SDK or target framework.

Restore auditing and the explicit list gate are complementary. Restore can reject an affected graph before listing completes; this is an incomplete scan (exit 2), never a clean result. A successful restore alone is not a freshness guarantee for cached advisory data.

## Dependency proposals, not automatic approval

Dependabot proposes weekly updates with an open version-update PR limit of five per ecosystem. NuGet scans `/` and supports the existing Central Package Management layout: versions stay in `Directory.Packages.props`, not project-level `Version` attributes. Minor/patch NuGet and npm updates are grouped; major proposals remain separate unless deliberately held. Security-update grouping/limits are host-controlled separately from version updates. No auto-merge is configured.

| Ecosystem | Directory / coverage |
|---|---|
| `nuget` | `/`: solution/project graphs and CPM versions |
| `github-actions` | `/`: workflow action references |
| `npm` | `/tools/email-templates`: committed package and lock file; regenerate compiled templates when upgrading MJML |
| `docker` | `/`: Dockerfile SDK/runtime tags and image references |
| `docker-compose` | `/`: image tags in the Compose files at the root. Confirmed in the official Dependabot options reference as a separate ecosystem (v2/v3); whether it picks up `docker-compose.full.yml` by name is not verified, so check the first Dependabot run |

There is no Dockerfile or image manifest under `docker/`; `docker/seaweedfs/s3.json` is service configuration, so a second Docker updater there would have nothing to update. Coordinate image tags/digests with Aspire, tests and workflow pre-pulls manually; Dependabot does not synchronize these C# and shell references.

The only ignore rules block **major** version updates for compatibility holds documented beside the corresponding entries in `Directory.Packages.props`:

- `xunit` and `xunit.runner.visualstudio`: the Testing section deliberately holds the v2 test infrastructure pending a dedicated v3 migration.
- `MessagePack`: the Security — CVE pins section requires 2.x for StreamJsonRpc's 2.x API.
- `Microsoft.OpenApi`: the OpenAPI section requires 2.x because the ASP.NET source generator's API shape is incompatible with 3.x.

Patch/minor fixes on held lines remain eligible. A hold is not permission to leave a known vulnerability unresolved; review migration or mitigation if a patched held-line release is unavailable. Other exact CVE pins are minimum patched resolutions, not update exclusions. EF instrumentation is a compatibility-sensitive beta; review proposed changes against EF 10 and monitor for a stable replacement. Keep Aspire packages and JWT/IdentityModel pairs aligned as their CPM comments require.

Proposals run the ordinary PR workflow (email-template consistency, vulnerability gate and test suites); main runs the same vulnerability gate before release. Develop/staging references remain unchanged: adopters requiring every branch release to be gated should add the same step there or enforce promotion through required PR checks. Jenkins adds one `Dependency Security` stage after restore. Review release notes, compatibility and test results before merging, even when a group is green.

Configuration reference: [Dependabot options](https://docs.github.com/en/code-security/dependabot/working-with-dependabot/dependabot-options-reference). The deterministic architecture check uses minimal structural text validation, not a YAML/schema library; no NuGet parser dependency was added. YAML syntax validation does not establish host-side acceptance; verify the update configuration on your repository host during adoption.

## Vulnerability gate and weekly detection

`scripts/check-vulnerable-packages.sh` runs exactly:

```bash
dotnet list ModularMonolith.slnx package --vulnerable --include-transitive
```

It forces English CLI output for stable parsing and `CI=true` to avoid Husky hook installation during implicit restore. The CLI itself may return zero when packages are vulnerable; the wrapper checks direct/transitive advisory rows and prints the original output, including package names. It classifies advisory rows and NU1901-NU1904 audit codes as vulnerable first (with the SDK's default audit settings the restore warns before the table, and under `TreatWarningsAsErrors` that warning fails the restore), then conservatively rejects other warnings/errors, nonzero command status, empty output and unrecognized result tables. Do not call the CI gate with `--input-file`: that optional argument is only an offline parser-test seam for canned English CLI output.

| Exit | Meaning / action |
|---|---|
| `0` | CLI reported no vulnerable packages at its current sources; not a guarantee against unpublished advisories or stale feed/cache data. |
| `1` | Advisory rows or NU1901-NU1904 audit findings; package names/versions and URLs are in stdout, failure summary in stderr. Update or pin the package (see below). |
| `2` | Incomplete scan: command/feed failure, unrecognized output, or invalid invocation. Restore feed/network access or investigate CLI format; never treat it as clean. |

The reference PR and main workflows invoke this script. `security-scheduled.yml` runs it weekly (Monday 06:23 UTC) and supports manual dispatch. Its only permission is `contents: read`; it requires no deployment secrets and does not deploy or publish. GitHub schedules run from the default branch, may be delayed or disabled for inactive repositories, and need an owner watching failures. For Jenkins-only adoption, configure an equivalent weekly job invoking the same script; adding a schedule must not accidentally trigger the reference deploy stages.

## When a gate fails

1. Distinguish an advisory (exit 1 or restore audit error) from an unavailable feed/CLI failure (exit 2). Preserve the log and affected graph; rerun after connectivity is restored, not with audit disabled.
2. Assign the package owner, identify direct versus transitive reachability, and upgrade to a patched release. If no patched parent is available, add a patched CPM version **and a consuming direct reference** as [dependency management](../development/dependency-management.md) explains; a `PackageVersion` alone does not override an unused transitive resolution.
3. Run the gate and applicable tests again; review image/tool pins separately. Do not bypass CI to merge a red group.
4. Suppression is exceptional: record the advisory URL, proof it does not apply, owner, reason and expiry/review date in the change record. Never suppress just to get green. The template adds no suppression mechanism or exception list.

Triage, patch and notification SLAs are adopter-owned: set severity-specific targets and responsible owners in your incident policy and fill the response fields in SECURITY.md. The weekly cron is a detection cadence, **not** an SLA.

## Suspected exploitation: response runbook

1. Receive details privately through [SECURITY.md](../../SECURITY.md); acknowledge using the adopter's target. Avoid public exploit details, tokens or customer data in issues/logs.
2. Escalate active exploitation immediately to the named incident owner. Preserve access-controlled evidence, record affected versions/deployments and assess exposure, not just the dependency's presence.
3. Have the deployment owner contain exposure using approved incident procedures, rotate compromised secrets/sessions as appropriate and coordinate with affected operators. The template team cannot contain adopter infrastructure.
4. Patch/mitigate, rerun checks and deployment smoke tests, and monitor the actual fleet. Agree on private status updates and coordinated disclosure; record residual risk and follow-up work. Do not promise a remediation date without the adopter's decision.

## Adopter-owned protections and explicit gaps

| Option | Why / decision to make |
|---|---|
| Host secret scanning and push protection | Enable GitHub's protections when available for your repository/license, or equivalents on your host. Configure bypass review and incident ownership; these are host settings, not enabled by this template. |
| CodeQL default setup | Consider host-managed static analysis where repository/language/license support permits it. Select scope, permissions and failure policy. No CodeQL job or account is provisioned here. |
| Gitleaks pre-commit or CI | A local/CI scanner can run without an external service account. Adopt a verified version/checksum or full action SHA, baseline and exception-review policy; do not upload secrets to an unreviewed service. No scanner binary/action is installed here. |
| Full commit-SHA action pins | Stronger immutability than mutable major tags, but less readable and requires verified upstream commits plus an update process. Existing reference tags remain unchanged; no unverified SHA was invented. Dependabot's `github-actions` ecosystem can update pinned SHAs too. |
| SBOM and deployment/image scanning | Consider a verified CycloneDX tool and registry/runtime scanners; define ownership, retention and release linkage. No new tool is installed here. |

Existing defenses are not secret scanning: Husky validates commit format and runs unit/architecture tests before push; `.dockerignore` excludes conventional secret paths from build contexts; tracked appsettings must contain no real secrets; startup validates JWT configuration. None detects arbitrary leaked credentials. An exposed secret still needs revocation/rotation even after removing it from a file.

Not provided: live scanning of deployed images, registry/OS vulnerability gates, npm advisory gating (`npm ci` does not fail merely because its audit summary reports issues), SBOM generation, provenance/signing, SAST execution, automatic remediation/merge, private-report host setup, incident notifications, SLA enforcement or fleet containment. Dependency update proposals and a clean NuGet scan do not certify production security.

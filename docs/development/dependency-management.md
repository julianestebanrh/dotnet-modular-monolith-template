# Dependency Management

This repository uses Central Package Management (CPM). Keep package version policy in one place so dependency upgrades are reviewable and consistent.

| File | Allowed content |
|---|---|
| `Directory.Build.props` | Build properties only: target framework, nullable, warnings, and similar build settings. |
| `Directory.Packages.props` | Every NuGet package version. |
| Individual `.csproj` | `<PackageReference Include="Package.Name" />` without `Version=`. |

To add a package:

1. Add `<PackageVersion Include="Package.Name" Version="x.y.z" />` to `Directory.Packages.props`.
2. Add `<PackageReference Include="Package.Name" />` to the consuming project.
3. Do not add `Version=` to the project reference.

For an exceptional per-project version, use `VersionOverride="x.y.z"` on `PackageReference` and document why in a comment. This is a deliberate deviation from CPM, not a shortcut.

## Non-NuGet tooling

Email template compilation uses npm, isolated in `tools/email-templates/`. `mjml` is pinned to an exact version in `package.json` and resolved only through the committed `package-lock.json`; CI installs with `npm ci`. Upgrade it deliberately and commit the regenerated templates with it. `node_modules/` is never committed, packed into the template, or sent to the Docker build context.

## Required pins

- `AWSSDK.S3` is pinned in `Directory.Packages.props` and referenced only by `Shared/Infrastructure`; modules never reference it. The SeaweedFS image used for local development and tests is pinned by version and digest, and is bumped deliberately together with its contract-suite run.
- `Newtonsoft.Json 13.0.4` is pinned for CVE `GHSA-5crp-9r3c-p9vr`; do not downgrade it.
- `System.Security.Cryptography.Pkcs 10.0.13` is pinned for `GHSA-846f-f764-76mx` and `GHSA-2fmv-rv2c-59x7`. MimeKit (through MailKit) still depends on 10.0.0, so `ModularMonolith.Notifications.csproj` references the patched version directly. Remove both once MimeKit ships a patched dependency.
- `MessagePack 2.5.307` is pinned for `GHSA-qhrr-8q5h-9q3h` (transitive through Aspire/StreamJsonRpc, wired by a direct reference in `AppHost.csproj`). Stay on the 2.x line.
- NuGet auditing stays enabled and warnings stay errors. When an advisory has no patched parent package, pin the patched version with a direct reference as above; suppress an advisory only if it provably does not apply, with its URL, a justification, and a review date.
- `OpenTelemetry.Instrumentation.EntityFrameworkCore 1.15.1-beta.1` is the compatible release for EF 10 at this template version. Monitor for a stable replacement.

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

## Required pins

- `Newtonsoft.Json 13.0.4` is pinned for CVE `GHSA-5crp-9r3c-p9vr`; do not downgrade it.
- `OpenTelemetry.Instrumentation.EntityFrameworkCore 1.15.1-beta.1` is the compatible release for EF 10 at this template version. Monitor for a stable replacement.

# Multi-stage build — produces a lean production image.
# Stage 1 (build): restores + publishes with the full SDK.
# Stage 2 (runtime): copies only the published output into the ASP.NET runtime image.

# Base images are pinned by digest for reproducible, scanned builds; Dependabot (docker ecosystem) proposes updates.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
WORKDIR /src
# Skips the Husky git-hook install that Api.csproj runs on restore outside CI (no .git in the image).
ENV CI=true

# Copy solution and project files first — layer-cache the restore step
COPY ModularMonolith.slnx .
COPY Directory.Build.props .
COPY Directory.Packages.props .
COPY src/Api/ModularMonolith.Api.csproj                                         src/Api/
COPY src/AppHost/ModularMonolith.AppHost.csproj                                 src/AppHost/
COPY src/ServiceDefaults/ModularMonolith.ServiceDefaults.csproj                 src/ServiceDefaults/
COPY src/Shared/Domain/ModularMonolith.Shared.Domain.csproj                     src/Shared/Domain/
COPY src/Shared/Application/ModularMonolith.Shared.Application.csproj           src/Shared/Application/
COPY src/Shared/Infrastructure/ModularMonolith.Shared.Infrastructure.csproj     src/Shared/Infrastructure/
COPY src/Shared/Contracts/ModularMonolith.Shared.Contracts.csproj               src/Shared/Contracts/
COPY src/Modules/Identity/ModularMonolith.Identity.csproj                       src/Modules/Identity/
COPY src/Modules/Notifications/ModularMonolith.Notifications.csproj             src/Modules/Notifications/
COPY src/Modules/Administration/ModularMonolith.Administration.csproj           src/Modules/Administration/
#if (IncludePdf)
COPY src/Modules/Files/ModularMonolith.Files.csproj                             src/Modules/Files/
#endif
#if (SampleEnabled)
COPY src/Modules/Certificates/ModularMonolith.Certificates.csproj               src/Modules/Certificates/
#endif
#if (ExampleModule)
COPY src/Modules/Example/ModularMonolith.Example.csproj                         src/Modules/Example/
#endif

RUN dotnet restore src/Api/ModularMonolith.Api.csproj

# Copy the filtered source and publish. .dockerignore excludes local secrets and output;
# supply runtime credentials/certificates at deployment, never via COPY or build args.
COPY . .
RUN dotnet publish src/Api/ModularMonolith.Api.csproj \
    --no-restore \
    -c Release \
    -o /app/publish

# ── Runtime stage ──────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7 AS runtime
WORKDIR /app

# Microsoft rebuilds this base image on its own schedule, so Ubuntu security fixes can lag behind the archive for
# days and the image scan in CI (fixed High/Critical findings fail the build) would block every release. Upgrade the
# OS packages here, as root and before dropping to the non-root user. The digest pin above keeps the base reproducible;
# this layer only applies the patches Ubuntu has already published and becomes a no-op once the base catches up.
RUN apt-get update \
    && apt-get upgrade -y --no-install-recommends \
    && rm -rf /var/lib/apt/lists/*

# Non-root user — never run as root in production. The .NET 8+ images (Ubuntu-based since .NET 10) ship a
# non-root `app` user and expose its numeric id as APP_UID; a numeric USER satisfies Kubernetes runAsNonRoot.
# The images have no addgroup/adduser, so creating a user here would fail the build.
COPY --from=build --chown=app:app /app/publish .
USER $APP_UID

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "ModularMonolith.Api.dll"]

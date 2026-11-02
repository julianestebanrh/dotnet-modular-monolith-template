# Multi-stage build — produces a lean production image.
# Stage 1 (build): restores + publishes with the full SDK.
# Stage 2 (runtime): copies only the published output into the ASP.NET runtime image.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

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
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Non-root user — never run as root in production
RUN addgroup --system --gid 1001 appgroup && \
    adduser  --system --uid 1001 --ingroup appgroup appuser
USER appuser

COPY --from=build --chown=appuser:appgroup /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "ModularMonolith.Api.dll"]

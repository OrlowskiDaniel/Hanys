# syntax=docker/dockerfile:1
#
# Hanys.Web: the public portfolio, dashboard and API.
#
# Build from the repository root (the build needs the other projects and Directory.Build.props):
#   docker build -f src/Hanys.Web/Dockerfile -t hanys-web:local .
# Or through Compose: docker compose --profile app build (from deploy/).
#
# Three stages, so the final image holds only the published app and the ASP.NET runtime:
# no SDK, no source code, no NuGet cache.

# The .NET 10 line, floating on patch releases: a rebuild picks up runtime security fixes.
ARG DOTNET_VERSION=10.0

# ---- 1. restore: project files only, so the package layer is cached until a .csproj changes.
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION}-alpine AS restore
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Hanys.Domain/Hanys.Domain.csproj src/Hanys.Domain/
COPY src/Hanys.Contracts/Hanys.Contracts.csproj src/Hanys.Contracts/
COPY src/Hanys.Application/Hanys.Application.csproj src/Hanys.Application/
COPY src/Hanys.Infrastructure/Hanys.Infrastructure.csproj src/Hanys.Infrastructure/
COPY src/Hanys.Web/Hanys.Web.csproj src/Hanys.Web/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet restore src/Hanys.Web/Hanys.Web.csproj

# ---- 2. publish: compile and publish in Release.
FROM restore AS publish
COPY src/ src/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet publish src/Hanys.Web/Hanys.Web.csproj \
        --configuration Release \
        --no-restore \
        --output /app/publish \
        -p:UseAppHost=false

# ---- 3. runtime: ASP.NET only. Alpine because its busybox wget is enough for the health check.
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-alpine AS runtime
WORKDIR /app

# Where ASP.NET keeps its data protection keys (sign-in and antiforgery cookies). Compose mounts
# a volume here so the keys, and with them everyone's sign-in, survive a container rebuild.
# Created now so the volume starts out owned by the non-root user.
RUN mkdir -p /app/keys && chown "$APP_UID" /app/keys

COPY --from=publish /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DataProtection__KeysPath=/app/keys \
    # Alpine images ship without ICU: dates and numbers are formatted with the invariant culture.
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=true

# The unprivileged 'app' user that the .NET images provide.
USER $APP_UID
EXPOSE 8080

# Liveness only: whether the process answers. Database and Prometheus problems are reported by
# /health/ready; they shouldn't mark the container itself unhealthy.
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
    CMD wget -q -O /dev/null http://127.0.0.1:8080/health/live || exit 1

ENTRYPOINT ["dotnet", "Hanys.Web.dll"]

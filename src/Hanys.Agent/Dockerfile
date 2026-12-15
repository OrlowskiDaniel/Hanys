# syntax=docker/dockerfile:1
#
# Hanys.Agent: the management agent, the only part of Hanys that talks to Docker.
# See docs/management-agent.md.
#
# Build from the repository root:
#   docker build -f src/Hanys.Agent/Dockerfile -t hanys-agent:local .

ARG DOTNET_VERSION=10.0

# ---- 1. restore: project files only, for layer caching.
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION}-alpine AS restore
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Hanys.Contracts/Hanys.Contracts.csproj src/Hanys.Contracts/
COPY src/Hanys.Agent/Hanys.Agent.csproj src/Hanys.Agent/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet restore src/Hanys.Agent/Hanys.Agent.csproj

# ---- 2. publish. Only the two projects the agent is made of; the web app's code never gets in.
FROM restore AS publish
COPY src/Hanys.Contracts/ src/Hanys.Contracts/
COPY src/Hanys.Agent/ src/Hanys.Agent/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet publish src/Hanys.Agent/Hanys.Agent.csproj \
        --configuration Release \
        --no-restore \
        --output /app/publish \
        -p:UseAppHost=false

# ---- 3. runtime.
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-alpine AS runtime
WORKDIR /app
COPY --from=publish /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=true

USER $APP_UID
EXPOSE 8080

# /healthz is the agent's only unauthenticated endpoint and says nothing but "ok".
HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD wget -q -O /dev/null http://127.0.0.1:8080/healthz || exit 1

ENTRYPOINT ["dotnet", "Hanys.Agent.dll"]

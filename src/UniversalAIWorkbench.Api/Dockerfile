# Production image for the API.
#
# Build from the repository root so the build context includes Directory.Packages.props and the
# sibling projects:
#   docker build -f src/UniversalAIWorkbench.Api/Dockerfile -t universal-ai-workbench-api .

# ---- Build ------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project and props files first, so a change to source code does not invalidate the restore layer.
# Restore is the slow step, and it depends only on these.
COPY Directory.Build.props Directory.Packages.props global.json ./
COPY src/UniversalAIWorkbench.Domain/*.csproj src/UniversalAIWorkbench.Domain/
COPY src/UniversalAIWorkbench.Application/*.csproj src/UniversalAIWorkbench.Application/
COPY src/UniversalAIWorkbench.AI/*.csproj src/UniversalAIWorkbench.AI/
COPY src/UniversalAIWorkbench.Infrastructure/*.csproj src/UniversalAIWorkbench.Infrastructure/
COPY src/UniversalAIWorkbench.Api/*.csproj src/UniversalAIWorkbench.Api/
# Every module the API references. Missed when the first module was added, and the local
# verify script could not catch it because it never builds the image - CI did, with
# NETSDK1004 for a project restore had never heard of.
COPY src/UniversalAIWorkbench.Modules.HrPolicy/*.csproj src/UniversalAIWorkbench.Modules.HrPolicy/

RUN dotnet restore src/UniversalAIWorkbench.Api/UniversalAIWorkbench.Api.csproj

COPY src/ src/

RUN dotnet publish src/UniversalAIWorkbench.Api/UniversalAIWorkbench.Api.csproj \
    --configuration Release \
    --no-restore \
    --output /app

# ---- Runtime ----------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Non-root. The base image ships an `app` user; using it means a container escape lands as an
# unprivileged account rather than as root.
USER app

# 8080 rather than 80, because binding below 1024 would require privileges this user does not
# have - which is the point.
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_NOLOGO=true

EXPOSE 8080

COPY --from=build --chown=app:app /app .

# Liveness, not readiness. An orchestrator restarting a container because a database is briefly
# unreachable turns a dependency blip into an outage; readiness is what should remove it from
# the load balancer, and that is a separate probe the orchestrator configures.
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD ["/bin/sh", "-c", "curl -fsS http://localhost:8080/health/live || exit 1"]

ENTRYPOINT ["dotnet", "UniversalAIWorkbench.Api.dll"]

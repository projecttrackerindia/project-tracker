# syntax=docker/dockerfile:1.10
# Images are pinned by digest so every build uses exactly the same base; Dependabot proposes updates.
#
#   docker build -t api .                      → the API (default, last stage)
#   docker build -t migrate --target migrate . → database migrations as one executable (run as a Cloud Run job)

# ---------- Build ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS build
WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
COPY Directory.Build.props ./
COPY src/ProjectTracker.Api/ProjectTracker.Api.csproj src/ProjectTracker.Api/packages.lock.json src/ProjectTracker.Api/
RUN dotnet restore src/ProjectTracker.Api/ProjectTracker.Api.csproj --locked-mode
COPY src/ src/
RUN dotnet publish src/ProjectTracker.Api/ProjectTracker.Api.csproj -c Release -o /out --no-restore /p:UseAppHost=false
# The small final image has no time zone list, and without it every "today" would silently be UTC.
RUN test -e /usr/share/zoneinfo/Asia/Kolkata

# ---------- Migrations bundle ----------
# A self-contained executable that applies pending EF Core migrations and exits. Deploys run it before
# the new API version gets traffic, so the API itself never changes the schema in production.
FROM build AS bundle
RUN dotnet tool install --global dotnet-ef --version 10.0.16
ENV PATH="${PATH}:/root/.dotnet/tools"
RUN dotnet restore src/ProjectTracker.Api/ProjectTracker.Api.csproj -r linux-x64 --locked-mode \
 && dotnet ef migrations bundle --project src/ProjectTracker.Api/ProjectTracker.Api.csproj \
      --configuration Release --runtime linux-x64 --self-contained --output /bundle/efbundle

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0.16-noble-chiseled@sha256:60f122b04983d628ade272415da828786a987d929162c9e73c7e7baf6a8c2871 AS migrate
WORKDIR /app
COPY --from=bundle --chmod=0555 /bundle/efbundle ./efbundle
COPY --from=build /out/appsettings.json ./
# The bundle reads the same settings as the API (ConnectionStrings__Default etc.) from the environment.
# Single-file apps unpack native parts here; /tmp is the only writable place on Cloud Run.
ENV ASPNETCORE_ENVIRONMENT=Production DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/.net
USER 1654:1654
ENTRYPOINT ["./efbundle"]

# ---------- API (default) ----------
# Chiseled (distroless) ASP.NET: no shell, no package manager, runs as a non-root user and needs
# no writable files, so it runs with a read-only root filesystem. Cloud Run checks /health itself
# (see infra/terraform/run.tf); there is no shell here for a Docker HEALTHCHECK command.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled@sha256:b0d2fb5222beaf8dd6501192a8cafbef42a04fcfcc72602ecd4c4e756aacc2fb AS api
WORKDIR /app
COPY --from=build /usr/share/zoneinfo /usr/share/zoneinfo
COPY --from=build /out .
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_GCHeapHardLimitPercent=75 \
    DOTNET_gcServer=0 \
    DOTNET_GCgen0size=0x1000000 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
USER 1654:1654
ENTRYPOINT ["dotnet", "ProjectTracker.Api.dll"]

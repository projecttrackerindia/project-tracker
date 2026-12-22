# syntax=docker/dockerfile:1
# Build: .NET 10 SDK. Run: chiseled (distroless) ASP.NET image — no shell, no package manager, non-root.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/ProjectTracker.Api/ProjectTracker.Api.csproj src/ProjectTracker.Api/
RUN dotnet restore src/ProjectTracker.Api/ProjectTracker.Api.csproj
COPY src/ src/
RUN dotnet publish src/ProjectTracker.Api/ProjectTracker.Api.csproj -c Release -o /out --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /out .
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_GCHeapHardLimitPercent=75
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "ProjectTracker.Api.dll"]

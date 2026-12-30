# syntax=docker/dockerfile:1

# Build stage. SDK image is Ubuntu 24.04 (noble); the published app runs on the chiseled runtime below.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble AS build
WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

COPY global.json ./
COPY src/ src/

# Drop any host-generated bin/obj (e.g. Windows NuGet asset files) that survived the build context.
RUN find src -type d \( -name bin -o -name obj \) -prune -exec rm -rf {} +
RUN dotnet restore src/OpenNTRIP.Web/OpenNTRIP.Web.csproj

RUN dotnet publish src/OpenNTRIP.Web/OpenNTRIP.Web.csproj \
        --configuration Release \
        --output /publish \
        --no-restore \
        -p:UseAppHost=false \
        -p:DebugType=None \
        -p:DebugSymbols=false

# Empty directory published into the image so the named volume inherits app-user ownership.
RUN mkdir -p /data

# Runtime stage: chiseled Ubuntu 24.04, no shell/package manager, non-root app user (uid 1002).
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra AS runtime
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_EnableDiagnostics=0 \
    HOME=/data \
    ConnectionStrings__Caster="Data Source=/data/opentrip.db"

WORKDIR /app
COPY --from=build --chown=1002:1002 /publish ./
COPY --from=build --chown=1002:1002 /data /data

VOLUME ["/data"]
USER $APP_UID

# Informational defaults only. Actual bind addresses/ports come from configuration
# (Ntrip__Address/Port, Management__HttpsAddress/Port, Management__HttpAddress/Port).
EXPOSE 2101 443 80

ENTRYPOINT ["dotnet", "OpenNTRIP.Web.dll"]

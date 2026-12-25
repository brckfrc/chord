# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src

# Copy csproj + lock file and restore dependencies (versions come from packages.lock.json)
COPY ChordAPI.csproj Directory.Build.props packages.lock.json ./
RUN dotnet restore

# Copy everything else and build
COPY . ./
# ImageSharp 4 validates a Six Labors license at Release build time. The license
# is mounted as a BuildKit secret only for this RUN, so it never ends up in any
# image layer (repo is public). CI/deploy pass it via the SIXLABORS_LICENSE
# repository secret; locally: docker build --secret id=sixlabors_lic,src=backend/sixlabors.lic
RUN --mount=type=secret,id=sixlabors_lic,target=/src/sixlabors.lic \
    dotnet publish -c Release -o /app/publish

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS runtime
WORKDIR /app

# Install curl for healthcheck.
# apt-get upgrade: Microsoft'un aspnet taban imaji (10.0: Ubuntu 24.04) dagitimin
# guvenlik yamasindan sonra hemen yeniden derlenmiyor (Ekim 2026: Debian tabanli
# 9.0'in guncel digest'i bile perl-base deb12u3 tasiyordu, yamali deb12u4
# Debian'da cikmisti -> CRITICAL CVE-2026-13221, CyberScan P0). Derleme aninda
# guvenlik guncellemelerini almak,
# Renovate'in digest bump'ini beklemeden bu boslugu kapatir.
RUN apt-get update && apt-get upgrade -y \
    && apt-get install -y curl \
    && rm -rf /var/lib/apt/lists/*

# Copy published app
COPY --from=build /app/publish .

# Expose ports
EXPOSE 80
EXPOSE 443

# Health check
HEALTHCHECK --interval=30s --timeout=3s --start-period=5s --retries=3 \
    CMD curl -f http://localhost:80/health || exit 1

ENTRYPOINT ["dotnet", "ChordAPI.dll"]


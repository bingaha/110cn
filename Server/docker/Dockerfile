# Serve100.Host (DNF110CN game server) — runs on linux-x64, config via mounted
# config/local.json + runtime/docker/server.env + run.sh overrides.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/Serve100.Protocol/Serve100.Protocol.csproj src/Serve100.Protocol/
COPY src/Serve100.Game/Serve100.Game.csproj src/Serve100.Game/
COPY src/Serve100.Infrastructure/Serve100.Infrastructure.csproj src/Serve100.Infrastructure/
COPY src/Serve100.Host/Serve100.Host.csproj src/Serve100.Host/
RUN dotnet restore src/Serve100.Host/Serve100.Host.csproj
COPY src/ src/
RUN dotnet publish src/Serve100.Host/Serve100.Host.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app/srv
COPY --from=build /app/publish .
COPY config/server.json config/server.json
COPY Data/channel_info.etc Data/channel_info.etc
COPY Data/resource-manifest.json Data/resource-manifest.json
COPY Data/Client110Profile.json Data/Client110Profile.json
COPY Data/110CN/ Data/110CN/
COPY docker/entrypoint.sh /app/entrypoint.sh
RUN chmod +x /app/entrypoint.sh
EXPOSE 7001 10019
ENTRYPOINT ["/app/entrypoint.sh"]

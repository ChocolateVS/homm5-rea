# H5Reborn dedicated game server (h5server) for the hosted "Online" games (docs/MULTIPLAYER.md, "Online (hosted server)").
# Build from a source tree holding src/ and Directory.Build.props (deploy/server/deploy.sh sends exactly that):
#   docker build -f deploy/server/Dockerfile -t h5reborn-server .
# The game data is NOT in the image: mount the MMH 5.5 install's files read-only at /gamedata.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/ src/
RUN dotnet publish src/H5.Server/H5.Server.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:8.0
WORKDIR /app
COPY --from=build /app .
# ICU culture data as on a Windows player's PC (culture-aware ordering must match the clients').
ENV LANG=en_US.UTF-8 \
    DOTNET_gcServer=0 \
    H5_SERVER_PORT=27615 \
    H5_SERVER_NAME="H5Reborn server"
# One port: native TCP + WebSocket (HTTP upgrade, any path) + reliable UDP.
EXPOSE 27615/tcp 27615/udp
ENTRYPOINT ["sh", "-c", "exec dotnet h5server.dll --game-dir /gamedata --port \"$H5_SERVER_PORT\" --name \"$H5_SERVER_NAME\" --no-lan \"$@\"", "h5server"]

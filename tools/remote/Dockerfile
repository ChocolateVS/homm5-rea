# Build image for tools/remote/test.sh and tools/remote/web.sh (image h5ci-sdk:<hash of this file + the workload pin>).
# Context: this file + tools/web/workload-rollback.json (tools/remote/lib.sh sends exactly those).
#   .NET SDK 8.0.415 + runtime 8.0.21: builds and runs the solution and its tests exactly as the Windows PCs do
#     (the projects say LangVersion=latest: the .NET 10 compiler reads some of the code differently, e.g. array.Reverse());
#   .NET SDK 10.0.402 + wasm-tools workload pinned as tools/web/setup.sh does (Emscripten 3.1.56; python3 is for
#     Emscripten): the web build (web/game/global.json asks for it). Without a global.json the newest SDK is used, so
#     the test runner (server/in-test.sh) writes one that pins 8.0.
FROM mcr.microsoft.com/dotnet/sdk:8.0.415 AS net8
FROM mcr.microsoft.com/dotnet/sdk:10.0.402
RUN apt-get update && apt-get install -y --no-install-recommends python3 && rm -rf /var/lib/apt/lists/*
COPY workload-rollback.json /tmp/workload-rollback.json
RUN dotnet workload install wasm-tools --from-rollback-file /tmp/workload-rollback.json && dotnet workload list \
 && rm -rf /tmp/NuGetScratch* /root/.nuget
COPY --from=net8 /usr/share/dotnet/sdk/ /usr/share/dotnet/sdk/
COPY --from=net8 /usr/share/dotnet/sdk-manifests/ /usr/share/dotnet/sdk-manifests/
COPY --from=net8 /usr/share/dotnet/templates/ /usr/share/dotnet/templates/
COPY --from=net8 /usr/share/dotnet/packs/ /usr/share/dotnet/packs/
COPY --from=net8 /usr/share/dotnet/shared/ /usr/share/dotnet/shared/
# ICU culture data as on a Windows player's PC (culture-aware ordering must match), no telemetry / first-run noise.
ENV LANG=en_US.UTF-8 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false \
    HOME=/home/ci NUGET_PACKAGES=/nuget
RUN mkdir -p /home/ci /nuget && chmod 1777 /home/ci /nuget && dotnet --list-sdks && dotnet --list-runtimes

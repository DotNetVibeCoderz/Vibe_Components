# CivilEngineering.Net cluster host (coordinator or worker).
# Build from the CivilEngineering.Net folder:
#   docker build -f deploy/Dockerfile -t cenet-cluster:0.2.0 .
# Made by Gravicode Studios, led by Kang Fadhil.

# 1. Rust kernels, CPU build (containers normally have no GPU; the GPU feature is left out).
FROM rust:1-bookworm AS kernels
WORKDIR /src
COPY native/cenet_native/ native/cenet_native/
RUN cargo build --release --manifest-path native/cenet_native/Cargo.toml

# 2. .NET publish.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish tools/CivilEngineering.ClusterHost/CivilEngineering.ClusterHost.csproj \
        -c Release -o /app -p:SkipRustBuild=true -p:UseAppHost=false
COPY --from=kernels /src/native/cenet_native/target/release/libcenet_native.so /app/

# 3. Runtime: ASP.NET Core image, non-root user.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV CENET_CLUSTER_PORT=8080 \
    DOTNET_gcServer=1
EXPOSE 8080
USER $APP_UID
# Probes: GET /healthz (liveness) and GET /readyz (readiness); see deploy/kubernetes.
ENTRYPOINT ["dotnet", "CivilEngineering.ClusterHost.dll"]
CMD ["coordinator"]

# Container image of a Keel host (Native AOT, linux-x64 or linux-arm64), built from the repository root:
#
#   docker build -f deploy/host/Dockerfile --build-arg HOST=Sample.Host     -t keel-sample:dev .
#   docker build -f deploy/host/Dockerfile --build-arg HOST=DemoCenter.Host -t keel-demo:dev .
#   docker buildx build --platform linux/amd64,linux/arm64 -f deploy/host/Dockerfile --build-arg HOST=Sample.Host --build-arg KEEL_VERSION=1.2.3 -t <registry>/keel-sample:1.2.3 --push .
#
# HOST is a folder under samples/ (or set HOST_DIR for an application elsewhere in the tree) whose project has PublishAot=true.
# The ILC compiler does not cross-compile between architectures here: each platform is built natively (an arm64 machine builds
# linux/amd64 under emulation: slower, same output). The final stage is deploy/runtime/Dockerfile's base (keep both in step) plus
# the host's db/ migration history, so the same image runs the web host and `keel migrate apply` (Helm pre-upgrade Job).
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG RUNTIME_IMAGE=ubuntu:24.04

FROM ${SDK_IMAGE} AS build
RUN apt-get update \
 && apt-get install -y --no-install-recommends clang zlib1g-dev \
 && rm -rf /var/lib/apt/lists/*
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
ARG HOST=Sample.Host
ARG HOST_DIR=samples/${HOST}
# Version stamp (`keel version`), e.g. the release tag or `git describe` of the build. Not named VERSION: a build argument is an
# environment variable of the RUN step, and MSBuild would take VERSION as $(Version) (a non-SemVer value breaks the restore).
ARG KEEL_VERSION=0.0.0-dev
ARG TARGETARCH
WORKDIR /src
COPY . .
RUN --mount=type=cache,id=keel-nuget-${TARGETARCH},target=/root/.nuget/packages \
    case "${TARGETARCH:-$(dpkg --print-architecture)}" in amd64) rid=linux-x64 ;; arm64) rid=linux-arm64 ;; *) echo "unsupported arch" >&2; exit 1 ;; esac \
 && dotnet publish "${HOST_DIR}" -c Release -r "$rid" -o /out -p:KeelVersion="${KEEL_VERSION}" -p:DebugType=none -p:StripSymbols=true \
 && rm -f /out/*.dbg /out/*.pdb /out/appsettings.Development.json \
 && cp -r "${HOST_DIR}/db" /out/db \
 && ls -la /out

FROM ${RUNTIME_IMAGE}
RUN apt-get update \
 && apt-get install -y --no-install-recommends tzdata ca-certificates libssl3t64 \
 && rm -rf /var/lib/apt/lists/* \
 && groupadd --system --gid 10001 keel \
 && useradd --system --uid 10001 --gid keel --home-dir /app --shell /usr/sbin/nologin keel \
 && mkdir -p /data/files && chown 10001:10001 /data/files
ARG HOST=Sample.Host
ARG KEEL_VERSION=0.0.0-dev
LABEL org.opencontainers.image.title="keel-${HOST}" org.opencontainers.image.version="${KEEL_VERSION}"
# Urls (not only ASPNETCORE_URLS) because the hosts' appsettings.json set Urls, which outranks ASPNETCORE_* variables.
ENV KEEL_APP=${HOST} \
    Urls=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 \
    Keel__Files__Root=/data/files \
    TZ=UTC
WORKDIR /app
COPY --from=build --chown=root:root --chmod=0755 /out/ /app/
USER 10001:10001
EXPOSE 8080
VOLUME ["/data/files"]
# `docker run <image> keel migrate apply` runs a keel command instead of the web host (same binary, same configuration).
ENTRYPOINT ["/bin/sh", "-c", "exec /app/\"$KEEL_APP\" \"$@\"", "--"]

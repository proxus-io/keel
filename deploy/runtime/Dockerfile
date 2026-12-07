# Runtime image of a Native AOT Keel host on Linux (README "Time zones and locales").
#
# The host keeps InvariantGlobalization (no ICU), so the image carries no libicu. Zone rules come from the OS time zone
# database: tzdata is required, and the host checks it at startup (Keel:Time:RequireTimeZoneData). ca-certificates is needed for
# TLS to PostgreSQL, ClickHouse and the identity provider (with libssl3, which .NET uses for TLS on Linux).
# Ubuntu 24.04 because the .NET 10 SDK image (where the binary is linked) is Ubuntu 24.04: a Native AOT binary needs the glibc of
# its build machine or newer (2.38+), which Debian 12 does not have. deploy/host/Dockerfile builds and packages in one go.
#
# Build the binary for the image's architecture first (inside deploy/aot/Dockerfile or on a Linux machine), then:
#   dotnet publish samples/Sample.Host -c Release -r linux-x64 -o out/app
#   docker build -f deploy/runtime/Dockerfile --build-arg APP=Sample.Host -t keel-sample out/app
# The build context is the publish folder; APP is the executable's name.
FROM ubuntu:24.04

RUN apt-get update \
 && apt-get install -y --no-install-recommends tzdata ca-certificates libssl3t64 \
 && rm -rf /var/lib/apt/lists/* \
 && groupadd --system --gid 10001 keel \
 && useradd --system --uid 10001 --gid keel --home-dir /app --shell /usr/sbin/nologin keel

ARG APP=Sample.Host
ENV KEEL_APP=${APP} \
    ASPNETCORE_URLS=http://+:8080 \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 \
    TZ=UTC

WORKDIR /app
COPY --chown=root:root --chmod=0755 . /app/
USER 10001:10001
EXPOSE 8080
# The host's own zone does not matter (TZ=UTC above only keeps logs consistent): every request resolves its zone from settings.
ENTRYPOINT ["/bin/sh", "-c", "exec /app/\"$KEEL_APP\""]

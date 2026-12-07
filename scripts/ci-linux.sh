#!/usr/bin/env bash
# Runs scripts/ci.sh inside a Linux container (deploy/ci/Dockerfile) on this machine's architecture, without touching the
# working tree: the repo is copied in (no bin/obj/node_modules/artifacts). Integration tests reach Docker through the mounted
# socket (Testcontainers); --network host makes their published ports reachable. Logs land in artifacts/ci-linux.
#
#   scripts/ci-linux.sh [stage]        # stage as in scripts/ci.sh (default: all); e2e is not supported here
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
STAGE=${1:-all}
[[ $STAGE != e2e ]] || { echo "e2e runs on the host or in GitHub Actions, not in ci-linux.sh" >&2; exit 2; }
IMAGE=keel-ci:10.0
OUT=$ROOT/artifacts/ci-linux
mkdir -p "$OUT"
docker build -q -t "$IMAGE" "$ROOT/deploy/ci" > /dev/null
docker run --rm --network host \
  -v /var/run/docker.sock:/var/run/docker.sock \
  -v "$ROOT:/src:ro" -v "$OUT:/out" \
  -v keel-ci-nuget:/root/.nuget/packages -v keel-ci-npm:/root/.npm \
  -e KEEL_CI_OUT=/out -e TESTCONTAINERS_HOST_OVERRIDE=localhost \
  "$IMAGE" bash -c '
    set -euo pipefail
    tar -C /src --exclude=./artifacts --exclude="*/bin" --exclude="*/obj" --exclude="*/node_modules" --exclude=./.idea \
        --exclude="*/test-results" -cf - . | tar -C /work -xf -
    git config --global --add safe.directory /work
    scripts/ci.sh '"$STAGE"

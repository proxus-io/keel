#!/usr/bin/env bash
# Thin wrapper around `keel dev` (see README "Developer loop"): builds the host, then runs the dev loop from its project directory.
#   scripts/dev.sh [flags]          # Sample.Host       (flags: --no-ui --no-watch --no-docker --seed --auto-migrate <name> --dry-run)
#   scripts/dev.sh demo [flags]     # DemoCenter.Host
#   scripts/dev.sh doctor | demo doctor   # read-only prerequisite checks
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
HOST=Sample.Host
if [[ ${1:-} == demo ]]; then HOST=DemoCenter.Host; shift; fi
COMMAND=dev
if [[ ${1:-} == doctor ]]; then COMMAND=doctor; shift; fi
dotnet build "$ROOT/samples/$HOST" -v q -nologo > /dev/null
cd "$ROOT/samples/$HOST"   # keel dev resolves Keel:Database:Directory and Keel:Dev paths against the working directory
exec dotnet "bin/Debug/net10.0/$HOST.dll" keel "$COMMAND" "$@"

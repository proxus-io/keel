#!/usr/bin/env bash
# Native AOT gate (ADR-1; both projects set PublishAot=true themselves — passing it globally would reach the
# netstandard2.0 generator project): publishes Sample.Host and tests/Keel.AotCanary (plus DemoCenter.Host on osx-arm64) for osx-arm64 (host), linux-arm64 and
# linux-x64 (docker; x64 emulated on arm64 machines), counts IL2xxx/IL3xxx trim/AOT diagnostics (must be 0), reports binary
# sizes, runs every canary, measures the linux hosts' cold start in their container, then starts the
# osx-arm64 native host against the local stack (scripts/dev-stack.sh), measures cold start and runs scripts/smoke.sh.
#
#   scripts/aot-check.sh [--skip-linux] [--skip-run]
# Output: $KEEL_AOT_OUT (default <repo>/artifacts/aot): binaries, publish logs and summary.txt.
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
OUT=${KEEL_AOT_OUT:-$ROOT/artifacts/aot}
PORT=${KEEL_AOT_PORT:-5090}
SKIP_LINUX=0; SKIP_RUN=0
for a in "$@"; do
  case $a in --skip-linux) SKIP_LINUX=1 ;; --skip-run) SKIP_RUN=1 ;; *) echo "unknown option $a"; exit 2 ;; esac
done
mkdir -p "$OUT/logs"
SUMMARY=$OUT/summary.txt
: > "$SUMMARY"
FAILED=0
say() { echo "$*" | tee -a "$SUMMARY"; }
ms() { perl -MTime::HiRes=time -e 'printf "%.0f\n", time * 1000'; }
size_mb() { perl -e 'printf "%.1f MB (%d bytes)", (-s $ARGV[0]) / 1048576, -s $ARGV[0]' "$1"; }
il_count() { grep -cE '(warning|error) IL[23][0-9]{3}' "$1" || true; }

publish() { # rid project name
  local rid=$1 project=$2 name=$3 log=$OUT/logs/$3-$1.log
  if dotnet publish "$ROOT/$project" -c Release -r "$rid" -o "$OUT/$rid/$name" > "$log" 2>&1; then
    say "  $rid $name: published, IL2xxx/IL3xxx diagnostics: $(il_count "$log")"
  else
    say "  $rid $name: PUBLISH FAILED, IL2xxx/IL3xxx diagnostics: $(il_count "$log") (see $log)"; FAILED=1
  fi
  [[ $(il_count "$log") -eq 0 ]] || FAILED=1
}

say "== Native AOT check ($(date -u +%Y-%m-%dT%H:%M:%SZ), $(dotnet --version))"
say "-- osx-arm64"
publish osx-arm64 samples/Sample.Host/Sample.Host.csproj host
publish osx-arm64 tests/Keel.AotCanary/Keel.AotCanary.csproj canary
# The Demo Center host (samples/DemoCenter.Host): published for the host RID only, the same zero-diagnostics rule applies.
publish osx-arm64 samples/DemoCenter.Host/DemoCenter.Host.csproj democenter
[[ -f "$OUT/osx-arm64/host/Sample.Host" ]] && say "  host binary:   $(size_mb "$OUT/osx-arm64/host/Sample.Host")"
[[ -f "$OUT/osx-arm64/canary/Keel.AotCanary" ]] && say "  canary binary: $(size_mb "$OUT/osx-arm64/canary/Keel.AotCanary")"
[[ -f "$OUT/osx-arm64/democenter/DemoCenter.Host" ]] && say "  demo center binary: $(size_mb "$OUT/osx-arm64/democenter/DemoCenter.Host")"
if "$OUT/osx-arm64/canary/Keel.AotCanary" > "$OUT/logs/canary-osx-arm64.run.log" 2>&1; then
  say "  canary run: $(tail -n 1 "$OUT/logs/canary-osx-arm64.run.log")"
else
  say "  canary run FAILED: $(tail -n 1 "$OUT/logs/canary-osx-arm64.run.log")"; FAILED=1
fi

# linux <rid> <docker platform>: publishes host + canary inside a native-architecture container (linux-x64 runs emulated on an
# arm64 machine — slow, but the same ILC/linker as a real x64 build), runs the canary, then measures the host's cold start in
# the container (process launch → first /health 200; /health needs no database). Emulated cold starts are not representative.
linux() {
  local rid=$1 platform=$2 image=keel-aot-builder:10.0-${2##*/} dir=$OUT/$1 ok=1
  say "-- $rid (docker $platform, $image = mcr.microsoft.com/dotnet/sdk:10.0 + clang zlib1g-dev)"
  if ! docker build -q --platform "$platform" -t "$image" "$ROOT/deploy/aot" > "$OUT/logs/builder-$rid.log" 2>&1; then
    say "  builder image FAILED (see $OUT/logs/builder-$rid.log)"; FAILED=1; return
  fi
  rm -rf "$dir"; mkdir -p "$dir"
  # The tree is copied without bin/obj so the container never touches the host's restore/build state.
  docker run --rm --platform "$platform" -e RID="$rid" -v "$ROOT:/src:ro" -v "$dir:/out" -v "keel-aot-nuget-${platform##*/}:/root/.nuget/packages" \
      "$image" bash -c '
        set -uo pipefail
        tar -C /src --exclude=./artifacts --exclude="*/bin" --exclude="*/obj" --exclude=./.idea --exclude=./.git --exclude="*/node_modules" -cf - . | tar -C /work -xf -
        status=0
        dotnet publish samples/Sample.Host/Sample.Host.csproj -c Release -r "$RID" -o /out/host > /out/host.log 2>&1 || status=1
        dotnet publish tests/Keel.AotCanary/Keel.AotCanary.csproj -c Release -r "$RID" -o /out/canary > /out/canary.log 2>&1 || status=1
        /out/canary/Keel.AotCanary > /out/canary.run.log 2>&1 || status=1
        : > /out/coldstart.txt
        if [[ -x /out/host/Sample.Host ]]; then
          for run in 1 2 3; do
            t0=$(date +%s%N)
            ASPNETCORE_ENVIRONMENT=Development /out/host/Sample.Host --urls http://127.0.0.1:5091 > /out/host.run$run.log 2>&1 & pid=$!
            elapsed=-1
            while (( ($(date +%s%N) - t0) < 30000000000 )); do
              if curl -fs -o /dev/null http://127.0.0.1:5091/health; then elapsed=$(( ($(date +%s%N) - t0) / 1000000 )); break; fi
              sleep 0.005
            done
            kill $pid 2>/dev/null; wait $pid 2>/dev/null
            echo "$elapsed" >> /out/coldstart.txt
          done
        fi
        exit $status' > "$OUT/logs/docker-$rid.log" 2>&1 || ok=0
  for n in host canary; do
    cp "$dir/$n.log" "$OUT/logs/$n-$rid.log" 2>/dev/null || true
    say "  $rid $n: IL2xxx/IL3xxx diagnostics: $(il_count "$OUT/logs/$n-$rid.log")"
    [[ -s "$OUT/logs/$n-$rid.log" && $(il_count "$OUT/logs/$n-$rid.log") -eq 0 ]] || ok=0
  done
  [[ -f "$dir/host/Sample.Host" ]] && say "  host binary:   $(size_mb "$dir/host/Sample.Host") — $(file -b "$dir/host/Sample.Host" | cut -d, -f1-2)" || ok=0
  [[ -f "$dir/canary/Keel.AotCanary" ]] && say "  canary binary: $(size_mb "$dir/canary/Keel.AotCanary")"
  say "  canary run: $(tail -n 1 "$dir/canary.run.log" 2>/dev/null || echo 'not run')"
  say "  cold start in container, ms (3 runs$([[ $platform == linux/$(docker version -f '{{.Server.Arch}}' 2>/dev/null) ]] || echo ', EMULATED')): $(tr '\n' ' ' < "$dir/coldstart.txt" 2>/dev/null)"
  grep -qx -- -1 "$dir/coldstart.txt" 2>/dev/null && ok=0
  [[ $ok -eq 1 ]] || { say "  $rid FAILED (see $OUT/logs/docker-$rid.log)"; FAILED=1; }
}

if [[ $SKIP_LINUX -eq 0 ]]; then
  linux linux-arm64 linux/arm64
  linux linux-x64 linux/amd64
fi

if [[ $SKIP_RUN -eq 0 ]]; then
  say "-- osx-arm64 native host against the local stack (port $PORT)"
  HOST_BIN=$OUT/osx-arm64/host/Sample.Host
  cold_start() { # label command... — launch → first HTTP 200 from /health, timed inside one python process (no shell/curl overhead)
    local label=$1; shift
    local result
    result=$(ASPNETCORE_ENVIRONMENT=Development python3 -c '
import subprocess, sys, time, urllib.request
log, url, cmd = sys.argv[1], sys.argv[2], sys.argv[3:]
t0 = time.perf_counter()
p = subprocess.Popen(cmd, stdout=open(log, "w"), stderr=subprocess.STDOUT, start_new_session=True)
while time.perf_counter() - t0 < 30:
    try:
        if urllib.request.urlopen(url, timeout=1).status == 200:
            print(p.pid, round((time.perf_counter() - t0) * 1000)); sys.exit(0)
    except Exception:
        time.sleep(0.002)
print(p.pid, -1)' "$OUT/logs/$label.run.log" "http://localhost:$PORT/health" "$@" --urls "http://localhost:$PORT")
    LAST_PID=${result% *}
    local elapsed=${result#* }
    if [[ $elapsed -ge 0 ]]; then say "  $label cold start (process launch → first /health 200): $elapsed ms"; else say "  $label did not start"; FAILED=1; fi
  }
  # JIT baseline for comparison (framework-dependent build of the same host).
  dotnet build "$ROOT/samples/Sample.Host" -c Release > "$OUT/logs/host-jit-build.log" 2>&1
  # Three launches each; the first native launch also pays macOS' first-exec verification of a new binary.
  for run in 1 2 3; do
    cold_start "jit#$run" dotnet "$ROOT/samples/Sample.Host/bin/Release/net10.0/Sample.Host.dll"
    kill "$LAST_PID" 2>/dev/null || true; sleep 0.3
  done
  for run in 1 2 3; do
    cold_start "native#$run" "$HOST_BIN"
    [[ $run -eq 3 ]] || { kill "$LAST_PID" 2>/dev/null || true; sleep 0.3; }
  done
  NATIVE_PID=$LAST_PID
  if bash "$ROOT/scripts/smoke.sh" "http://localhost:$PORT" "$HOST_BIN" > "$OUT/logs/smoke-native.log" 2>&1; then
    say "  smoke: $(tail -n 1 "$OUT/logs/smoke-native.log")"
  else
    say "  smoke FAILED: $(tail -n 1 "$OUT/logs/smoke-native.log") (see $OUT/logs/smoke-native.log)"; FAILED=1
  fi
  RSS_KB=$(ps -o rss= -p "$NATIVE_PID" 2>/dev/null | tr -d ' ' || true)
  [[ -n $RSS_KB ]] && say "  native RSS after smoke: $((RSS_KB / 1024)) MB"
  kill "$NATIVE_PID" 2>/dev/null || true; wait "$NATIVE_PID" 2>/dev/null || true
fi

say "== result: $([[ $FAILED -eq 0 ]] && echo PASS || echo FAIL) (summary: $SUMMARY)"
exit $FAILED

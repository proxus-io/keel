#!/usr/bin/env bash
# HTTP benchmark of the sample host, JIT and Native AOT, same configuration (ASPNETCORE_ENVIRONMENT=Development, local stack):
#   1. builds the JIT host (Release, framework-dependent) and publishes the Native AOT host (osx-arm64; publish time, size and
#      IL2xxx/IL3xxx count recorded), builds the harness (bench/Keel.Bench)
#   2. per host: three cold starts (process launch → first /health 200), a fourth launch that stays up, RSS after start,
#      the harness run (bench/Keel.Bench: warmup, then N iterations at concurrency 1 and 16), peak and final RSS (sampled
#      every 200 ms), then bench/cleanup.sh removes the products the run created
# Needs the benchmark data (bench/load-data.sh).
#
#   bench/run-http.sh <label> [both|jit|aot] [harness args, e.g. --iterations 300 --iterations-c16 800 --only 'lookup']
# Output: bench/results/http-<label>-{jit,aot}.{json,log}, bench/results/host-<label>-{jit,aot}.txt
# Env: KEEL_BENCH_AOT_DIR (default <repo>/artifacts/bench/aot-host), KEEL_BENCH_SKIP_PUBLISH=1 reuses the published binary.
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
LABEL=${1:?usage: bench/run-http.sh <label> [both|jit|aot] [harness args]}
MODE=${2:-both}
shift; [[ $# -gt 0 ]] && shift
OUT=$ROOT/bench/results
AOT_DIR=${KEEL_BENCH_AOT_DIR:-$ROOT/artifacts/bench/aot-host}
mkdir -p "$OUT" "$AOT_DIR"
ms() { perl -MTime::HiRes=time -e 'printf "%.0f\n", time * 1000'; }
export ASPNETCORE_ENVIRONMENT=Development

dotnet build "$ROOT/samples/Sample.Host" -c Release -nologo -v q > /dev/null
dotnet build "$ROOT/bench/Keel.Bench" -c Release -nologo -v q > /dev/null
JIT_CMD=(dotnet "$ROOT/samples/Sample.Host/bin/Release/net10.0/Sample.Host.dll")
AOT_CMD=("$AOT_DIR/Sample.Host")

if [[ $MODE != jit && ${KEEL_BENCH_SKIP_PUBLISH:-0} != 1 ]]; then
  t0=$(ms)
  dotnet publish "$ROOT/samples/Sample.Host" -c Release -r osx-arm64 -o "$AOT_DIR" > "$OUT/publish-$LABEL.log" 2>&1
  t1=$(ms)
  il=$(grep -cE '(warning|error) IL[23][0-9]{3}' "$OUT/publish-$LABEL.log" || true)
  size=$(perl -e 'printf "%.1f MB (%d bytes)", (-s $ARGV[0]) / 1048576, -s $ARGV[0]' "$AOT_DIR/Sample.Host")
  echo "AOT publish (incremental, osx-arm64): $((t1 - t0)) ms, IL2xxx/IL3xxx: $il, binary $size" | tee "$OUT/publish-$LABEL.txt"
fi

cold_start() { # port log command... → prints "<pid> <ms>"
  local port=$1 log=$2; shift 2
  python3 -I -c '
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
print(p.pid, -1)' "$log" "http://localhost:$port/health" "$@" --urls "http://localhost:$port"
}
rss_mb() { ps -o rss= -p "$1" 2>/dev/null | awk '{printf "%.0f", $1 / 1024}'; }

run_host() { # kind port command...
  local kind=$1 port=$2; shift 2
  local report=$OUT/host-$LABEL-$kind.txt starts=() result pid
  for i in 1 2 3; do
    result=$(cold_start "$port" "$OUT/host-$LABEL-$kind.run.log" "$@"); pid=${result% *}
    starts+=("${result#* }"); kill "$pid" 2>/dev/null || true; sleep 0.5
  done
  result=$(cold_start "$port" "$OUT/host-$LABEL-$kind.run.log" "$@"); pid=${result% *}; starts+=("${result#* }")
  sleep 1
  local idle; idle=$(rss_mb "$pid")
  local peak_file; peak_file=$(mktemp)
  ( peak=0; while kill -0 "$pid" 2>/dev/null; do r=$(ps -o rss= -p "$pid" 2>/dev/null | tr -d ' '); [[ -n $r && $r -gt $peak ]] && peak=$r && echo "$peak" > "$peak_file"; sleep 0.2; done ) &
  local sampler=$!
  local status=0
  dotnet "$ROOT/bench/Keel.Bench/bin/Release/net10.0/Keel.Bench.dll" --base "http://localhost:$port" --label "$LABEL-$kind" \
    --out "$OUT/http-$LABEL-$kind.json" "${HARNESS[@]}" 2>&1 | tee "$OUT/http-$LABEL-$kind.log" || status=1
  local after; after=$(rss_mb "$pid")
  local peak; peak=$(awk '{printf "%.0f", $1 / 1024}' "$peak_file")
  kill "$pid" 2>/dev/null || true; wait "$sampler" 2>/dev/null || true; rm -f "$peak_file"
  {
    echo "host: $kind ($*)"
    echo "cold starts (launch → first /health 200, ms): ${starts[*]}"
    echo "RSS MB: after start $idle, peak during run $peak, after run $after"
  } | tee "$report"
  bash "$ROOT/bench/cleanup.sh"
  return $status
}

HARNESS=("$@")
[[ ${#HARNESS[@]} -eq 0 ]] && HARNESS=(--iterations 300 --iterations-c16 800 --warmup 50)
FAILED=0
[[ $MODE == aot ]] || run_host jit 5091 "${JIT_CMD[@]}" || FAILED=1
[[ $MODE == jit ]] || run_host aot 5092 "${AOT_CMD[@]}" || FAILED=1
exit $FAILED

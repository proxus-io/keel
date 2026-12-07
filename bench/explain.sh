#!/usr/bin/env bash
# Captures the real PostgreSQL plans of the benchmark calls: EXPLAIN (ANALYZE, BUFFERS) output of every statement the host
# runs as keel_app — with forced RLS, the tenant setting and the caller's permission predicates — via auto_explain.
#   1. ALTER ROLE keel_app SET session_preload_libraries = 'auto_explain' (+ log_analyze, log_buffers, all statements)
#   2. starts the JIT host (Release) on $PORT, runs the harness once per call (verification + 1 warmup, concurrency 1)
#   3. stops the host, RESETs the role settings, extracts the plans from the container log (slowest first)
# auto_explain is on only for this pass; bench/run-http.sh measures without it.
#
#   bench/explain.sh <label> [harness --only regex]      → bench/results/plans-<label>.txt
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
LABEL=${1:?usage: bench/explain.sh <label> [only-regex]}
ONLY=${2:-}
PORT=${KEEL_BENCH_PORT:-5093}
OUT=$ROOT/bench/results
mkdir -p "$OUT"
COMPOSE=(docker compose -f "$ROOT/deploy/docker-compose.yml")
psql_admin() { "${COMPOSE[@]}" exec -T -e PGPASSWORD=keel-admin-dev postgres psql -h 127.0.0.1 -U postgres -d keel -X -q -v ON_ERROR_STOP=1 "$@"; }

dotnet build "$ROOT/samples/Sample.Host" -c Release -nologo -v q > /dev/null
dotnet build "$ROOT/bench/Keel.Bench" -c Release -nologo -v q > /dev/null

psql_admin <<'SQL'
ALTER ROLE keel_app SET session_preload_libraries = 'auto_explain';
ALTER ROLE keel_app SET auto_explain.log_min_duration = 0;
ALTER ROLE keel_app SET auto_explain.log_analyze = on;
ALTER ROLE keel_app SET auto_explain.log_buffers = on;
ALTER ROLE keel_app SET auto_explain.log_timing = on;
ALTER ROLE keel_app SET auto_explain.log_settings = on;
ALTER ROLE keel_app SET auto_explain.log_parameter_max_length = -1;
SQL
reset_role() { psql_admin -c "ALTER ROLE keel_app RESET ALL" > /dev/null || true; }
trap reset_role EXIT

SINCE=$(date -u +%Y-%m-%dT%H:%M:%SZ)
ASPNETCORE_ENVIRONMENT=Development dotnet "$ROOT/samples/Sample.Host/bin/Release/net10.0/Sample.Host.dll" --urls "http://localhost:$PORT" \
  > "$OUT/plans-$LABEL.host.log" 2>&1 &
HOST_PID=$!
args=(--base "http://localhost:$PORT" --label "explain-$LABEL" --concurrency 1 --warmup 1 --iterations 0)
[[ -n $ONLY ]] && args+=(--only "$ONLY")
dotnet "$ROOT/bench/Keel.Bench/bin/Release/net10.0/Keel.Bench.dll" "${args[@]}" > "$OUT/plans-$LABEL.harness.log" 2>&1 || {
  kill $HOST_PID; echo "harness failed, see $OUT/plans-$LABEL.harness.log"; exit 1; }
kill $HOST_PID; wait $HOST_PID 2>/dev/null || true
bash "$ROOT/bench/cleanup.sh" > /dev/null
sleep 1
docker logs --since "$SINCE" "$("${COMPOSE[@]}" ps -q postgres)" > "$OUT/plans-$LABEL.raw.log" 2>&1

# One entry per distinct statement (the last, i.e. warm, execution), slowest first; set_config batches are dropped.
python3 -I - "$OUT/plans-$LABEL.raw.log" "$OUT/plans-$LABEL.txt" <<'PY'
import re, sys
raw, out = sys.argv[1], sys.argv[2]
start = re.compile(r'^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d+ \w+ \[\d+\] ')
entries, cur = [], None
for line in open(raw, encoding='utf-8', errors='replace'):
    if start.match(line):
        cur = [line.rstrip('\n')]; entries.append(cur)
    elif cur is not None:
        cur.append(line.rstrip('\n'))
plans = {}
for e in entries:
    m = re.search(r'duration: ([\d.]+) ms\s+plan:', e[0])
    if not m: continue
    body = '\n'.join(e[1:])
    q = re.search(r'Query Text: (.*?)(?:\n\s*Query Parameters:|\n\s*\S+.*(?:Scan|Limit|Sort|Aggregate|Insert|Update|Result|Gather|Nested|Hash|Merge|Append|Bitmap|Unique|Materialize|Group|Window|Incremental))', body, re.S)
    text = (q.group(1) if q else body.split('\n')[0]).strip()
    if text.startswith('SELECT set_config'): continue
    key = re.sub(r'\s+', ' ', text)
    first = plans.get(key, (0, 0, None))[1] if key in plans else len(plans)
    runs = plans.get(key, (0, 0, None))[0] + 1
    plans[key] = (runs, first, (float(m.group(1)), body))
with open(out, 'w', encoding='utf-8') as f:
    ordered = sorted(plans.items(), key=lambda kv: -kv[1][2][0])
    f.write(f'# auto_explain (ANALYZE, BUFFERS) as keel_app: {len(ordered)} distinct statements, slowest first (last execution)\n\n')
    for key, (runs, _, (ms, body)) in ordered:
        f.write(f'== {ms:.3f} ms  (executions: {runs})\n{body}\n\n')
print(f'{len(plans)} statements → {out}')
PY

#!/usr/bin/env bash
# Generator / build scale measurement on a synthetic module (bench/scale/gen-synthetic.py) — plan §5.3 "300 entities".
#   bench/scale/run-scale.sh <out-dir outside the repo> [entities=300]
# Measures, writing <out-dir>/summary.txt and logs to <out-dir>/logs:
#   1. clean build of Synthetic.Model + Synthetic.Host, build servers shut down first (cold) and again with warm servers
#   2. no-op incremental build (×3) and a one-entity edit (a member added to Entity150, ×3, each followed by the revert build)
#   3. generator execution time from the compiler (-p:ReportAnalyzer=true, detailed verbosity), module and host
#   4. IDE-style generator timing through Roslyn's GeneratorDriver (bench/Keel.Bench.Generators)
#   5. Native AOT publish (osx-arm64) of the host: time, binary size, IL2xxx/IL3xxx count; the native binary then runs
#      `keel emit ddl` to prove the 300-entity registry works natively
# Keel's own libraries are built by the repository build first; the timings cover the synthetic projects.
set -euo pipefail
export DOTNET_CLI_UI_LANGUAGE=en  # compiler/MSBuild summaries are parsed below
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
OUT=${1:?usage: bench/scale/run-scale.sh <out-dir> [entities]}
N=${2:-300}
mkdir -p "$OUT/logs"
OUT=$(cd "$OUT" && pwd)
SUMMARY=$OUT/summary.txt
: > "$SUMMARY"
say() { echo "$*" | tee -a "$SUMMARY"; }
ms() { perl -MTime::HiRes=time -e 'printf "%.0f\n", time * 1000'; }
median() { printf '%s\n' "$@" | sort -n | awk '{a[NR]=$1} END {print a[int((NR+1)/2)]}'; }
timed() { # log command... → prints elapsed ms, fails loudly
  local log=$1; shift
  local t0; t0=$(ms)
  if ! "$@" > "$log" 2>&1; then echo "FAILED: $* (see $log)" >&2; tail -20 "$log" >&2; exit 1; fi
  echo $(( $(ms) - t0 ))
}

python3 -I "$ROOT/bench/scale/gen-synthetic.py" "$OUT" --entities "$N" | tee -a "$SUMMARY"
say "== $(date -u +%Y-%m-%dT%H:%M:%SZ), dotnet $(dotnet --version), $(sysctl -n machdep.cpu.brand_string 2>/dev/null || uname -m)"
say "synthetic sources: $(cat "$OUT"/Synthetic.Model/Entities/*.cs | wc -l | tr -d ' ') lines in $(ls "$OUT"/Synthetic.Model/Entities | wc -l | tr -d ' ') entity files"

# Keel's own projects (Debug) are built by the repository; restore the synthetic solution once (not timed).
dotnet build "$ROOT/src/Keel.AspNetCore" -nologo -v q > "$OUT/logs/keel-build.log" 2>&1
dotnet build "$ROOT/src/Keel.Tooling" -nologo -v q >> "$OUT/logs/keel-build.log" 2>&1
clean() { rm -rf "$OUT"/Synthetic.Model/bin "$OUT"/Synthetic.Model/obj "$OUT"/Synthetic.Host/bin "$OUT"/Synthetic.Host/obj
          dotnet restore "$OUT/Synthetic.slnx" > "$OUT/logs/restore.log" 2>&1; }

clean; dotnet build-server shutdown > /dev/null 2>&1 || true
say "clean build, cold build servers (model + host): $(timed "$OUT/logs/build-clean-cold.log" dotnet build "$OUT/Synthetic.slnx" --no-restore -nologo) ms"
clean
say "clean build, warm build servers (model + host): $(timed "$OUT/logs/build-clean-warm.log" dotnet build "$OUT/Synthetic.slnx" --no-restore -nologo) ms"
say "  $(grep -E 'Warning\(s\)|Error\(s\)' "$OUT/logs/build-clean-warm.log" | tail -n 2 | tr -s ' ' | tr '\n' ' ')"

noop=(); for i in 1 2 3; do noop+=("$(timed "$OUT/logs/build-noop-$i.log" dotnet build "$OUT/Synthetic.slnx" --no-restore -nologo)"); done
say "no-op incremental build: ${noop[*]} ms (median $(median "${noop[@]}"))"

ENTITY=$OUT/Synthetic.Model/Entities/Entity150.cs
cp "$ENTITY" "$OUT/logs/Entity150.cs.orig"
edit=(); revert=()
for i in 1 2 3; do
  perl -0pi -e 's/\}\s*\z/    public int BenchExtra { get; set; }\n}\n/' "$ENTITY"
  edit+=("$(timed "$OUT/logs/build-edit-$i.log" dotnet build "$OUT/Synthetic.slnx" --no-restore -nologo)")
  cp "$OUT/logs/Entity150.cs.orig" "$ENTITY"
  revert+=("$(timed "$OUT/logs/build-revert-$i.log" dotnet build "$OUT/Synthetic.slnx" --no-restore -nologo)")
done
say "one-entity edit (member added to Entity150), incremental build: ${edit[*]} ms (median $(median "${edit[@]}")); revert: ${revert[*]} ms"

for p in Synthetic.Model Synthetic.Host; do
  dotnet build "$OUT/$p" --no-restore --no-dependencies --no-incremental -nologo -v:d -p:ReportAnalyzer=true > "$OUT/logs/analyzer-$p.log" 2>&1
  say "compiler-reported generator time, $p (--no-incremental, -p:ReportAnalyzer=true):"
  grep -E 'Total (analyzer|generator) execution time|  Keel\.Generators' "$OUT/logs/analyzer-$p.log" \
    | sed -E 's/^[[:space:]]+//; s/ \(TaskId:[0-9]+\)//; s/, Version=.*$//' | sort -u | sed 's/^/    /' | tee -a "$SUMMARY"
done

dotnet build "$ROOT/bench/Keel.Bench.Generators" -c Release -nologo -v q > "$OUT/logs/gen-bench-build.log" 2>&1
say "IDE-style generator timing (Roslyn GeneratorDriver, in-process):"
dotnet "$ROOT/bench/Keel.Bench.Generators/bin/Release/net10.0/Keel.Bench.Generators.dll" "$OUT/Synthetic.Model" --runs 30 \
  | sed 's/^/    /' | tee -a "$SUMMARY"

rm -rf "$OUT/publish"
t=$(timed "$OUT/logs/publish.log" dotnet publish "$OUT/Synthetic.Host" -c Release -r osx-arm64 -o "$OUT/publish" -nologo)
il=$(grep -cE '(warning|error) IL[23][0-9]{3}' "$OUT/logs/publish.log" || true)
size=$(perl -e 'printf "%.1f MB (%d bytes)", (-s $ARGV[0]) / 1048576, -s $ARGV[0]' "$OUT/publish/Synthetic.Host")
say "Native AOT publish (osx-arm64, Release, incl. Release build of the synthetic projects): $t ms, IL2xxx/IL3xxx: $il, binary $size"
rm -rf "$OUT/ddl"
t=$(timed "$OUT/logs/native-emit.log" "$OUT/publish/Synthetic.Host" keel emit ddl "$OUT/ddl")
say "native 'keel emit ddl': $t ms, $(grep -c 'CREATE TABLE' "$OUT/ddl/postgres.sql") PostgreSQL tables, $(grep -c 'FOREIGN KEY' "$OUT/ddl/postgres.sql") foreign keys"

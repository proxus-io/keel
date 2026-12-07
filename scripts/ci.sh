#!/usr/bin/env bash
# Keel CI gates, platform-neutral (GitHub Actions calls this; any runner with bash, .NET SDK (global.json), Node >= 22.12 and,
# for integration tests / aot / e2e, Docker can run it the same way):
#
#   scripts/ci.sh dotnet   # dotnet build Keel.slnx (TreatWarningsAsErrors) + every test project (Integration needs Docker: Testcontainers)
#   scripts/ci.sh web      # npm ci, regenerate the TS clients (must match the committed files), build, vitest
#   scripts/ci.sh lines    # every .cs/.ts/.tsx/.css source file < 500 lines (generated, dist, bin, obj, node_modules excluded)
#   scripts/ci.sh aot      # Native AOT publish of Sample.Host, Keel.AotCanary and DemoCenter.Host for THIS machine's RID,
#                          # 0 IL2xxx/IL3xxx diagnostics, run the canary, /health smoke of the native host (no database needed)
#   scripts/ci.sh deploy   # helm lint + template (+ kubeconform when installed) of deploy/helm/keel, docker build of the Sample.Host
#                          # image (deploy/host/Dockerfile, this machine's arch), /health of the container, image size
#   scripts/ci.sh e2e      # Demo Center Playwright suite against docker compose PostgreSQL + ClickHouse (DEMO_RESET=1)
#   scripts/ci.sh all      # dotnet, web, lines, aot (e2e is separate: it needs the compose stack and ports 5090/5174 free)
#
# Output: $KEEL_CI_OUT (default <repo>/artifacts/ci): logs per stage. Exit code != 0 on the first failing stage.
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
OUT=${KEEL_CI_OUT:-$ROOT/artifacts/ci}
mkdir -p "$OUT"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

step() { echo; echo "== $*"; }
fail() { echo "FAILED: $*" >&2; exit 1; }

rid() {
  local os arch
  case $(uname -s) in Linux) os=linux ;; Darwin) os=osx ;; *) fail "unsupported OS $(uname -s)" ;; esac
  case $(uname -m) in x86_64|amd64) arch=x64 ;; arm64|aarch64) arch=arm64 ;; *) fail "unsupported arch $(uname -m)" ;; esac
  echo "$os-$arch"
}

stage_dotnet() {
  step "dotnet build"
  local rc=0
  dotnet build "$ROOT/Keel.slnx" -c Debug -nologo > "$OUT/dotnet-build.log" 2>&1 || rc=$?
  grep -E " (warning|error) |Warn|Error|Uyarı|Hata" "$OUT/dotnet-build.log" | tail -20 || true
  [[ $rc -eq 0 ]] || fail "dotnet build (see $OUT/dotnet-build.log)"
  step "dotnet test"
  dotnet test "$ROOT/Keel.slnx" --no-build -nologo --logger "trx;LogFilePrefix=keel" --results-directory "$OUT/trx" \
    > "$OUT/dotnet-test.log" 2>&1 || { tail -60 "$OUT/dotnet-test.log"; fail "dotnet test (see $OUT/dotnet-test.log)"; }
  grep -E "(Passed|Failed|Başarılı|Başarısız)!" "$OUT/dotnet-test.log" || true
}

stage_web() {
  cd "$ROOT/web"
  step "npm ci"
  npm ci --no-audit --no-fund > "$OUT/npm-ci.log" 2>&1 || { tail -40 "$OUT/npm-ci.log"; fail "npm ci"; }
  step "generate TS clients (must match the committed files)"
  npm run generate > "$OUT/generate.log" 2>&1 || { tail -40 "$OUT/generate.log"; fail "npm run generate"; }
  npm run generate:demo >> "$OUT/generate.log" 2>&1 || { tail -40 "$OUT/generate.log"; fail "npm run generate:demo"; }
  if git -C "$ROOT" rev-parse --git-dir > /dev/null 2>&1; then
    git -C "$ROOT" diff --exit-code --stat -- web/apps/sample/src/generated web/apps/demo-center/src/generated \
      || fail "generated TS clients are out of date: run npm run generate && npm run generate:demo and commit"
  fi
  step "web build"
  npm run build > "$OUT/web-build.log" 2>&1 || { tail -60 "$OUT/web-build.log"; fail "npm run build"; }
  step "web test"
  npm test > "$OUT/web-test.log" 2>&1 || { tail -80 "$OUT/web-test.log"; fail "npm test"; }
  grep -E "Tests +[0-9]+" "$OUT/web-test.log" || true
  # Again in a DST zone and a comma-decimal machine locale: catches code that reads the machine's zone or locale (~2 s).
  step "web test (TZ=America/Chicago, LANG=de_DE.UTF-8)"
  (cd packages/keel-react && TZ=America/Chicago LANG=de_DE.UTF-8 LC_ALL=de_DE.UTF-8 KEEL_TEST_TZ=America/Chicago npx vitest run) \
    > "$OUT/web-test-tz.log" 2>&1 || { tail -80 "$OUT/web-test-tz.log"; fail "npm test (TZ=America/Chicago)"; }
}

stage_lines() {
  step "500-line rule"
  local over
  over=$(cd "$ROOT" && find src tests samples web/packages web/apps \
      \( -name node_modules -o -name bin -o -name obj -o -name generated -o -name dist -o -name test-results \) -prune -o \
      -type f \( -name '*.cs' -o -name '*.ts' -o -name '*.tsx' -o -name '*.css' \) -print0 \
    | xargs -0 wc -l | awk '$1 > 500 && $2 != "total"')
  [[ -z $over ]] || { echo "$over"; fail "files over 500 lines"; }
  echo "ok"
}

stage_aot() {
  local r; r=$(rid)
  local dir=$OUT/aot/$r status=0
  step "Native AOT publish ($r)"
  mkdir -p "$dir"
  for p in "samples/Sample.Host/Sample.Host.csproj host" "tests/Keel.AotCanary/Keel.AotCanary.csproj canary" \
           "samples/DemoCenter.Host/DemoCenter.Host.csproj democenter"; do
    set -- $p
    local log=$dir/$2.log
    if dotnet publish "$ROOT/$1" -c Release -r "$r" -o "$dir/$2" > "$log" 2>&1; then :; else status=1; fi
    local il; il=$(grep -cE '(warning|error) IL[23][0-9]{3}' "$log" || true)
    echo "  $2: publish exit $([[ $status -eq 0 ]] && echo 0 || echo 1), IL2xxx/IL3xxx diagnostics: $il"
    [[ $il -eq 0 ]] || status=1
    [[ $status -eq 0 ]] || { grep -E 'error|IL[23][0-9]{3}' "$log" | head -20; fail "AOT publish of $2 ($log)"; }
  done
  ls -la "$dir/host/Sample.Host" | awk '{printf "  host binary: %.1f MB\n", $5/1048576}'
  step "AOT canary"
  "$dir/canary/Keel.AotCanary" > "$dir/canary.run.log" 2>&1 || { tail -30 "$dir/canary.run.log"; fail "AOT canary"; }
  tail -n 1 "$dir/canary.run.log"
  step "native host /health smoke"
  local port=${KEEL_CI_AOT_PORT:-5099} pid ok=0
  (cd "$dir/host" && ASPNETCORE_ENVIRONMENT=Development ./Sample.Host --urls "http://127.0.0.1:$port" > "$dir/host.run.log" 2>&1) &
  pid=$!
  for _ in $(seq 1 100); do
    if curl -fs -o /dev/null "http://127.0.0.1:$port/health"; then ok=1; break; fi
    sleep 0.1
  done
  pkill -P "$pid" 2>/dev/null || true; kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true
  [[ $ok -eq 1 ]] || { tail -30 "$dir/host.run.log"; fail "native host did not answer /health"; }
  echo "  /health 200"
}

stage_deploy() {
  local chart=$ROOT/deploy/helm/keel dir=$OUT/deploy
  mkdir -p "$dir"
  step "helm lint / template"
  command -v helm > /dev/null || fail "helm is not installed"
  helm lint "$chart" > "$dir/helm-lint.log" 2>&1 || { cat "$dir/helm-lint.log"; fail "helm lint"; }
  helm template keel "$chart" > "$dir/default.yaml" || fail "helm template (defaults)"
  helm template keel "$chart" --set ui.enabled=true --set ingress.enabled=true --set bootstrap.enabled=true \
    --set autoscaling.enabled=true --set existingSecret=keel > "$dir/full.yaml" || fail "helm template (all features)"
  echo "  lint ok, $(grep -c '^kind:' "$dir/full.yaml") resources with every feature on"
  if command -v kubeconform > /dev/null; then
    kubeconform -strict -summary "$dir/default.yaml" "$dir/full.yaml" || fail "kubeconform"
  fi
  step "host image (deploy/host/Dockerfile, Sample.Host)"
  local image=keel-ci-deploy:sample name=keel-ci-deploy-$$ port=${KEEL_CI_DEPLOY_PORT:-5097} ok=0
  docker build -f "$ROOT/deploy/host/Dockerfile" --build-arg HOST=Sample.Host --build-arg KEEL_VERSION=ci -t "$image" "$ROOT" \
    > "$dir/docker-build.log" 2>&1 || { tail -40 "$dir/docker-build.log"; fail "docker build"; }
  echo "  image: $(docker image inspect -f '{{.Size}}' "$image" | awk '{printf "%.0f MB", $1/1000000}')"
  docker run -d --name "$name" -p "127.0.0.1:$port:8080" --read-only --tmpfs /tmp \
    -e Keel__Auth__Authority=https://sso.invalid/realms/keel "$image" > /dev/null
  for _ in $(seq 1 100); do
    if curl -fs -o /dev/null "http://127.0.0.1:$port/health"; then ok=1; break; fi
    sleep 0.1
  done
  docker logs "$name" > "$dir/container.log" 2>&1 || true
  docker rm -f "$name" > /dev/null
  [[ $ok -eq 1 ]] || { tail -30 "$dir/container.log"; fail "container did not answer /health"; }
  echo "  /health 200 ($(docker run --rm "$image" keel version))"
}

stage_e2e() {
  cd "$ROOT/web"
  step "Playwright browser"
  npx playwright install --with-deps chromium > "$OUT/playwright-install.log" 2>&1 || { tail -30 "$OUT/playwright-install.log"; fail "playwright install"; }
  # A production build served by vite preview (Playwright reuses it on :5174): the dev server compiles every module on first
  # visit, which on a 2-core runner made the suite run past the job timeout. It also tests what users get (chunking, tree shaking).
  step "Demo Center production build + preview"
  npm run build -w @keel/demo-center > "$OUT/e2e-build.log" 2>&1 || { tail -40 "$OUT/e2e-build.log"; fail "demo-center build"; }
  (cd apps/demo-center && npx vite preview --port 5174 --strictPort > "$OUT/e2e-preview.log" 2>&1) &
  local preview=$!
  for _ in $(seq 1 60); do curl -fs -o /dev/null http://localhost:5174 && break; sleep 1; done
  step "Demo Center e2e (DEMO_RESET=1)"
  local rc=0
  # Streamed (tee) so a CI log shows progress even when the job is cancelled.
  DEMO_RESET=1 npm run e2e:demo 2>&1 | tee "$OUT/e2e.log" || rc=$?
  pkill -P "$preview" 2>/dev/null || true; kill "$preview" 2>/dev/null || true
  grep -E "✘|passed|failed|flaky" "$OUT/e2e.log" | tail -30 || true
  grep -qE "^\s+[0-9]+ failed" "$OUT/e2e.log" && rc=1
  [[ $rc -eq 0 ]] || fail "e2e (see $OUT/e2e.log and web/apps/demo-center/test-results)"
}

case ${1:-all} in
  dotnet) stage_dotnet ;;
  web) stage_web ;;
  lines) stage_lines ;;
  aot) stage_aot ;;
  deploy) stage_deploy ;;
  e2e) stage_e2e ;;
  all) stage_dotnet; stage_web; stage_lines; stage_aot ;;
  *) echo "usage: scripts/ci.sh dotnet|web|lines|aot|deploy|e2e|all" >&2; exit 2 ;;
esac
echo; echo "== ci ${1:-all}: PASS"

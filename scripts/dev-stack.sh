#!/usr/bin/env bash
# Brings up the local stack (deploy/docker-compose.yml) and prepares it for the sample host:
#   PostgreSQL roles (`keel bootstrap-roles`, idempotent), migrations (`keel migrate apply`; `keel migrate diff` first when the
#   model changed and KEEL_MIGRATION=<name> is set), ClickHouse schema plus the host's restricted user keel_host with tenant
#   row policies (`keel ch apply` as the admin user keel) and demo data (`keel seed`, re-runnable; it also re-applies the demo
#   product owners, e.g. sam's products after an upgrade). Realm changes: recreate Keycloak (see deploy/docker-compose.yml).
#   scripts/dev-stack.sh            # up + migrate + seed
#   scripts/dev-stack.sh down       # stop (volumes kept); `down -v` removes the data
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
COMPOSE=(docker compose -f "$ROOT/deploy/docker-compose.yml")
if [[ ${1:-} == down ]]; then shift; "${COMPOSE[@]}" down "$@"; exit 0; fi

"${COMPOSE[@]}" up -d --wait
export ASPNETCORE_ENVIRONMENT=Development
dotnet build "$ROOT/samples/Sample.Host" -v q -nologo > /dev/null
HOST=(dotnet "$ROOT/samples/Sample.Host/bin/Debug/net10.0/Sample.Host.dll")
cd "$ROOT/samples/Sample.Host"   # keel migrate uses ./db (Keel:Database:Directory)
"${HOST[@]}" keel bootstrap-roles
if [[ -n ${KEEL_MIGRATION:-} ]]; then "${HOST[@]}" keel migrate diff "$KEEL_MIGRATION"; fi
"${HOST[@]}" keel migrate apply
"${HOST[@]}" keel ch apply
"${HOST[@]}" keel seed
echo "Stack ready. Run the host:  ASPNETCORE_ENVIRONMENT=Development dotnet run --project samples/Sample.Host"

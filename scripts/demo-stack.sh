#!/usr/bin/env bash
# Prepares the Keel Demo Center (samples/DemoCenter.Host, database keel_demo) on the local stack (deploy/docker-compose.yml):
#   scripts/demo-stack.sh up       # PostgreSQL + ClickHouse running? → create keel_demo if missing, roles, migrations, ClickHouse
#                                  # database demo + user keel_demo_host (`keel ch apply`), demo seed incl. telemetry catch-up (re-runnable)
#   scripts/demo-stack.sh reset    # DROP DATABASE keel_demo WITH (FORCE) and ClickHouse database demo, then up (deterministic data for e2e)
# Only the postgres / clickhouse services are started when they are not running; running containers are never recreated, and no
# other database (keel, keel_try, ClickHouse telemetry, ...) is touched. KEEL_MIGRATION=<name> runs `keel migrate diff <name>` before applying.
# Then: ASPNETCORE_ENVIRONMENT=Development dotnet run --project samples/DemoCenter.Host   (API :5090)
#       cd web && npm run dev:demo                                                          (UI  :5174)
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
COMPOSE=(docker compose -f "$ROOT/deploy/docker-compose.yml")
DB=keel_demo
ch_admin() { "${COMPOSE[@]}" exec -T clickhouse clickhouse-client --user keel --password keel-dev "$@"; }
psql_admin() { "${COMPOSE[@]}" exec -T postgres psql -U postgres -d postgres -v ON_ERROR_STOP=1 -tA "$@"; }

for service in postgres clickhouse; do
  if [[ -z $("${COMPOSE[@]}" ps --status running -q "$service" 2>/dev/null) ]]; then "${COMPOSE[@]}" up -d --wait "$service"; fi
done

case ${1:-up} in
  reset)
    psql_admin -c "DROP DATABASE IF EXISTS $DB WITH (FORCE)" > /dev/null; echo "Dropped $DB."
    ch_admin --query "DROP DATABASE IF EXISTS demo SYNC"; echo "Dropped ClickHouse database demo." ;;
  up) ;;
  *) echo "usage: scripts/demo-stack.sh up|reset" >&2; exit 2 ;;
esac

if ! psql_admin -c "SELECT 1 FROM pg_database WHERE datname = '$DB'" | grep -q 1; then
  psql_admin -c "CREATE DATABASE $DB" > /dev/null
  echo "Created $DB."
fi

export ASPNETCORE_ENVIRONMENT=Development
dotnet build "$ROOT/samples/DemoCenter.Host" -v q -nologo > /dev/null
HOST=(dotnet "$ROOT/samples/DemoCenter.Host/bin/Debug/net10.0/DemoCenter.Host.dll")
cd "$ROOT/samples/DemoCenter.Host"   # keel migrate uses ./db (Keel:Database:Directory)
"${HOST[@]}" keel bootstrap-roles     # idempotent; grants CONNECT on keel_demo (KeelAdmin points at it)
if [[ -n ${KEEL_MIGRATION:-} ]]; then "${HOST[@]}" keel migrate diff "$KEEL_MIGRATION"; fi
"${HOST[@]}" keel migrate apply
"${HOST[@]}" keel ch apply             # database demo, tables, user keel_demo_host with tenant row policies (as admin keel)
"${HOST[@]}" keel demo seed
echo "Demo stack ready (database $DB)."

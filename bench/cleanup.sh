#!/usr/bin/env bash
# Removes the products the harness' "create" call added to the benchmark tenant (SKU "NEW-…"), so every run starts from
# the same 1,000,000 rows, then refreshes the planner statistics. Runs as keel_owner with the tenant set (forced RLS).
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
TENANT=${KEEL_BENCH_TENANT:-44444444-4444-4444-8444-444444444444}
docker compose -f "$ROOT/deploy/docker-compose.yml" exec -T -e PGPASSWORD=keel-owner-dev postgres \
  psql -h 127.0.0.1 -U keel_owner -d keel -X -q -At -v ON_ERROR_STOP=1 \
  -c "SELECT set_config('app.tenant_id', '$TENANT', false)" \
  -c "DELETE FROM inventory.product WHERE sku LIKE 'NEW-%'" \
  -c "VACUUM (ANALYZE) inventory.product" \
  -c "SELECT 'products in bench tenant: ' || count(*) FROM inventory.product" | tail -n 1

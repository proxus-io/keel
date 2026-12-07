#!/usr/bin/env bash
# Loads the benchmark volume into the local stack (deploy/docker-compose.yml, prepared by scripts/dev-stack.sh):
#   PostgreSQL  1,000,000 Product rows (+ 200 categories, 20 warehouses, 2,000 devices) in the benchmark tenant, generated
#               server-side with generate_series as keel_owner (bench/sql/pg-bench-data.sql), then VACUUM (ANALYZE).
#   ClickHouse  100,000,000 SensorReading rows for the same tenant via INSERT … SELECT FROM numbers() as the admin user
#               (bench/sql/ch-bench-data.sql), then OPTIMIZE TABLE … FINAL.
# Re-runnable: a store that already holds the expected row count is skipped; --reset reloads it. Other tenants are untouched.
#
#   bench/load-data.sh [--reset] [--pg-only | --ch-only]
# Env: KEEL_BENCH_TENANT (default 44444444-4444-4444-8444-444444444444), KEEL_BENCH_PRODUCTS (1000000),
#      KEEL_BENCH_READINGS (100000000), KEEL_CH_URL (http://localhost:58123), KEEL_CH_ADMIN (keel:keel-dev).
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/.." && pwd)
TENANT=${KEEL_BENCH_TENANT:-44444444-4444-4444-8444-444444444444}
PRODUCTS=${KEEL_BENCH_PRODUCTS:-1000000}
READINGS=${KEEL_BENCH_READINGS:-100000000}
CH_URL=${KEEL_CH_URL:-http://localhost:58123}
CH_AUTH=${KEEL_CH_ADMIN:-keel:keel-dev}
RESET=0; DO_PG=1; DO_CH=1
for a in "$@"; do
  case $a in --reset) RESET=1 ;; --pg-only) DO_CH=0 ;; --ch-only) DO_PG=0 ;; *) echo "unknown option $a"; exit 2 ;; esac
done
ms() { perl -MTime::HiRes=time -e 'printf "%.0f\n", time * 1000'; }
# psql inside the postgres container as keel_owner (password from deploy/postgres/init, local stack only).
psql_owner() { docker compose -f "$ROOT/deploy/docker-compose.yml" exec -T -e PGPASSWORD=keel-owner-dev postgres \
  psql -h 127.0.0.1 -U keel_owner -d keel -X -q -At -v ON_ERROR_STOP=1 "$@"; }
ch() { curl -sS --fail-with-body -u "$CH_AUTH" "$CH_URL/" --data-binary @-; }

if [[ $DO_PG -eq 1 ]]; then
  have=$(psql_owner -c "SELECT set_config('app.tenant_id', '$TENANT', false)" -c "SELECT count(*) FROM inventory.product" | tail -n 1)
  if [[ $RESET -eq 0 && $have -ge $PRODUCTS ]]; then
    echo "PostgreSQL: tenant $TENANT already has $have products, skipped (--reset reloads)."
  else
    echo "PostgreSQL: loading $PRODUCTS products into tenant $TENANT (had $have) ..."
    t0=$(ms)
    psql_owner -v tenant="$TENANT" -v products="$PRODUCTS" < "$ROOT/bench/sql/pg-bench-data.sql" | sed 's/^/  /'
    t1=$(ms)
    psql_owner -c "VACUUM (ANALYZE) inventory.category, inventory.warehouse, inventory.product, telemetry.device"
    t2=$(ms)
    echo "PostgreSQL: insert $((t1 - t0)) ms, VACUUM (ANALYZE) $((t2 - t1)) ms."
  fi
  psql_owner -c "SELECT 'product table ' || pg_size_pretty(pg_table_size('inventory.product')) || ', indexes ' || pg_size_pretty(pg_indexes_size('inventory.product'))"
fi

if [[ $DO_CH -eq 1 ]]; then
  have=$(echo "SELECT count() FROM telemetry.sensor_reading WHERE tenant_id = toUUID('$TENANT')" | ch)
  if [[ $RESET -eq 0 && $have -ge $READINGS ]]; then
    echo "ClickHouse: tenant $TENANT already has $have readings, skipped (--reset reloads)."
  else
    if [[ $have -gt 0 ]]; then
      echo "ClickHouse: deleting $have existing readings of tenant $TENANT ..."
      echo "ALTER TABLE telemetry.sensor_reading DELETE WHERE tenant_id = toUUID('$TENANT') SETTINGS mutations_sync = 2" | ch
    fi
    echo "ClickHouse: inserting $READINGS readings ..."
    t0=$(ms)
    sed -e "s/{tenant}/$TENANT/g" -e "s/{rows}/$READINGS/g" "$ROOT/bench/sql/ch-bench-data.sql" | grep -v '^--' | ch
    t1=$(ms)
    echo "OPTIMIZE TABLE telemetry.sensor_reading FINAL" | ch
    t2=$(ms)
    echo "ClickHouse: insert $((t1 - t0)) ms, OPTIMIZE FINAL $((t2 - t1)) ms."
  fi
  echo "SELECT 'readings ' || toString(count()) || ', devices ' || toString(uniqExact(device_id)) || ', metrics ' || toString(uniqExact(metric))
          || ', from ' || toString(min(timestamp)) || ' to ' || toString(max(timestamp))
        FROM telemetry.sensor_reading WHERE tenant_id = toUUID('$TENANT') FORMAT TSVRaw" | ch
  echo "SELECT 'table on disk ' || formatReadableSize(sum(bytes_on_disk)) || ' (uncompressed ' || formatReadableSize(sum(data_uncompressed_bytes))
          || '), parts ' || toString(count()) FROM system.parts WHERE database = 'telemetry' AND table = 'sensor_reading' AND active FORMAT TSVRaw" | ch
fi

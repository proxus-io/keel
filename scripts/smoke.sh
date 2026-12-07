#!/usr/bin/env bash
# Smoke-tests a running Keel sample host against the seeded local stack (scripts/dev-stack.sh).
#   scripts/smoke.sh <base-url> <keel-command...>
#   e.g. scripts/smoke.sh http://localhost:5080 dotnet samples/Sample.Host/bin/Debug/net10.0/Sample.Host.dll
#        scripts/smoke.sh http://localhost:5080 artifacts/aot/osx-arm64/Sample.Host
# <keel-command> is used to mint development tokens (`keel dev-token`); it must see the Development settings.
# Set SMOKE_KEYCLOAK=0 to skip the Keycloak password-grant check.
set -euo pipefail
BASE=${1:?base url}; shift
KEEL=("$@")
[[ ${#KEEL[@]} -gt 0 ]] || { echo "usage: $0 <base-url> <keel-command...>"; exit 2; }
export ASPNETCORE_ENVIRONMENT=${ASPNETCORE_ENVIRONMENT:-Development}

TENANT_A=11111111-1111-1111-1111-111111111111
TENANT_B=22222222-2222-2222-2222-222222222222
ADMIN=a0000000-0000-4000-8000-000000000001
ALICE=a0000000-0000-4000-8000-000000000002
BOB=a0000000-0000-4000-8000-000000000003
VICTOR=a0000000-0000-4000-8000-000000000004
TINA=a0000000-0000-4000-8000-000000000005
SAM=a0000000-0000-4000-8000-000000000006
INACCESSIBLE_COST="Unknown or inaccessible field 'Cost'."

PASS=0; FAIL=0
ok()   { PASS=$((PASS + 1)); echo "  ok   $*"; }
bad()  { FAIL=$((FAIL + 1)); echo "  FAIL $*"; echo "       last body: $(head -c 300 "$OUT")"; }
check(){ local name=$1 expected=$2 actual=$3; if [[ "$actual" == "$expected" ]]; then ok "$name"; else bad "$name (expected '$expected', got '$actual')"; fi; }

token() { "${KEEL[@]}" keel dev-token --user "$1" --tenant "$2" --roles "$3" --name "$4" | tail -n 1; }
# req METHOD PATH TOKEN [BODY] -> writes body to $OUT, prints status
OUT=$(mktemp); HDR=$(mktemp); trap 'rm -f "$OUT" "$HDR"' EXIT
req() {
  local method=$1 path=$2 tok=$3 body=${4:-}
  local args=(-s -o "$OUT" -D "$HDR" -w '%{http_code}' -X "$method" "$BASE$path")
  [[ -n "$tok" ]] && args+=(-H "Authorization: Bearer $tok")
  [[ -n "$body" ]] && args+=(-H 'Content-Type: application/json' --data-binary "$body")
  curl "${args[@]}"
}

echo "Smoke test against $BASE"
ADMIN_T=$(token $ADMIN $TENANT_A Administrator admin)
ALICE_T=$(token $ALICE $TENANT_A Sales alice)
BOB_T=$(token $BOB $TENANT_B Manager bob)
VICTOR_T=$(token $VICTOR $TENANT_A Viewer victor)
TINA_T=$(token $TINA $TENANT_A TelemetryOperator tina)

check "health" 200 "$(req GET /health '')"
check "problem carries a traceId" 1 "$(req GET /api/data/Inventory.Product/00000000-0000-4000-8000-000000000000 "$ADMIN_T" >/dev/null; jq '.traceId | length > 0 | if . then 1 else 0 end' "$OUT")"
check "no token -> 401" 401 "$(req GET /api/meta '')"
check "garbage token -> 401" 401 "$(req GET /api/meta 'not-a-jwt')"

check "meta (admin)" 200 "$(req GET /api/meta "$ADMIN_T")"
ETAG=$(grep -i '^etag:' "$HDR" | tr -d '\r' | cut -d' ' -f2-)
check "meta admin entities" 12 "$(jq '.entities | length' "$OUT")"
check "inherited [EntityBase] member in meta" "Inventory.Inspection.CreatedAt" "$(jq -r '.entities[] | select(.id=="Inventory.Inspection") | .members[] | select(.name=="CreatedAt") | .id' "$OUT")"
check "meta 304 with If-None-Match" 304 "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $ADMIN_T" -H "If-None-Match: $ETAG" "$BASE/api/meta")"
check "meta (alice/Sales)" 200 "$(req GET /api/meta "$ALICE_T")"
check "meta Sales cannot read Product.Cost" false "$(jq '.entities[] | select(.id=="Inventory.Product") | .members[] | select(.name=="Cost") | .canRead' "$OUT")"
check "meta Sales list view without Cost" 0 "$(jq '[.entities[] | select(.id=="Inventory.Product") | .listView.columns[] | select(.=="Cost")] | length' "$OUT")"
check "meta Sales has no Device" 0 "$(jq '[.entities[] | select(.id=="Telemetry.Device")] | length' "$OUT")"
check "meta (victor/Viewer) no SensorReading" 0 "$(req GET /api/meta "$VICTOR_T" >/dev/null; jq '[.entities[] | select(.id=="Telemetry.SensorReading")] | length' "$OUT")"

check "query products (admin)" 200 "$(req POST /api/data/Inventory.Product/query "$ADMIN_T" '{"take":100,"sort":[{"field":"Name"}]}')"
check "admin sees 40 products" 40 "$(jq '.rows | length' "$OUT")"
check "query products (alice)" 200 "$(req POST /api/data/Inventory.Product/query "$ALICE_T" '{"take":100}')"
check "alice (Sales: type-level Read) sees 40 products" 40 "$(jq '.rows | length' "$OUT")"
check "alice rows carry no Cost" 0 "$(jq '[.rows[] | select(has("Cost"))] | length' "$OUT")"
check "filter on unreadable Cost -> 400" 400 "$(req POST /api/data/Inventory.Product/query "$ALICE_T" '{"filter":{"field":"Cost","op":"gt","value":1}}')"
MSG_COST=$(jq -r .detail "$OUT")
check "unreadable field message" "$INACCESSIBLE_COST" "$MSG_COST"
req POST /api/data/Inventory.Product/query "$ALICE_T" '{"filter":{"field":"Bogus","op":"gt","value":1}}' >/dev/null
check "unknown field message" "Unknown or inaccessible field 'Bogus'." "$(jq -r .detail "$OUT")"
check "group by Status (admin)" 200 "$(req POST /api/data/Inventory.Product/query "$ADMIN_T" '{"groupBy":"Status","aggregates":[{"field":"Price","fn":"sum"}]}')"
check "3 status groups" 3 "$(jq '.groups | length' "$OUT")"
check "lookup categories" 200 "$(req GET '/api/data/Inventory.Category/lookup?search=to&take=5' "$ALICE_T")"
check "lookup finds Tools" '"Tools"' "$(jq -c '[.items[].Name] | map(select(.=="Tools")) | .[0]' "$OUT")"

check "query products (bob, tenant B)" 200 "$(req POST /api/data/Inventory.Product/query "$BOB_T" '{"take":1}')"
PRODUCT_A=$(req POST /api/data/Inventory.Product/query "$ADMIN_T" '{"take":1}' >/dev/null; jq -r '.rows[0].Id' "$OUT")
check "get product (admin)" 200 "$(req GET /api/data/Inventory.Product/$PRODUCT_A "$ADMIN_T")"
check "cross-tenant get -> 404" 404 "$(req GET /api/data/Inventory.Product/$PRODUCT_A "$BOB_T")"
owned_query() { printf '{"filter":{"field":"OwnerId","op":"%s","value":"%s"},"take":1}' "$1" "$ALICE"; }
NOT_ALICES=$(req POST /api/data/Inventory.Product/query "$ADMIN_T" "$(owned_query ne)" >/dev/null; jq -r '.rows[0].Id' "$OUT")
check "Sales reads a foreign product" 200 "$(req GET /api/data/Inventory.Product/$NOT_ALICES "$ALICE_T")"
check "Sales writes a foreign product -> 404" 404 "$(req PATCH /api/data/Inventory.Product/$NOT_ALICES "$ALICE_T" '{"stock":1}')"
ALICES=$(req POST /api/data/Inventory.Product/query "$ADMIN_T" "$(owned_query eq)" >/dev/null; jq -r '.rows[0].Id' "$OUT")
check "Sales writes own product" 200 "$(req PATCH /api/data/Inventory.Product/$ALICES "$ALICE_T" '{"stock":7}')"
HANDOVER=$(printf '{"ownerId":"%s"}' "$BOB")
check "Sales hands own product away -> 403" 403 "$(req PATCH /api/data/Inventory.Product/$ALICES "$ALICE_T" "$HANDOVER")"
check "Sales may not create Category -> 403" 403 "$(req POST /api/data/Inventory.Category "$ALICE_T" '{"name":"Nope"}')"
FOREIGN_NEW=$(printf '{"name":"Smoke foreign","sku":"SMOKE-F","ownerId":"%s"}' "$BOB")
check "Sales creates a product for someone else -> 403" 403 "$(req POST /api/data/Inventory.Product "$ALICE_T" "$FOREIGN_NEW")"

# Live updates (GET /api/events, SSE): victor's stream hears alice's customer writes as ids only — never values.
SSE=$(mktemp); trap 'rm -f "$OUT" "$HDR" "$SSE"; [[ -n ${SSE_PID:-} ]] && kill "$SSE_PID" 2>/dev/null || true' EXIT
curl -s -N -H "Authorization: Bearer $VICTOR_T" -H 'Accept: text/event-stream' "$BASE/api/events" > "$SSE" & SSE_PID=$!; disown "$SSE_PID"
for _ in $(seq 1 50); do grep -q '^event: hello' "$SSE" 2>/dev/null && break; sleep 0.1; done
check "events stream says hello" 1 "$(grep -c '^event: hello' "$SSE")"
check "create customer (alice)" 201 "$(req POST /api/data/Inventory.Customer "$ALICE_T" '{"name":"Smoke Ltd","email":"smoke@example.com","country":"TR","creditLimit":1500.5}')"
CUSTOMER=$(jq -r .Id "$OUT")
check "location header" "/api/data/Inventory.Customer/$CUSTOMER" "$(grep -i '^location:' "$HDR" | tr -d '\r' | cut -d' ' -f2-)"
check "patch customer" 200 "$(req PATCH /api/data/Inventory.Customer/$CUSTOMER "$ALICE_T" '{"country":"DE"}')"
check "patched value" DE "$(jq -r .Country "$OUT")"
check "delete customer" 204 "$(req DELETE /api/data/Inventory.Customer/$CUSTOMER "$ALICE_T")"
check "deleted -> 404" 404 "$(req GET /api/data/Inventory.Customer/$CUSTOMER "$ALICE_T")"
for _ in $(seq 1 50); do [[ $(grep -c '"op":"delete"' "$SSE") -ge 1 ]] && break; sleep 0.1; done
check "events: create, update, delete of the customer" 3 "$(grep -c "\"entity\":\"Inventory.Customer\",\"op\":\"[a-z]*\",\"ids\":\[\"$CUSTOMER\"\]" "$SSE")"
check "events carry no values" 0 "$(grep -c 'Smoke Ltd' "$SSE")"
kill "$SSE_PID" 2>/dev/null || true

DEVICE=$(req POST /api/data/Telemetry.Device/query "$TINA_T" '{"take":1}' >/dev/null; jq -r '.rows[0].Id' "$OUT")
TO=$(date -u +%Y-%m-%dT%H:%M:%SZ)
FROM=$(date -u -v-2d +%Y-%m-%dT%H:%M:%SZ 2>/dev/null || date -u -d '2 days ago' +%Y-%m-%dT%H:%M:%SZ)
RANGE_Q=$(printf '{"from":"%s","to":"%s","take":50,"filter":{"field":"DeviceId","op":"eq","value":"%s"}}' "$FROM" "$TO" "$DEVICE")
check "telemetry query (tina)" 200 "$(req POST /api/telemetry/Telemetry.SensorReading/query "$TINA_T" "$RANGE_Q")"
check "telemetry rows" 50 "$(jq '.rows | length' "$OUT")"
check "telemetry without range -> 400" 400 "$(req POST /api/telemetry/Telemetry.SensorReading/query "$TINA_T" '{"take":5}')"
INGEST=$(printf '[{"deviceId":"%s","metric":"temperature","value":22.5,"quality":192,"timestamp":"%s"}]' "$DEVICE" "$TO")
check "telemetry ingest (tina)" 202 "$(req POST /api/telemetry/Telemetry.SensorReading "$TINA_T" "$INGEST")"
check "ingested rows" 1 "$(jq .rows "$OUT")"
check "viewer may not read telemetry -> 403" 403 "$(req POST /api/telemetry/Telemetry.SensorReading/query "$VICTOR_T" "$RANGE_Q")"

if [[ "${SMOKE_KEYCLOAK:-1}" == "1" ]]; then
  KC=$(curl -s -X POST http://localhost:58080/realms/keel/protocol/openid-connect/token \
    -d grant_type=password -d client_id=keel-test -d client_secret=keel-test-secret -d username=alice -d password=keel -d scope=openid | jq -r .access_token)
  check "keycloak token (alice) meta" 200 "$(req GET /api/meta "$KC")"
  check "keycloak roles mapped" '["Sales"]' "$(jq -c .roles "$OUT")"
  check "keycloak token query" 200 "$(req POST /api/data/Inventory.Product/query "$KC" '{"take":100}')"
  check "keycloak alice sees 40 products" 40 "$(jq '.rows | length' "$OUT")"
  SAM_KC=$(curl -s -X POST http://localhost:58080/realms/keel/protocol/openid-connect/token \
    -d grant_type=password -d client_id=keel-test -d client_secret=keel-test-secret -d username=sam -d password=keel -d scope=openid | jq -r .access_token)
  check "keycloak token query (sam, SalesRep)" 200 "$(req POST /api/data/Inventory.Product/query "$SAM_KC" '{"take":100}')"
  check "sam sees only his 10 products" 10 "$(jq '.rows | length' "$OUT")"
  check "sam owns every visible product" "[\"$SAM\"]" "$(jq -c '[.rows[].OwnerId] | unique' "$OUT")"
  check "sam never sees Cost" 0 "$(jq '[.rows[] | select(has("Cost"))] | length' "$OUT")"
  check "sam cannot read alice's product -> 404" 404 "$(req GET /api/data/Inventory.Product/$ALICES "$SAM_KC")"
fi

echo "smoke: $PASS passed, $FAIL failed"
[[ $FAIL -eq 0 ]]

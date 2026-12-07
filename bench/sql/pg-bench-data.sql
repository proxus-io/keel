-- Keel benchmark data (PostgreSQL): one dedicated tenant with :products Product rows (default 1,000,000), 200 categories,
-- 20 warehouses and 2,000 devices (the same device ids as the ClickHouse readings, see ch-bench-data.sql).
-- Run as keel_owner (forced RLS applies to the owner too, so every statement runs with app.tenant_id set):
--   psql -v tenant=44444444-4444-4444-8444-444444444444 -v products=1000000 -f bench/sql/pg-bench-data.sql
-- Re-runnable: the tenant's rows are deleted first (other tenants are untouched). Deterministic through setseed()
-- except the uuidv7() product ids. bench/load-data.sh wraps this and VACUUM ANALYZEs afterwards.
--
-- Distributions (Product):
--   Name     "<Adjective> <Material> <Noun> <n>"  17 × 13 × 23 words; "Bolt" ≈ 4.3 %, "Copper Bolt" ≈ 0.33 % of rows
--   Price    log-uniform 1 .. 10,000 (2 decimals); Cost 40–80 % of Price
--   Status   Draft 10 %, Active 80 %, Discontinued 10 %
--   Category NULL 5 %, otherwise uniform over 200 categories
--   OwnerId  25 owners round-robin (4 % each): admin, alice, sam (SalesRep) and 22 synthetic users
--   ReleasedOn NULL 30 %; Attributes jsonb on 20 % of rows; UpdatedAt spread over 700 days
\set ON_ERROR_STOP on
\if :{?products}
\else
  \set products 1000000
\endif

BEGIN;
SELECT set_config('app.tenant_id', :'tenant', true) AS tenant;
SELECT setseed(0.4242);

DELETE FROM inventory.stock_movement;
DELETE FROM telemetry.device;
DELETE FROM inventory.product;
DELETE FROM inventory.warehouse;
DELETE FROM inventory.category;

-- Deterministic ids: cccccccc-… categories, eeeeeeee-… warehouses, dddddddd-… devices (n = 0-based index in hex).
INSERT INTO inventory.category (tenant_id, id, name, code, description)
SELECT :'tenant'::uuid,
       ('cccccccc-0000-4000-8000-' || lpad(to_hex(g), 12, '0'))::uuid,
       (ARRAY['Fasteners','Hand Tools','Power Tools','Electrical','Plumbing','Safety','Office','Garden','Lighting','Storage'])[1 + g % 10]
           || ' ' || (g / 10 + 1),
       'C' || lpad(g::text, 4, '0'),
       CASE WHEN g % 3 = 0 THEN NULL ELSE 'Benchmark category ' || g END
FROM generate_series(0, 199) AS g;

INSERT INTO inventory.warehouse (tenant_id, id, name, code, city)
SELECT :'tenant'::uuid,
       ('eeeeeeee-0000-4000-8000-' || lpad(to_hex(g), 12, '0'))::uuid,
       'Warehouse ' || (g + 1),
       'W' || lpad(g::text, 3, '0'),
       (ARRAY['Istanbul','Ankara','Izmir','Bursa','Antalya'])[1 + g % 5]
FROM generate_series(0, 19) AS g;

INSERT INTO telemetry.device (tenant_id, id, name, serial_number, warehouse_id, installed_on)
SELECT :'tenant'::uuid,
       ('dddddddd-0000-4000-8000-' || lpad(to_hex(g), 12, '0'))::uuid,
       'Sensor ' || lpad((g + 1)::text, 4, '0'),
       'SN-' || lpad(g::text, 8, '0'),
       ('eeeeeeee-0000-4000-8000-' || lpad(to_hex(g % 20), 12, '0'))::uuid,
       date '2024-01-01' + g % 700
FROM generate_series(0, 1999) AS g;

WITH s AS (
    SELECT g, random() AS r1, random() AS r2, random() AS r3, random() AS r4, random() AS r5, random() AS r6, random() AS r7
    FROM generate_series(1, :products) AS g
), p AS (
    SELECT s.*, round(exp(r1 * ln(10000.0))::numeric, 2) AS price FROM s
)
INSERT INTO inventory.product
    (tenant_id, id, name, sku, price, cost, stock, status, category_id, owner_id, released_on, attributes, updated_at)
SELECT :'tenant'::uuid,
       uuidv7(),
       (ARRAY['Heavy','Light','Compact','Industrial','Premium','Basic','Smart','Classic','Rugged','Slim','Pro','Eco',
              'Mini','Mega','Ultra','Standard','Precision'])[1 + g % 17]
           || ' ' || (ARRAY['Steel','Copper','Brass','Aluminium','Plastic','Rubber','Titanium','Oak','Glass','Carbon',
                            'Nylon','Zinc','Ceramic'])[1 + (g / 17) % 13]
           || ' ' || (ARRAY['Bolt','Nut','Screw','Washer','Hinge','Bracket','Pipe','Valve','Cable','Switch','Socket',
                            'Drill','Hammer','Wrench','Saw','Clamp','Lamp','Fan','Pump','Filter','Gauge','Hose','Tape'])
                     [1 + (g / 221) % 23]
           || ' ' || g,
       'BX-' || lpad(g::text, 7, '0'),
       price,
       round(price * (0.4 + r2 * 0.4)::numeric, 4),
       floor(r3 * 500)::int,
       CASE WHEN r4 < 0.1 THEN 0 WHEN r4 < 0.9 THEN 1 ELSE 2 END,
       CASE WHEN r5 < 0.05 THEN NULL
            ELSE ('cccccccc-0000-4000-8000-' || lpad(to_hex(floor(r5 * 1000)::int % 200), 12, '0'))::uuid END,
       CASE g % 25
            WHEN 0 THEN 'a0000000-0000-4000-8000-000000000001'::uuid  -- admin
            WHEN 1 THEN 'a0000000-0000-4000-8000-000000000002'::uuid  -- alice
            WHEN 2 THEN 'a0000000-0000-4000-8000-000000000006'::uuid  -- sam (SalesRep)
            ELSE ('b0000000-0000-4000-8000-' || lpad(to_hex(g % 25), 12, '0'))::uuid END,
       CASE WHEN r6 < 0.3 THEN NULL ELSE date '2018-01-01' + floor(r6 * 3200)::int END,
       CASE WHEN g % 5 = 0
            THEN jsonb_build_object('color', (ARRAY['red','green','blue','black'])[1 + g % 4], 'weightKg', round((r7 * 50)::numeric, 2))
       END,
       timestamptz '2026-12-01 00:00:00+00' - r7 * interval '700 days'
FROM p;

SELECT count(*) AS products,
       count(*) FILTER (WHERE category_id IS NULL) AS null_category,
       count(*) FILTER (WHERE owner_id = 'a0000000-0000-4000-8000-000000000006') AS sam_owned
FROM inventory.product;
COMMIT;

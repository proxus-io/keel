# Keel Sprint 1 — measurements (Stage C)

Measured on 2026-12-04 against the local stack (`deploy/docker-compose.yml`). This file covers the plan's §5.3 exit criteria
(p95 list queries on 1M PostgreSQL rows and 100M ClickHouse rows, generator/build time at 300 entities) and §7.6
(a benchmark harness that compares JIT with Native AOT). Every number below was observed in a run whose raw output is in
`bench/results/` (JSON + logs). Numbers quoted without a file came from the shell commands described next to them.

## Machine and software

| | |
|---|---|
| CPU | Apple M4 Max, 14 cores (10 performance + 4 efficiency) |
| RAM | 36 GB |
| OS | macOS 26.6.2 (25G83), arm64 |
| Containers | OrbStack (Docker 29.4.0), VM with 14 CPUs / 15.7 GiB. Other unrelated containers were running (idle lab simulators, another ClickHouse) |
| PostgreSQL | 18.7 (`postgres:18`), **image defaults**: shared_buffers 128 MB, work_mem 4 MB, max_parallel_workers_per_gather 2, effective_cache_size 4 GB, random_page_cost 4 |
| ClickHouse | 26.8.54.12 (`clickhouse/clickhouse-server:26.8`), defaults (max_threads 14, keep_alive_timeout 30 s) |
| .NET | SDK 10.0.100. JIT host on the installed shared runtime 10.0.0; AOT host built from the 10.0.15 runtime/ILCompiler packs (`Directory.Build.targets`), so the two hosts do not run the exact same runtime patch |
| Host config | `ASPNETCORE_ENVIRONMENT=Development` for both, Server GC + DATAS (`System.GC.Server=true`, `DynamicAdaptationMode=1`), Npgsql 11.0.0 pool max 50, dev-token auth |
| Client | `bench/Keel.Bench` (.NET 10 JIT) on the same machine: client, host and both databases share the 14 cores |

## Data volume (`bench/load-data.sh`)

Benchmark tenant `44444444-4444-4444-8444-444444444444`; the demo tenants A/B are untouched.

| Store | Content | Load | Size |
|---|---|---|---|
| PostgreSQL | 1,000,000 `Product` (+200 categories, 20 warehouses, 2,000 devices), via `generate_series` as `keel_owner` with the tenant set (forced RLS) | insert 10.5 s, `VACUUM (ANALYZE)` 0.45 s | table 176 MB, indexes 55 MB before / 135 MB after the display index (`ixd_product_name` alone is 80 MB) |
| ClickHouse | 100,000,000 `SensorReading`: 2,000 devices × 10 metrics × 5,000 samples over 90 days ending 2026-12-04T00:00Z, via `INSERT … SELECT FROM numbers()` | insert 6.5 s, `OPTIMIZE … FINAL` 8.8 s | 698.6 MiB on disk (4.94 GiB uncompressed), 4 parts |

Product distributions (`bench/sql/pg-bench-data.sql`):
- Price is log-uniform between 1 and 10,000.
- Status: Draft 10 %, Active 80 %, Discontinued 10 %.
- Category: NULL 5 %, otherwise uniform over 200 categories.
- ReleasedOn NULL 30 %; Attributes jsonb on 20 % of rows.
- Names are "Adjective Material Noun n": "bolt" matches about 4.3 % of rows and "copper bolt" about 0.33 %.
- 25 owners in round-robin (4 % each). The SalesRep caller `sam` owns 40,000 rows, spread evenly over the heap.

## How to reproduce

```bash
scripts/dev-stack.sh                         # stack up, migrations, seed
bench/load-data.sh                           # 1M products + 100M readings (skips what is present; --reset reloads)
bench/run-http.sh <label> [both|jit|aot]     # JIT + AOT: publish, cold start, RSS, harness → bench/results/http-<label>-*.json
bench/explain.sh <label>                     # real plans (auto_explain ANALYZE/BUFFERS as keel_app) → bench/results/plans-<label>.txt
python3 bench/report.py hosts <label>        # tables below; `compare <before> <after> <jit|aot>` for before/after
bench/scale/run-scale.sh <dir outside repo>  # 300-entity generator/build/AOT measurements → <dir>/summary.txt
```

How the harness measures (`bench/Keel.Bench`):
- Dev tokens: `admin` (Administrator) and `sam` (SalesRep, a0000000-…-0006). Sam has Read and Write only where `OwnerId = currentUserId`, and Cost is read-denied for him.
- Setup goes through the API: 1,000 visible ids (sorted by Price, so they are spread over the table), the page-49 cursor, and category ids.
- Each call is verified once before it is measured. The checks are written into the JSON; for example, every SalesRep row is his own and has no Cost.
- Each call is then run 50 times as warmup, followed by 300 requests at concurrency 1 and 800 requests at concurrency 16.
- Latency is measured client-side and includes reading the whole response body. Percentiles are nearest-rank; req/s is requests divided by wall time.
- Products the run creates (`NEW-…` SKUs) are deleted afterwards and the table is VACUUM-ANALYZEd (`bench/cleanup.sh`).
- Hosts listen on 5091 (JIT, `dotnet …/Release/…/Sample.Host.dll`) and 5092 (AOT, `artifacts/bench/aot-host/Sample.Host`).

## 1. HTTP latency: JIT vs Native AOT (1M products, 100M readings)

These are the final numbers: the display index from §3 is applied (`after` run, `bench/results/http-after-{jit,aot}.json`).
Both hosts use the same configuration, data and harness, and run one after the other. "errors" counts unexpected statuses.
Times are in ms.

Concurrency 1 (n = 300 per call)

| caller | call | JIT p50 | JIT p95 | JIT p99 | JIT req/s | AOT p50 | AOT p95 | AOT p99 | AOT req/s | errors |
|---|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|
| admin | list first page | 1.42 | 1.63 | 1.75 | 688 | 0.65 | 0.76 | 0.86 | 1503 | 0 |
| admin | sort Price desc | 86.22 | 90.74 | 94.09 | 12 | 87.91 | 93.11 | 96.40 | 11 | 0 |
| admin | contains Name | 0.68 | 0.85 | 1.20 | 1408 | 0.68 | 0.85 | 0.90 | 1417 | 0 |
| admin | keyset page 50 | 0.65 | 0.95 | 1.73 | 1344 | 0.65 | 0.75 | 0.90 | 1513 | 0 |
| admin | group Status sum(Price) | 48.77 | 52.99 | 59.00 | 20 | 48.28 | 51.77 | 53.23 | 21 | 0 |
| admin | lookup open | 0.35 | 0.45 | 0.54 | 2714 | 0.40 | 0.55 | 0.65 | 2425 | 0 |
| admin | lookup search | 3.13 | 4.54 | 5.60 | 298 | 3.27 | 4.24 | 4.93 | 296 | 0 |
| admin | get by id | 0.50 | 0.93 | 1.23 | 1724 | 0.44 | 0.60 | 1.24 | 2117 | 0 |
| admin | patch | 1.04 | 2.52 | 3.10 | 730 | 1.06 | 1.39 | 2.02 | 896 | 0 |
| admin | create | 2.26 | 4.48 | 21.64 | 318 | 1.15 | 1.52 | 2.02 | 834 | 0 |
| salesrep | list first page | 0.81 | 1.00 | 1.42 | 1171 | 0.79 | 0.92 | 1.00 | 1236 | 0 |
| salesrep | sort Price desc | 28.39 | 31.71 | 36.46 | 35 | 28.21 | 30.58 | 32.16 | 35 | 0 |
| salesrep | contains Name | 10.34 | 13.00 | 13.86 | 93 | 10.20 | 11.56 | 12.39 | 97 | 0 |
| salesrep | keyset page 50 | 0.89 | 1.00 | 1.11 | 1110 | 0.88 | 1.01 | 1.18 | 1113 | 0 |
| salesrep | group Status sum(Price) | 26.77 | 29.71 | 31.85 | 37 | 25.59 | 28.17 | 32.24 | 39 | 0 |
| salesrep | lookup open | 0.71 | 1.10 | 1.27 | 1236 | 0.54 | 0.66 | 0.74 | 1849 | 0 |
| salesrep | lookup search | 25.85 | 28.02 | 29.30 | 38 | 26.14 | 29.03 | 32.35 | 38 | 0 |
| salesrep | get by id | 0.50 | 0.79 | 0.87 | 1756 | 0.42 | 0.61 | 1.07 | 2183 | 0 |
| salesrep | patch | 3.15 | 5.44 | 6.27 | 365 | 2.10 | 6.08 | 8.86 | 397 | 0 |
| salesrep | create | 1.42 | 4.27 | 5.73 | 449 | 2.17 | 7.18 | 19.12 | 314 | 0 |
| admin | tele 1h one device | 3.19 | 4.10 | 4.50 | 303 | 3.04 | 4.27 | 7.55 | 308 | 0 |
| admin | tele 24h all devices p1 | 3.41 | 4.51 | 6.46 | 278 | 3.53 | 4.27 | 4.88 | 277 | 0 |
| admin | tele 7d group Metric avg(Value) | 95.38 | 100 | 104 | 10 | 94.46 | 99.68 | 102 | 10 | 0 |

Concurrency 16 (n = 800 per call)

| caller | call | JIT p50 | JIT p95 | JIT p99 | JIT req/s | AOT p50 | AOT p95 | AOT p99 | AOT req/s | errors |
|---|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|
| admin | list first page | 2.55 | 3.66 | 4.09 | 5966 | 1.78 | 2.51 | 2.87 | 8655 | 0 |
| admin | sort Price desc | 390 | 589 | 624 | 41 | 322 | 579 | 610 | 42 | 0 |
| admin | contains Name | 1.81 | 2.54 | 3.25 | 8458 | 1.77 | 2.50 | 3.15 | 8660 | 0 |
| admin | keyset page 50 | 1.83 | 2.59 | 4.41 | 8298 | 1.76 | 2.39 | 4.31 | 8636 | 0 |
| admin | group Status sum(Price) | 204 | 350 | 382 | 71 | 249 | 348 | 377 | 70 | 0 |
| admin | lookup open | 1.29 | 1.51 | 1.65 | 12331 | 1.24 | 1.52 | 1.71 | 12739 | 0 |
| admin | lookup search | 6.00 | 10.58 | 12.82 | 2486 | 6.08 | 11.16 | 13.97 | 2420 | 0 |
| admin | get by id | 1.34 | 2.74 | 3.05 | 10129 | 1.22 | 1.49 | 1.73 | 12866 | 0 |
| admin | patch | 4.48 | 7.50 | 8.38 | 3445 | 2.66 | 3.67 | 4.13 | 5935 | 0 |
| admin | create | 4.36 | 9.77 | 12.02 | 3200 | 2.92 | 4.03 | 6.86 | 5308 | 0 |
| salesrep | list first page | 2.12 | 3.70 | 4.31 | 7005 | 2.19 | 3.94 | 6.24 | 6751 | 0 |
| salesrep | sort Price desc | 154 | 240 | 303 | 105 | 144 | 217 | 238 | 112 | 0 |
| salesrep | contains Name | 10.45 | 23.62 | 33.40 | 1310 | 9.82 | 21.83 | 26.04 | 1430 | 0 |
| salesrep | keyset page 50 | 2.08 | 3.92 | 5.17 | 7020 | 1.87 | 3.22 | 4.94 | 7800 | 0 |
| salesrep | group Status sum(Price) | 148 | 223 | 248 | 112 | 136 | 205 | 219 | 119 | 0 |
| salesrep | lookup open | 1.34 | 2.99 | 3.33 | 10134 | 1.21 | 1.88 | 2.38 | 12438 | 0 |
| salesrep | lookup search | 148 | 215 | 238 | 113 | 128 | 206 | 221 | 120 | 0 |
| salesrep | get by id | 1.30 | 1.88 | 2.21 | 11827 | 1.31 | 1.88 | 2.53 | 11667 | 0 |
| salesrep | patch | 4.45 | 10.30 | 196 | 1832 | 4.72 | 16.18 | 44.96 | 2437 | 0 |
| salesrep | create | 4.17 | 6.07 | 42.86 | 3251 | 4.13 | 6.56 | 7.15 | 3741 | 0 |
| admin | tele 1h one device | 7.56 | 13.20 | 16.15 | 1997 | 7.24 | 12.69 | 15.27 | 2065 | 0 |
| admin | tele 24h all devices p1 | 13.17 | 24.11 | 30.13 | 1128 | 12.35 | 21.93 | 26.85 | 1216 | 0 |
| admin | tele 7d group Metric avg(Value) | 1082 | 1360 | 1503 | 15 | 1078 | 1369 | 1480 | 15 | 0 |

The telemetry calls were measured again after the ClickHouse client change in §4.3 (`http-final-tele-*.json`). The values are
practically unchanged: JIT / AOT p95 at c=1 is 3.67 / 3.60 ms (1 h, one device), 4.69 / 5.97 ms (24 h first page) and
101.6 / 101.9 ms (7-day group). There were 0 errors on both hosts, warmup included.

### Host process

| | JIT (framework-dependent, Release) | Native AOT (osx-arm64) |
|---|---|---|
| Cold start, process launch → first `/health` 200 (4 launches; `before` / `after` / `final-tele` runs) | 186 171 175 165 / 181 171 169 174 / 194 167 166 162 ms | 125 75 72 66 / 121 85 88 69 / 146 73 73 71 ms |
| RSS after start | 99 MB (all three runs) | 38 / 39 / 39 MB |
| Peak RSS during a full run (c=16 included) | 270 / 280 MB | 179 / 183 MB |
| RSS after the run | 198 / 251 MB | 163 / 179 MB |
| Binary | `Sample.Host.dll` + shared framework | 18.8 MB (19,724,440 bytes), IL2xxx/IL3xxx: 0 |
| AOT publish (incremental, after a source change) | — | 14.2 s (`before`), 13.7 s (`final-tele`) |

The first native launch of a freshly published binary includes macOS's first-run check of the new executable (about 50 ms extra).

### What the numbers say

- **In this harness, PostgreSQL and ClickHouse set the latency, not the host.** For every call that takes more than about 1 ms, JIT and AOT are within run-to-run noise of each other: sort, group, lookup search, the SalesRep calls and all telemetry calls.
- **AOT wins on per-request overhead for cheap calls.**
  - `list first page` (admin, 100 rows with 13 columns plus Category.Name) has p50 0.65 ms on AOT vs 1.42 ms on JIT, and 8,655 vs 5,966 req/s at c=16.
  - The JIT run stays slower here even after 50 warmup requests. A plausible explanation (not profiled) is that the JIT's tiered compilation has not finished optimizing the 100-row serialization loop yet.
  - Writes: `patch` at c=16 does 5,935 req/s on AOT vs 3,445 on JIT, and `create` 5,308 vs 3,200. The write tails are noisy in both modes (see §3.4).
- **AOT starts in about 70 ms instead of about 170 ms** and needs about 40 % of the JIT's memory at start (39 vs 99 MB) and about 65 % at peak.
- **Throughput limits at c=16** come from the database CPU, since 16 parallel full scans each with 2 workers compete for 14 cores. Examples: 41 req/s for an unindexed sort over 1M rows, 70 req/s for the 1M-row group, 15 req/s for the 7-day aggregation over 36.7M rows in ClickHouse. Cheap calls reach 8,000–12,800 req/s.

## 2. Security overhead: admin vs SalesRep (object criteria `OwnerId = currentUserId`)

For SalesRep, every statement carries `t.owner_id = $2` next to the tenant predicate. Forced RLS
(`tenant_id = current_setting(...)`) appears in every plan as a **One-Time Filter**: it is checked once per statement, not per row
(`bench/results/plans-*.txt`). Its cost cannot be seen in these measurements.

| Call (AOT, c=1, final) | admin p50 / p95 | SalesRep p50 / p95 | Why |
|---|---|---|---|
| list first page | 0.65 / 0.76 | 0.79 / 0.92 | primary-key order scan; the owner filter discards about 24 of every 25 rows |
| keyset page 50 | 0.65 / 0.75 | 0.88 / 1.01 | same |
| get by id / patch / create | 0.44 / 0.60 · 1.06 / 1.39 · 1.15 / 1.52 | 0.42 / 0.61 · 2.10 / 6.08 · 2.17 / 7.18 | point access; SalesRep writes also run the scope re-check. Write tails are noisy (§3.4) |
| sort Price desc | 87.9 / 93.1 | 28.2 / 30.6 | both scan the whole table; SalesRep sorts 40k rows instead of 1M |
| group Status sum(Price) | 48.3 / 51.8 | 25.6 / 28.2 | full scan; SalesRep aggregates 4 % of the rows |
| contains Name ("bolt") | 0.68 / 0.85 | 10.2 / 11.6 | **the real overhead case**: 4.3 % × 4 % ≈ 0.17 % of rows match, so the PK-order scan reads about 47k rows to fill one page |
| lookup search ("copper bolt") | 3.27 / 4.24 | 26.1 / 29.0 | SalesRep still uses a parallel seq scan: with the owner predicate the planner estimates 4 matches and does not walk the display index (§3) |

Conclusion: the permission predicate is cheap whenever an index provides the order (point reads, keyset pages) and saves work on
full scans. It costs time when it multiplies with a selective user filter, because then the scan in key order reads many rows per
page. An index on the owner column does not help with this data (§3.2).

## 3. SQL plans, indexes and the indexing strategy

### 3.1 Baseline plans (`bench/results/plans-before.txt`)

These plans were captured with auto_explain (`ANALYZE, BUFFERS`) inside the sessions the host itself opens as `keel_app`, so RLS,
the tenant setting and the permission predicates are all present. Every slow statement has the same shape: a **parallel seq scan
of the tenant's 1M rows**, followed by a top-N sort or a hash aggregate:

| Statement (admin unless noted) | Execution | Plan |
|---|---|---|
| default projection `ORDER BY price DESC, id LIMIT 101` (+ LEFT JOIN category) | 107 ms | Gather Merge → top-N heapsort over 1M rows |
| `GROUP BY status` with `sum(price)` | 61 ms | Parallel seq scan → partial hash aggregate |
| lookup `lower(name COLLATE "pg_c_utf8") LIKE '%copper bolt%' ORDER BY name, id LIMIT 20` | 58 ms | Parallel seq scan, filter, top-N sort |
| lookup without search (`ORDER BY name, id LIMIT 20`) | 58 ms (manual EXPLAIN) | Parallel seq scan, top-N sort |
| SalesRep sort / group / lookup | 24–30 ms | Parallel seq scan, filter `owner_id = $2` |
| list first page, keyset page 50, get, patch, insert | 0.03–0.5 ms | `pk_product` (tenant_id, id) |

Cheap paths: the first page and keyset pages read the primary key (`tenant_id, id`) in order. The default sort is the uuidv7 key.
A keyset predicate on the key is an index range, so page 50 costs the same as page 1. Reference display columns are joined
through `pk_category` with nested loops, one lookup per output row.

### 3.2 What-if indexes (rolled-back transactions, `bench/results/whatif-pg-indexes.txt`)

| Candidate | Effect (EXPLAIN ANALYZE as keel_app) | Decision |
|---|---|---|
| **Display member `(tenant_id, name, id)`** | lookup without search 58 → **0.035 ms**; lookup "copper bolt" 58 → 3.9 ms (parallel index-only scan, stops after 20 matches); lookup with **no match** 55 → **150 ms** (serial index-only scan over every entry); SalesRep lookup with search unchanged (seq scan) | **Adopted**, generated for every entity (§3.3) |
| Object-criteria member `(tenant_id, owner_id)` | SalesRep sort ≈30 → 26.5 ms, group 28 → 27.6 ms, lookup 27 → 26 ms; SalesRep `contains` got **worse** (9.6 → 27.7 ms, bitmap scan instead of PK order) | Rejected. 40k rows spread over all 22.5k heap pages, so a bitmap scan still reads almost every page |
| Sortable member `(tenant_id, price, id)` | admin sort by Price 107 → **0.38 ms**; SalesRep 30 → 4 ms (incremental sort on the presorted key) | Not automatic (one index per sortable member) — documented opt-in, see below |
| `pg_trgm` GIN on `lower(name COLLATE "pg_c_utf8")` | The index matches the compiled expression (it is used with `enable_seqscan=off` on a plain predicate), but in the full lookup statements the planner chose other plans even with seq scans disabled (64–109 ms) | Rejected for now (also needs the extension) |

### 3.3 Change made: a display-member index in the generated DDL

`PgSchemaBuilder` (src/Keel.Data.Postgres/Ddl/PgSchema.cs) now emits `ixd_<table>_<display>` on `(tenant_id, <display member>, <key>)`
for every entity whose display member is not the key. The reason is that every lookup (reference editor, LookupEditor) compiles to
`ORDER BY display, key LIMIT n`, with an optional substring filter on the display member. That pattern is generic, not
specific to a sample. `keel migrate diff display_indexes` produced `samples/Sample.Host/db/migrations/20261204181916_display_indexes.sql`
(6 indexes); `keel migrate apply` ran in 1.15 s on the stack with 1M products. There is a new test,
`SchemaAndRlsTests.Display_member_gets_a_lookup_index_that_serves_the_lookup_order`: it checks the generated index and that the
compiled lookup uses it without a sort node. Plans after the change are in `bench/results/plans-after.txt`.

Before/after on the HTTP API, c=1 p50/p95/p99 in ms and c=16 req/s. Every other call stayed within run-to-run noise (full tables:
`python3 bench/report.py compare before after jit|aot`).


JIT:

| caller | call | p50 c=1 | p95 c=1 | p99 c=1 | req/s c=16 |
|---|---|--:|--:|--:|--:|
| admin | lookup open | 37.79 → 0.35 | 41.12 → 0.45 | 43.62 → 0.54 | 88 → 12331 |
| admin | lookup search | 54.63 → 3.13 | 58.50 → 4.54 | 59.85 → 5.60 | 66 → 2486 |
| salesrep | lookup open | 26.30 → 0.71 | 29.14 → 1.10 | 36.04 → 1.27 | 106 → 10134 |
| salesrep | lookup search | 26.55 → 25.85 | 29.68 → 28.02 | 32.53 → 29.30 | 116 → 113 |

AOT:

| caller | call | p50 c=1 | p95 c=1 | p99 c=1 | req/s c=16 |
|---|---|--:|--:|--:|--:|
| admin | lookup open | 37.46 → 0.40 | 41.10 → 0.55 | 42.36 → 0.65 | 88 → 12739 |
| admin | lookup search | 54.45 → 3.27 | 57.90 → 4.24 | 61.30 → 4.93 | 66 → 2420 |
| salesrep | lookup open | 26.23 → 0.54 | 29.01 → 0.66 | 30.84 → 0.74 | 120 → 12438 |
| salesrep | lookup search | 25.69 → 26.14 | 27.89 → 29.03 | 29.57 → 32.35 | 122 → 120 |

The one regression the index can cause: a search that **matches nothing** walks the whole index serially (150 ms instead of 55 ms
in the what-if). Searches that match get faster, and opening a lookup is now constant-time.

### 3.4 Write cost of the extra index (JIT, `http-ab-*-jit.json`)

To check what the extra index costs on writes, I ran an A/B of patch and create only: with the index, without it (dropped), and with it again (recreated).

| | with (1) | without | with (2) |
|---|---|---|---|
| admin patch p50 / p95, c=1 | 1.39 / 5.26 | 1.38 / 2.23 | 1.33 / 1.88 |
| admin create p50 / p95, c=1 | 1.50 / 3.47 | 1.47 / 2.88 | 1.40 / 1.79 |
| SalesRep patch p50 / p95, c=1 | 1.27 / 3.45 | 1.26 / 2.85 | 1.47 / 3.06 |
| SalesRep create p50 / p95, c=1 | 1.35 / 3.07 | 1.55 / 2.68 | 1.42 / 3.83 |
| req/s c=16 (admin patch / create / SalesRep patch / create) | 3817 / 2340 / 3819 / 3731 | 3339 / 3488 / 4315 / 3851 | 4548 / 2864 / 4582 / 4096 |

Write medians are the same with and without the index (1.3–1.5 ms). Tails and c=16 throughput differ by up to 2× between
identical configurations: WAL flushes, checkpoints and autovacuum timing dominate. The SalesRep write slowdown visible in the full
`before → after` comparison is this noise, not index cost.

### 3.5 Indexing strategy (decision)

- **Generated automatically:**
  - the primary key `(tenant_id, id)`, which also serves the default sort, keyset paging and get/patch/delete;
  - `(tenant_id, fk)` for every reference;
  - `(tenant_id, display, id)` for lookups (new).
  These follow from patterns every entity has.
- **Not generated:** one index per sortable or filterable member. Product alone has 11 sortable members. Each index here costs
  about 30–80 MB per 1M rows plus write amplification, and it helps only the sorts that users actually use. The measured gain for
  a used sort is large (sort by Price 107 → 0.4 ms), so it should be opt-in. Today the way to add one is a hand-written migration
  file in `db/migrations/` (the runner applies every file in name order; the snapshot differ never drops indexes it did not
  create). A declarative member option (e.g. `[Member(Indexed = true)]` → `(tenant_id, column, id)`) is the natural follow-up and is
  **not implemented** in this stage.
- **Not generated:** indexes on object-criteria members. They did not help at a 4 % share whose rows are spread across the
  heap. They would help only for very selective, clustered owners.
- Substring search (`contains`, lookup search) is linear in the tenant's rows unless the term is frequent enough for an ordered
  scan to stop early. A trigram index is the known next step, but the planner did not choose it with the current SQL shape.

## 4. ClickHouse, 100M readings

### 4.1 What the three telemetry calls read (`system.query_log`, user keel_host, all executions of the full runs)

| Call | Statement | Rows read (avg) | Bytes read | Server p50 / p95 (c=1 and c=16 mixed) |
|---|---|---|---|---|
| 1 h, one device | `WHERE tenant, time range, device_id = … ORDER BY device_id, metric, timestamp LIMIT 101` | 46,333 | 1.38 MiB | 3 / 7 ms |
| 24 h, all devices, first page | same order, no device filter | 73,728 | 3.11 MiB | 10 / 21 ms |
| 7-day `GROUP BY metric` `avg(value)` | | **36,676,476** | **1.13 GiB** | 963 / 1,342 ms (dominated by c=16) |

The table is `PARTITION BY toYYYYMM(timestamp) ORDER BY (tenant_id, device_id, metric, timestamp)`. The device-first sort key makes
the first two calls cheap, because the first page streams in key order. For a time-range aggregation over all devices, however,
only the month partition prunes: each 8,192-row granule covers whole months of a few series, so the timestamp in the key prunes
nothing. The 7-day group therefore reads November and December, 36.7M rows, to aggregate 7.8M.

### 4.2 Layout what-if (copies of the benchmark tenant's 100M rows; queries run directly over HTTP, 12 runs, 10 counted; database dropped afterwards)

| Layout | 7-day group | 24 h first page (key order) | 24 h newest first (`ORDER BY timestamp DESC`, the UI default) | 1 h one device |
|---|---|---|---|---|
| current: month partitions, `ORDER BY (tenant, device, metric, ts)` | 86.6 ms, 36.7M rows | 4.3 ms, 74k rows | 10.9 ms, 4.2M rows | 4.9 ms |
| `PARTITION BY toYYYYMMDD(timestamp)` (90 parts) | **34.4 ms, 7.8M rows** | 3.8 ms, 49k rows | 8.0 ms, 1.8M rows | 3.3 ms |
| month partitions, `ORDER BY (tenant, toDate(ts), device, metric, ts)` | 29.9 ms, 10.2M rows | 6.3 ms, 2.5M rows | 9.9 ms, 3.3M rows | 3.3 ms |

(Times are client-measured medians, read rows are from query_log. The reload took 27 s and 18 s respectively.)
Daily partitions make the range aggregation 2.5× cheaper without hurting the other access paths. The price is many more parts
(365 per year at TTL 365) and more merges. **The generated ClickHouse DDL is unchanged in this stage.** The recommendation is an
optional partition granularity on `[Telemetry]` (e.g. week or day) for range-heavy, all-device dashboards, or pre-aggregated
rollups, which are already planned for phase 4.

### 4.3 Reliability finding: one failed telemetry query

The baseline AOT run logged one 500: a 7-day group query failed in the host's ClickHouse HttpClient with
`net_http_invalid_response_status_line`. ClickHouse has no record of the query, so it failed client-side. It happened during
warmup, and the original harness ignored warmup errors. **The harness now counts and reports warmup errors**, and its exit code
includes them.

Suspected cause, **not confirmed**: a keep-alive race. ClickHouse closes idle connections after `keep_alive_timeout` = 30 s, while
.NET keeps idle pooled connections for 60 s by default. The failure most likely happened in the c=16 warmup, where 15 of 16 connections had been idle for about 30 s
(the c=1 phase of the same call) before being reused at c=16.

A probe that reused 16 connections after 29.85–30.25 s of idle time 8 times did not reproduce the failure (0 of 256).

Precaution taken: `KeelRuntime` now sets `PooledConnectionIdleTimeout = 20 s` on the ClickHouse HttpClient
(`KeelRuntime.ClickHouseIdleTimeout`), below the server's 30 s. The telemetry re-run after the change (`final-tele`) had 0 errors on
both hosts, warmup included. Since the race is rare, this does not prove the fix.

## 5. Generator and build scale: 300 synthetic entities (`bench/scale/run-scale.sh`, `bench/results/scale-300.txt`)

`bench/scale/gen-synthetic.py` generated the synthetic solution in the scratchpad, outside the repository:
- one module with 300 entities: 10–15 members each, 7,399 lines in total, all member kinds, 1–2 references per entity
  (402 foreign keys);
- a role class with object and member rules;
- a Native AOT host that is a copy of `Sample.Host` without the seed.

It imports the repository's `Directory.Build.props`/`.targets`/`Directory.Packages.props`, so the same analyzers apply
(TreatWarningsAsErrors, AOT/trim), together with the same package versions and runtime packs. Keel's own libraries were already
built; the times cover the synthetic projects. The run was done twice; the numbers are from the second run. The build numbers of the first run agreed
within 3 %, and its IDE medians within 25 % (full: 39.1 ms, entity edit: 59.3 ms).

| Measurement | Result |
|---|---|
| Clean build, model + host, build servers shut down first | 4.45 s (first run 4.50 s) |
| Clean build, warm build servers | 2.64 s, 0 warnings, 0 errors |
| No-op incremental build | 631 / 642 / 631 ms |
| One-entity edit (member added to Entity150), incremental build | 2.52 / 2.33 / 2.29 s (revert: 2.35 / 2.39 / 2.28 s) |
| Compiler-reported generator time, module (`-p:ReportAnalyzer=true`, `--no-incremental`) | **EntityGenerator 171 ms, ModuleGenerator 27 ms**, HostGenerator < 1 ms; all generators 216 ms |
| Compiler-reported generator time, host | HostGenerator 9 ms, EntityGenerator 4 ms |
| Generated code | 301 files, 2,841 KiB |
| Native AOT publish of the host (Release, osx-arm64, includes the Release build of the synthetic projects) | 15.1 s, **IL2xxx/IL3xxx: 0**, binary **19.5 MB** (Sample.Host, with 7 entities and the seed command, is 18.8 MB; a rough figure of 2.4 KB per entity) |
| Native binary `keel emit ddl` (registry of 300 entities, full DDL) | 107 ms, 300 tables, 402 foreign keys |

IDE-style timing goes through Roslyn's `GeneratorDriver` in a long-lived process (`bench/Keel.Bench.Generators`, 30 runs after
one discarded run), which approximates what an IDE pays per edit:

| Generator run | median | p95 | max |
|---|---|---|---|
| first run in the process (includes JIT) | 724 ms | | |
| full (fresh driver: solution load / generator change) | 31.7 ms | 97.2 ms | 143 ms |
| no-op (unchanged compilation) | 0.21 ms | 0.24 ms | 1.2 ms |
| one entity file edited | 57.7 ms | 170 ms | 195 ms |
| unrelated file edited (comment in `Enums.cs`) | 48.8 ms | 95.7 ms | 102 ms |

Findings:
- **Generators are not the build bottleneck.** They take about 0.2 s of a 2.6 s clean build at 300 entities.
- **The ILLink trim analyzer is.** The DynamicallyAccessedMembersAnalyzer accounts for 12.2 s of the 12.6 s summed analyzer time on the module.
  - Rebuilding the module with the AOT/trim analyzers on vs off (`--no-incremental`, 3 pairs) took 2.29 / 1.95 / 2.10 s vs 1.46 / 1.29 / 1.19 s.
  - So the AOT analyzers cost about 0.8 s (about 40 %) on a 300-entity module.
  - This is the price of the AOT-clean guarantee and is accepted. Large models could split entities across modules (assemblies), so that rebuilds stay small.
- **In the IDE, each edit re-runs the entity transform for all 300 entities**, about 40 ms in EntityGenerator, even for an edit
  to an unrelated file. The reason is that `ForAttributeWithMetadataName` re-executes its semantic transform on any compilation
  change; the outputs are compared and cached afterwards, so only changed files are re-emitted. ModuleGenerator adds about 8 ms
  because it parses the entities a second time (the open item from stage 1, now measured).
  - At 300 entities the generators cost about 50–60 ms per keystroke (p95 under 200 ms) and scale linearly with entity count.
  - Two ways to shrink this: have the transform read only syntax plus the attribute data and resolve references later, or share one parse between the two generators.

## 6. Plan §5.3 exit criteria: status

| Criterion | Status in this stage |
|---|---|
| AOT publish with zero IL2xxx/IL3xxx | osx-arm64: 0 for Sample.Host (`before`, `after`, `final-tele` publishes) and for the 300-entity host. linux-arm64 was not re-run in this stage (last run: stage 4). linux-x64 had never been built. **Update (stage D review, `scripts/aot-check.sh`):** osx-arm64, linux-arm64 and linux-x64 (docker, emulated on arm64) all publish with 0, host binaries 18.9 / 20.3 / 19.7 MB, canary 23/23 on each |
| Binary size and cold start reported | 18.8 MB; native cold start 66–88 ms after the first launch (121–146 ms first), JIT 162–194 ms (§1) |
| p95 list query on 1M PostgreSQL rows | list first page: p95 0.76 ms AOT / 1.63 ms JIT; keyset page 50: 0.75 / 0.95 ms; SalesRep 0.92 / 1.00 ms (c=1). Sorting by an unindexed member: 93 / 91 ms. At c=16 the first page reaches 8,655 / 5,966 req/s |
| p95 list query on 100M ClickHouse rows | 24 h first page: p95 4.27 ms AOT / 4.51 ms JIT; 1 h one device: 4.27 / 4.10 ms; 7-day aggregation: about 100 ms (c=1) |
| Synthetic 300 entities: build and IDE time | §5 |

## 7. Limitations and caveats

- Everything runs on one laptop: the client, the host and both databases share 14 cores, and the c=16 results are bounded by
  database CPU. PostgreSQL runs with image-default memory settings: shared_buffers 128 MB is smaller than the 176 MB table, so many
  pages come from the OS cache (`read` in the plans). Absolute numbers on a tuned server will differ; the relative comparisons
  (JIT vs AOT, before vs after, admin vs SalesRep) are the point.
- JIT runs on the installed 10.0.0 shared runtime; AOT is built from the 10.0.15 packs.
- One JIT and one AOT run per configuration. The write tails vary between identical configurations (§3.4).
- The baseline AOT run had one warmup failure that the harness did not count at the time (§4.3). The `before`/`after` JSON files
  have no `warmupErrors` field; host logs show no other failures in any run.
- Owner rows are spread evenly over the heap. With owners whose rows are clustered (e.g. by insert time) the owner index would
  behave differently.
- The ClickHouse layout what-ifs ran directly against ClickHouse, not through the API, and on a copy of only the benchmark tenant.
- Not measured: linux hosts, Keycloak (OIDC) tokens (dev tokens only; the JWT validation path is the same apart from the issuer
  key), the React UI under this volume (stage B measured 50k telemetry rows in the browser), and 10M PostgreSQL rows (phase 1
  target).

## 8. Business time zones: per-row periods and work-calendar buckets (`bench/results/business-time.txt`)

Opt-in test `tests/Keel.Integration.Tests/BusinessTimeBench.cs` (`KEEL_BENCH_BUSINESS_TIME=1`), on Testcontainers with image defaults
and the host in process: 100,000 `Device` rows spread over three warehouses (Europe/Berlin, America/Chicago, Pacific/Kiritimati; a
three-shift calendar, production day from 06:00), `InstalledOn` over 30 days, no index on it. Calls go through HTTP as a Manager
(5 warmup runs, then 30; nearest rank). ClickHouse: 100,000 readings of one device per zone over 30 days.

| Call (count over 100k rows) | per row, PG jit on | per row, jit off | anchored (`zoneMode: utc`) |
|---|---|---|---|
| `today` | p50 70.2 / p95 81.6 ms | 8.2 / 9.3 ms | 3.5 / 3.8 ms |
| `thisWeek` | 64.4 / 74.3 ms | 6.6 / 7.0 ms | 3.7 / 4.2 ms |
| `productionDay` (zone and calendar) | 165.7 / 171.9 ms | 12.6 / 14.7 ms | 3.5 / 4.1 ms |
| page of 50 `today` | 0.7 / 0.7 ms | 0.7 / 0.9 ms | 0.5 / 0.7 ms |

- Shape of the SQL: `((cond in z1) OR .. OR (cond in the organization zone)) AND (CASE <zone through the path> WHEN z1 THEN .. END)`.
  The disjunction on the row's own columns runs first, so the zone is looked up (a primary-key subquery per hop) only for candidate
  rows: 3,333 lookups instead of 100,000 here. Before this change `today` took p50 152 ms with jit on.
- **PostgreSQL JIT dominates the per-row cost.** The planner charges the lookup's cost to every row (cost about 820k), which passes
  `jit_above_cost` (100k) and `jit_optimize_above_cost` (500k): about 100 ms of compilation in `EXPLAIN ANALYZE` for 7 ms of execution.
  With `jit = off` a per-row period costs 2–4 times the anchored one. Recommendation for Keel deployments: `jit = off` (server or
  application role). Keel does not change the setting itself.
- ClickHouse: the backfill of 100k rows (3 objects, 3 mutations) took 0.18 s and the second run found nothing to do. Production-day
  buckets per site read the stored columns and cost about the same as plain day buckets (p50 10.3 vs 9.2 ms); one clock's grid
  (`timeZone` pinned, `arrayFirstIndex` over the production-day ends) 12.9 ms; shift buckets per site 11.8 ms.

## 9. User-facing sort collation (ICU) vs code point order

Private `postgres:18` container (not the benchmark stack), 1,000,000 synthetic product rows in one tenant (Turkish/German names, 15
prefixes + 8 hex chars), `name varchar(200) COLLATE "C"` with the generated display index `(tenant_id, name, id)`, `VACUUM ANALYZE`.
`EXPLAIN (ANALYZE)` execution time, median of the last 6 of 8 runs, ms.

| query | code point (`"C"`) | `tr-x-icu` | `tr-x-icu` + expression index |
|---|--:|--:|--:|
| first page, `ORDER BY name, id LIMIT 201` | 0.055 (index) | 47.2 (`de-x-icu` 44.2) | 0.052 |
| next page (keyset, cursor in the middle) | 4.4 | 40.3 | 26.4 |
| lookup open, `LIMIT 50` | 0.035 | 59.5 | 0.035 |
| lookup search `%gül 5%` | 7.9 | 34.6 | 34.6 |
| first page by an unindexed text column (`sku`) | 35.4 | 43.7 | — |

The collated order cannot use the `"C"` index, so a list or lookup sorted by its display member becomes a top-N sort over the tenant's
rows; an expression index `(tenant_id, (name COLLATE "tr-x-icu"), id)` restores index order. See README "Text: sort order".

## 10. Live telemetry: ingest overhead with 0 and 100 subscribers

Opt-in micro benchmark `tests/Keel.AspNetCore.Tests/TelemetryLiveBench.cs` (`KEEL_BENCH_TELEMETRY_LIVE=1`, Release, Apple M-series,
in process, no network): one ingest of 100 `SensorReading` rows (10 devices); 100 subscribers of `Value` split by `DeviceId` at
10 Hz (one stream each). 200 warmup runs, then 2,000; nearest rank.

| What | p50 | p95 |
|---|--:|--:|
| ingest parse + validate + RowBinary encode (for scale; the ClickHouse insert comes on top) | 183 µs | 355 µs |
| live hook on the ingest request, 0 subscribers (index lookup only) | < 0.05 µs | < 0.05 µs |
| live hook on the ingest request, 100 subscribers (lookup + bounded enqueue) | 0.2 µs | 1.2 µs |
| fan-out on the live loop, 100 subscribers, none row-level (drain + coalesce + 100 frames) | 1.08 ms | 1.80 ms |
| fan-out on the live loop, 100 subscribers, half with a row-level read predicate (in-memory criteria) | 1.37 ms | 2.19 ms |

- The ingest request never waits for subscribers: it pays a dictionary lookup (and, with subscribers, one enqueue); the fan-out runs
  on the 50 ms live loop. Per row and subscriber the loop spends about 100 ns (about 140 ns with a row-level predicate), dominated by
  the coalescer's per-field dictionary and the JSON frames.
- Overload is bounded, not slow: beyond `Keel:Live:TelemetryQueuedRows` (100,000) queued rows the bus drops rows and the affected
  subscriptions get a `gap` (history backfill); a stalled reader costs at most `TelemetryQueueCapacity` (64) frames per connection.

## Files

- `bench/load-data.sh`, `bench/sql/pg-bench-data.sql`, `bench/sql/ch-bench-data.sql`: data volume
- `bench/Keel.Bench/`: HTTP harness (in `Keel.slnx`, not an AOT/product assembly)
- `bench/run-http.sh`, `bench/cleanup.sh`, `bench/explain.sh`, `bench/report.py`: runs, cleanup, plans, tables
- `bench/scale/gen-synthetic.py`, `bench/scale/run-scale.sh`, `bench/Keel.Bench.Generators/`: generator scale
- `tests/Keel.Integration.Tests/BusinessTimeBench.cs`: business time zones (§8, opt-in)
- `tests/Keel.AspNetCore.Tests/TelemetryLiveBench.cs`: live telemetry ingest overhead (§10, opt-in)
- `bench/results/`: raw results; `plans-*.txt` (auto_explain), `whatif-pg-indexes.txt`, `scale-300.txt`

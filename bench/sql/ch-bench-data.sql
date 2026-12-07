-- Keel benchmark data (ClickHouse): {rows} SensorReading rows (default 100,000,000) for the benchmark tenant, generated
-- server-side from numbers(). Run by bench/load-data.sh as the ClickHouse admin user (the host's keel_host user is
-- SELECT/INSERT-only and row-policy bound). Placeholders {tenant} and {rows} are substituted by the script.
--
-- Shape: 2,000 devices (dddddddd-0000-4000-8000-<n hex>, the same ids as telemetry.device in PostgreSQL) × 10 metrics ×
-- 5,000 samples over 90 days ending 2026-12-04T00:00:00Z (one sample every 1,555.2 s per series, each series staggered).
-- Values follow a per-metric base + daily sine + per-row hash noise; ~2 % of rows have Quality 0, the rest 192.
-- Deterministic (no rand()): re-running produces identical rows. insert_deduplicate=0 because identical blocks of a
-- re-load must not be dropped by the table's non_replicated_deduplication_window.
INSERT INTO telemetry.sensor_reading (tenant_id, device_id, metric, value, quality, timestamp)
SELECT
    toUUID('{tenant}') AS tenant_id,
    toUUID(concat('dddddddd-0000-4000-8000-', leftPad(lower(hex(toUInt16(n % 2000))), 12, '0'))) AS device_id,
    arrayElement(['temperature','humidity','pressure','vibration','voltage','current','power','rpm','flow','co2'],
                 toUInt8(intDiv(n, 2000) % 10) + 1) AS metric,
    round(
        arrayElement([21., 45., 1013., 2.5, 230., 12., 2700., 1450., 35., 420.], toUInt8(intDiv(n, 2000) % 10) + 1)
        + arrayElement([4., 12., 8., 1.5, 6., 3., 600., 200., 8., 80.], toUInt8(intDiv(n, 2000) % 10) + 1)
          * (sin(2 * pi() * intDiv(n, 20000) / 55.5555 + (n % 2000)) + ((cityHash64(n) % 1000) / 1000. - 0.5) * 0.4),
        3) AS value,
    if(cityHash64(n, 7) % 100 < 2, 0, 192) AS quality,
    toDateTime64('2026-09-05 00:00:00', 3, 'UTC')
        + toIntervalMillisecond(intDiv(n, 20000) * 1555200 + ((n % 2000) * 7919 + (intDiv(n, 2000) % 10) * 104729) % 1555200)
        AS timestamp
FROM (SELECT number AS n FROM numbers({rows}))
SETTINGS max_insert_threads = 8, insert_deduplicate = 0, max_partitions_per_insert_block = 1000

using System.Buffers;
using System.Globalization;
using DemoCenter.Module;
using Keel.AspNetCore;
using Keel.Data.ClickHouse;
using Keel.Runtime.Sql;

namespace DemoCenter.Host.Seeding;

#region demo:telemetry-seed
/// <summary>
/// Feature telemetry.trends: machine readings (<see cref="MachineTelemetry"/>) for the last 30 days, written as the host's restricted
/// ClickHouse user (INSERT grant, tenant row policy for the reads). Every run catches up from each machine's newest reading (or
/// 30 days back) to the current minute, so the demo stays "live" after each <c>keel demo seed</c>; blocks carry a deduplication token,
/// so a repeated block is ignored. Skipped when the host has no ClickHouse configured.
/// </summary>
internal static class TelemetrySeed
{
    public static async Task<string?> RunAsync(KeelRuntime runtime, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (runtime.Options.ClickHouse is null) return "telemetry.trends: skipped (no Keel:ClickHouse configured)";
        var client = runtime.ClickHouse.Client;
        var d = ClickHouseDialect.Instance;
        var entity = MachineReading.Descriptor;
        var table = ClickHouseDdl.TableName(entity);
        var columns = RowBinarySink.Columns(entity).ToArray();
        var time = d.Quote(entity.Members[entity.TimeIndex].Column);
        var machineColumn = d.Quote(entity.Members.Single(m => m.Name == nameof(MachineReading.MachineId)).Column);
        var end = new DateTimeOffset(now.UtcTicks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero);
        var total = 0;
        foreach (var machine in MachineTelemetry.All)
        {
            var newest = await client.QueryScalarAsync(
                $"SELECT toUnixTimestamp64Milli(max({time})) FROM {table} WHERE tenant_id = toUUID('{machine.Tenant:D}') AND {machineColumn} = toUUID('{machine.AssetId:D}')",
                cancellationToken, ClickHouseTenantPolicy.Setting(machine.Tenant));
            var from = end - MachineTelemetry.History;
            if (long.TryParse(newest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) && ms > 0)
                from = Max(from, DateTimeOffset.FromUnixTimeMilliseconds(ms).AddMinutes(1));
            // One block per UTC day: small enough for one request, aligned so a repeated run produces identical blocks.
            for (var day = from; day < end; day = new DateTimeOffset(day.UtcDateTime.Date.AddDays(1), TimeSpan.Zero))
            {
                var dayEnd = Min(end, new DateTimeOffset(day.UtcDateTime.Date.AddDays(1), TimeSpan.Zero));
                var buffer = new ArrayBufferWriter<byte>(1 << 16);
                var sink = new RowBinarySink(entity, buffer);
                foreach (var reading in MachineTelemetry.Readings(machine, day, dayEnd))
                {
                    sink.BeginRow(machine.Tenant);
                    reading.Write(sink);
                    sink.EndRow();
                }
                if (sink.Rows == 0) continue;
                await client.InsertRowBinaryAsync(table, columns, buffer.WrittenMemory,
                    $"demo-trends:{machine.AssetId:N}:{day:yyyyMMddHHmm}:{dayEnd:yyyyMMddHHmm}", cancellationToken);
                total += sink.Rows;
            }
        }
        return total == 0 ? null : $"telemetry.trends: {total} machine readings up to {end:u}";
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
#endregion

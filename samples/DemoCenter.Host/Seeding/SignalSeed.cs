using System.Buffers;
using System.Globalization;
using DemoCenter.Module;
using Keel.AspNetCore;
using Keel.Data.ClickHouse;
using Keel.Runtime.Sql;

namespace DemoCenter.Host.Seeding;

#region demo:signal-seed
/// <summary>
/// Feature telemetry.series: the Bursa machines' signals (<see cref="MachineSignals"/>, every five minutes, 30 days back), written like
/// <see cref="TelemetrySeed"/> — restricted ClickHouse user, one deduplicated block per machine and UTC day, catching up from the newest
/// sample on every run. Skipped when the host has no ClickHouse configured.
/// </summary>
internal static class SignalSeed
{
    public static async Task<string?> RunAsync(KeelRuntime runtime, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (runtime.Options.ClickHouse is null) return "telemetry.series: skipped (no Keel:ClickHouse configured)";
        var client = runtime.ClickHouse.Client;
        var d = ClickHouseDialect.Instance;
        var entity = MachineSignal.Descriptor;
        var table = ClickHouseDdl.TableName(entity);
        // Feature telemetry.work-calendar: every row also stores its site's zone, calendar, production date and shift (as ingest does).
        var columns = TelemetryBusinessTime.Columns(entity).ToArray();
        var time = d.Quote(entity.Members[entity.TimeIndex].Column);
        var machineColumn = d.Quote(entity.Members.Single(m => m.Name == nameof(MachineSignal.MachineId)).Column);
        var step = MachineSignals.Step.Ticks;
        var end = new DateTimeOffset(now.UtcTicks / step * step, TimeSpan.Zero);
        var tenant = DemoTenants.Acme;
        var total = 0;
        var stamps = await runtime.BusinessTime.StampResolver(tenant, entity)(
            [.. MachineSignals.Machines.Select(m => MachineSeed.MachineId(m.N))], cancellationToken);
        foreach (var (n, _, _, _) in MachineSignals.Machines)
        {
            var machine = MachineSeed.MachineId(n);
            var newest = await client.QueryScalarAsync(
                $"SELECT toUnixTimestamp64Milli(max({time})) FROM {table} WHERE tenant_id = toUUID('{tenant:D}') AND {machineColumn} = toUUID('{machine:D}')",
                cancellationToken, ClickHouseTenantPolicy.Setting(tenant));
            var from = end - MachineSignals.History;
            if (long.TryParse(newest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) && ms > 0)
                from = Max(from, DateTimeOffset.FromUnixTimeMilliseconds(ms).Add(MachineSignals.Step));
            for (var day = from; day < end; day = new DateTimeOffset(day.UtcDateTime.Date.AddDays(1), TimeSpan.Zero))
            {
                var dayEnd = Min(end, new DateTimeOffset(day.UtcDateTime.Date.AddDays(1), TimeSpan.Zero));
                var buffer = new ArrayBufferWriter<byte>(1 << 15);
                var sink = new RowBinarySink(entity, buffer);
                foreach (var sample in MachineSignals.Samples(n, day, dayEnd))
                {
                    sink.BeginRow(tenant);
                    sample.Write(sink);
                    sink.EndRow();
                    TelemetryBusinessTime.WriteDerived(buffer, stamps.GetValueOrDefault(machine), sample.Timestamp);
                }
                if (sink.Rows == 0) continue;
                await client.InsertRowBinaryAsync(table, columns, buffer.WrittenMemory,
                    $"demo-signals-bt:{machine:N}:{day:yyyyMMddHHmm}:{dayEnd:yyyyMMddHHmm}", cancellationToken);
                total += sink.Rows;
            }
        }
        return total == 0 ? null : $"telemetry.series: {total} machine signals up to {end:u}";
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
#endregion

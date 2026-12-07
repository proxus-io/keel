using System.Buffers;
using System.Text.Json;
using DemoCenter.Module;
using Keel.AspNetCore;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace DemoCenter.Host;

/// <summary>
/// Development-only live telemetry for the Demo Center: every second the signals of the demo machines
/// (<see cref="MachineSignals.Machines"/>, Acme) are ingested through the regular ingest path (<see cref="KeelRuntime.IngestTelemetryAsync"/>
/// — validation, business time, ClickHouse, live telemetry), so trends, latest-value columns and dashboards move in real time. Values
/// follow each machine's seeded level: a slow sine plus noise, load states that switch now and then (power 0 / 60 / 100 % of rating)
/// and occasional vibration spikes. Off by default — the e2e suite asserts seeded counts and alarms — and switched on by
/// <c>Keel:Demo:TelemetrySimulator:Enabled=true</c> (the launch profile of <c>dotnet run</c> sets it; <c>IntervalMs</c>, default 1000).
/// </summary>
public sealed partial class TelemetrySimulator(KeelRuntime runtime, ILogger<TelemetrySimulator> logger, TimeSpan interval) : BackgroundService
{
    public const string EnabledKey = "Keel:Demo:TelemetrySimulator:Enabled", IntervalKey = "Keel:Demo:TelemetrySimulator:IntervalMs";

    private readonly Random _random = new(7);
    private readonly Dictionary<int, (double Load, int SpikeLeft, double Spike)> _state = [];

    /// <summary>Registers the simulator when the host runs in Development and <see cref="EnabledKey"/> is true.</summary>
    public static void AddTo(WebApplicationBuilder builder)
    {
        if (!builder.Environment.IsDevelopment() || !string.Equals(builder.Configuration[EnabledKey], "true", StringComparison.OrdinalIgnoreCase)) return;
        var ms = int.TryParse(builder.Configuration[IntervalKey], System.Globalization.CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 100, 60_000) : 1000;
        builder.Services.AddSingleton<IHostedService>(sp => new TelemetrySimulator(sp.GetRequiredService<KeelRuntime>(),
            sp.GetRequiredService<ILogger<TelemetrySimulator>>(), TimeSpan.FromMilliseconds(ms)));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (runtime.Options.ClickHouse is null) return;
        var entity = MachineSignal.Descriptor;
        var permissions = SystemPermissions.For(runtime.Registry).For(entity);
        LogStarted(logger, MachineSignals.Machines.Length, (int)interval.TotalMilliseconds);
        using var timer = new PeriodicTimer(interval);
        var failures = 0;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var now = runtime.Time.GetUtcNow();
            try
            {
                var context = new CriteriaContext(Guid.Empty, DemoTenants.Acme, now);
                await runtime.IngestTelemetryAsync(entity, Batch(now), permissions, context, cancellationToken: stoppingToken);
                failures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (failures++ % 60 == 0) LogFailed(logger, ex); // ClickHouse down: one warning a minute, keep trying
            }
        }
    }

    /// <summary>One JSON array: every machine's temperature, vibration and power at <paramref name="now"/>.</summary>
    public ReadOnlyMemory<byte> Batch(DateTimeOffset now)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            var seconds = now.ToUnixTimeMilliseconds() / 1000.0;
            var day = (now.UtcDateTime.TimeOfDay.TotalHours - 6) / 24 * 2 * Math.PI;
            foreach (var (n, temperature, vibration, power) in MachineSignals.Machines)
            {
                var (load, spikeLeft, spike) = _state.GetValueOrDefault(n, (1.0, 0, 1.0));
                if (_random.NextDouble() < 1.0 / 180) load = _random.Next(3) switch { 0 => 0.0, 1 => 0.6, _ => 1.0 };
                if (spikeLeft > 0) spikeLeft--;
                else if (load > 0 && _random.NextDouble() < 1.0 / 600) (spikeLeft, spike) = (_random.Next(3, 9), 2.5 + _random.NextDouble() * 1.5);
                _state[n] = (load, spikeLeft, spike);
                var wave = Math.Sin(seconds / 90 * 2 * Math.PI + n);
                var id = MachineSeed.MachineId(n);
                Write(w, id, "temperature", temperature * (1 + 0.05 * Math.Sin(day)) * (0.8 + 0.2 * load) + wave * 1.5 + Noise() * 0.4, now);
                Write(w, id, "vibration", vibration * (0.3 + 0.7 * load) * (1 + 0.15 * Math.Abs(Noise())) * (spikeLeft > 0 ? spike : 1), now);
                Write(w, id, "power", power * load * (1 + 0.02 * Noise()), now);
            }
            w.WriteEndArray();
        }
        return buffer.WrittenMemory;
    }

    private double Noise() => _random.NextDouble() * 2 - 1;

    private static void Write(Utf8JsonWriter w, Guid machine, string signal, double value, DateTimeOffset at)
    {
        w.WriteStartObject();
        w.WriteString("machineId", machine);
        w.WriteString("signal", signal);
        w.WriteNumber("value", Math.Round(value, 3));
        w.WriteString("timestamp", at);
        w.WriteEndObject();
    }

    [LoggerMessage(EventId = 9100, Level = LogLevel.Information, Message = "Demo telemetry simulator: {Machines} machines every {IntervalMs} ms")]
    private static partial void LogStarted(ILogger logger, int machines, int intervalMs);

    [LoggerMessage(EventId = 9101, Level = LogLevel.Warning, Message = "Demo telemetry simulator could not ingest; retrying")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

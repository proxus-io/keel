using System.Globalization;
using Keel.Data.ClickHouse;
using Keel.Metadata;
using Keel.Runtime;
using Npgsql;

namespace Keel.AspNetCore.BusinessTime;

/// <summary>
/// <c>keel telemetry derive [--entity &lt;id&gt;] (--tenant &lt;id&gt; | --all-tenants) [--rederive] [--from &lt;iso&gt;] [--to &lt;iso&gt;]</c>:
/// fills the business-time columns (zone, calendar, production date, shift) of telemetry rows that were stored without them (backfill;
/// idempotent), or with <c>--rederive</c> recomputes a range with today's zones and calendars (history is otherwise frozen). Resolves
/// zones through PostgreSQL as the application role (RLS, one tenant at a time) and runs synchronous mutations as
/// <c>Keel:ClickHouse:AdminUser</c> (else <c>Keel:ClickHouse:User</c>). <c>--all-tenants</c> lists the tenants found in ClickHouse.
/// </summary>
public static class KeelTelemetryCommands
{
    public const string Usage = "  keel telemetry derive [--entity <id>] (--tenant <id> | --all-tenants) [--rederive] [--from <iso>] [--to <iso>]";

    /// <summary>Runs the command: -1 when <paramref name="args"/> is not a telemetry command, 0 on success, 1 on failure.</summary>
    public static async Task<int> RunAsync(string[] args, KeelOptions options, Func<string, string?> settings, TextWriter output,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(output);
        if (args is not ["keel", "telemetry", ..]) return -1;
        if (args is not ["keel", "telemetry", "derive", .. var rest] || !TryParse(rest, out var parsed))
        {
            await output.WriteLineAsync("Usage:\n" + Usage);
            return 1;
        }
        try
        {
            var ch = options.ClickHouse ?? throw new InvalidOperationException("Missing ClickHouse settings (Keel:ClickHouse:Endpoint).");
            await using var runtime = new KeelRuntime(options, TimeProvider.System);
            var entities = runtime.Registry.Entities.Where(e => e.Kind == EntityKind.Telemetry && e.BusinessZone is not null
                && (parsed.Entity is null || e.Id == parsed.Entity)).ToList();
            if (entities.Count == 0) throw new InvalidOperationException("No telemetry entity with a business zone" + (parsed.Entity is null ? "." : $" named '{parsed.Entity}'."));
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            var admin = settings("Keel:ClickHouse:AdminUser") is { Length: > 0 } user ? user : null;
            var client = new ClickHouseClient(http, new ClickHouseOptions
            {
                Endpoint = ch.Endpoint,
                User = admin ?? ch.User,
                Password = admin is null ? ch.Password : settings("Keel:ClickHouse:AdminPassword"),
            });
            foreach (var entity in entities)
            {
                var tenants = parsed.Tenant is { } t ? [t] : await TenantsAsync(client, entity, ct);
                foreach (var tenant in tenants)
                {
                    var result = await TelemetryBusinessTime.DeriveAsync(client, entity, tenant, runtime.BusinessTime.StampResolver(tenant, entity),
                        parsed.Options, ct);
                    await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                        $"{entity.Id} {tenant}: {result.Rows} row(s) of {result.Objects} object(s), {result.Mutations} mutation(s)."));
                }
            }
            return 0;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or HttpRequestException or ClickHouseException
                                       or KeelQueryException or TaskCanceledException)
        {
            await output.WriteLineAsync("keel: " + ex.Message);
            return 1;
        }
    }

    private sealed record Parsed(string? Entity, Guid? Tenant, TelemetryDeriveOptions Options);

    private static bool TryParse(string[] rest, out Parsed parsed)
    {
        parsed = null!;
        string? entity = null;
        Guid? tenant = null;
        var all = false;
        var options = new TelemetryDeriveOptions();
        for (var i = 0; i < rest.Length; i++)
        {
            var value = i + 1 < rest.Length ? rest[i + 1] : null;
            switch (rest[i])
            {
                case "--entity" when value is { Length: > 0 and <= 200 }: entity = value; i++; break;
                case "--tenant" when Guid.TryParse(value, out var t): tenant = t; i++; break;
                case "--all-tenants": all = true; break;
                case "--rederive": options = options with { Rederive = true }; break;
                case "--from" when Instant(value) is { } f: options = options with { From = f }; i++; break;
                case "--to" when Instant(value) is { } to: options = options with { To = to }; i++; break;
                default: return false;
            }
        }
        if (all == tenant.HasValue || options.From >= options.To) return false;
        parsed = new Parsed(entity, tenant, options);
        return true;
    }

    private static DateTimeOffset? Instant(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var v) ? v.ToUniversalTime() : null;

    private static async Task<List<Guid>> TenantsAsync(ClickHouseClient client, EntityDescriptor entity, CancellationToken ct)
    {
        var text = await client.QueryScalarAsync($"SELECT DISTINCT toString(tenant_id) FROM {ClickHouseDdl.TableName(entity)} ORDER BY 1", ct);
        return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => Guid.Parse(s, CultureInfo.InvariantCulture))];
    }
}

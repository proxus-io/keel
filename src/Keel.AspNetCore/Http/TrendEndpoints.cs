using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Json;

namespace Keel.AspNetCore.Http;

/// <summary>
/// <c>POST /api/telemetry/{entityId}/series</c>: time-bucketed aggregates of a telemetry entity for trend charts
/// (<see cref="Keel.Runtime.Telemetry.SeriesRequest"/>; response: <see cref="Keel.Runtime.Telemetry.SeriesResultWriter"/>). Compiled through
/// the shared SQL compiler with the caller's permissions: the read predicate restricts the rows before bucketing and before the split keys
/// are chosen, unreadable members cannot be aggregated or split by (the same 400 as unknown ones), and the tenant is bound twice (predicate
/// and ClickHouse row policy). Each statement is limited by <c>Keel:Database:StatementTimeout</c> (503 <c>timeout</c>).
/// </summary>
internal static class TrendEndpoints
{
    public static async Task SeriesAsync(KeelCall call)
    {
        var entity = call.Entity();
        if (entity.Kind != EntityKind.Telemetry)
            throw new KeelQueryException($"'{entity.Caption}' is not a telemetry entity.");
        var permissions = call.Permissions.For(entity);
        using var body = await call.ReadBodyAsync();
        var request = await SeriesZones.TelemetryAsync(call, entity, SeriesRequestJson.Parse(body.WrittenSpan));
        await using var response = new JsonResponse();
        await call.Runtime.ClickHouse.WriteSeriesAsync(entity, request, permissions, call.Context, response.Writer,
            call.Runtime.Options.StatementTimeout, call.Aborted);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }
}

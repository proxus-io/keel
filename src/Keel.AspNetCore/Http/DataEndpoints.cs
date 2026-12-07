using System.Globalization;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Data;
using Keel.Runtime.Json;
using Keel.Runtime.Sql;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Http;

/// <summary>
/// <c>/api/data/{entityId}</c>: list query (rows or groups) and lookup (get, new, create, patch and delete: <see cref="ObjectEndpoints"/>). Entities are served from
/// PostgreSQL, telemetry (query only) from ClickHouse. Every statement is compiled with the caller's permissions and tenant:
/// a missing or unreadable object is 404, a type-level denial 403, unknown and unreadable fields share one 400 message.
/// </summary>
internal static class DataEndpoints
{
    public const int DefaultLookupTake = 20;

    public static async Task QueryAsync(KeelCall call)
    {
        var entity = call.Entity();
        var permissions = call.Permissions.For(entity);
        using var body = await call.ReadBodyAsync();
        var request = QueryRequestJson.Parse(body.WrittenSpan);
        call.UseAnchorZone(request.TimeZone);
        call.UseZoneMode(request.ZoneMode, request.TimeZone is not null);
        await call.UseObjectSetsAsync(request.Filter);
        await using var response = new JsonResponse();
        if (entity.Kind == EntityKind.Telemetry)
            await call.Runtime.ClickHouse.QueryAsync(entity, request, permissions, call.Context, response.Writer, call.Aborted);
        else
            await call.Runtime.Postgres.QueryAsync(entity, request, permissions, call.Context, response.Writer, call.Aborted);
        NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task LookupAsync(KeelCall call)
    {
        var entity = RequireEntity(call);
        var query = call.Http.Request.Query;
        string? search = query["search"];
        var take = DefaultLookupTake;
        if (query["take"] is { Count: > 0 } t
            && !int.TryParse(t.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out take))
            throw new KeelQueryException("'take' must be a positive integer.");
        Guid? excludeSubtree = null;
        if (query["excludeSubtree"] is { Count: > 0 } x)
            excludeSubtree = Guid.TryParse(x.ToString(), out var node) ? node : throw new KeelQueryException("'excludeSubtree' must be an object id.");
        var postgres = call.Runtime.Postgres;
        var spec = postgres.Compiler.BuildLookup(entity, search, take, call.Permissions.For(entity), call.Context, excludeSubtree);
        await using var response = new JsonResponse();
        await postgres.WriteLookupAsync(spec, call.Context, response.Writer, call.Aborted);
        NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    /// <summary>Get/lookup/create/patch/delete apply to PostgreSQL entities; telemetry is append-only and has no key.</summary>
    internal static EntityDescriptor RequireEntity(KeelCall call)
    {
        var entity = call.Entity();
        if (entity.Kind == EntityKind.Telemetry)
            throw new KeelQueryException($"'{entity.Caption}' is telemetry: use POST /api/telemetry/{entity.Id} to ingest and /query to read.");
        return entity;
    }

    internal static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";
}

/// <summary><c>/api/telemetry/{entityId}</c>: JSON-array ingest (Create permission) and time-bounded queries, served by ClickHouse.</summary>
internal static class TelemetryEndpoints
{
    public const string IdempotencyHeader = "Idempotency-Key";
    private const int MaxIdempotencyKeyLength = 200;

    public static async Task IngestAsync(KeelCall call)
    {
        var entity = RequireTelemetry(call);
        var permissions = call.Permissions.For(entity);
        if (!permissions.CanCreate) throw KeelForbiddenException.For(MessageCodes.ForbiddenCreate, entity);
        string? key = call.Http.Request.Headers[IdempotencyHeader];
        if (key is { Length: > MaxIdempotencyKeyLength })
            throw new KeelQueryException($"{IdempotencyHeader} exceeds {MaxIdempotencyKeyLength} characters.");
        using var body = await call.ReadBodyAsync();
        var rows = await Keel.Data.ClickHouse.TelemetryIngest.IngestAsync(call.Runtime.ClickHouse.Client, body.WrittenMemory, entity,
            permissions, call.Context, string.IsNullOrEmpty(key) ? null : key, call.Aborted, call.Runtime.Options.TelemetryIngest,
            entity.BusinessZone is null || !call.Runtime.UsesBusinessTime ? null : call.Runtime.BusinessTime.StampResolver(call.Context.TenantId, entity));
        await using var response = new JsonResponse();
        System.Text.Json.JsonSerializer.Serialize(response.Writer, new IngestResult(rows), KeelJsonContext.Default.IngestResult);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http, StatusCodes.Status202Accepted);
    }

    public static async Task QueryAsync(KeelCall call)
    {
        var entity = RequireTelemetry(call);
        var permissions = call.Permissions.For(entity);
        using var body = await call.ReadBodyAsync();
        var request = QueryRequestJson.Parse(body.WrittenSpan);
        call.UseAnchorZone(request.TimeZone);
        call.UseZoneMode(request.ZoneMode, request.TimeZone is not null);
        await call.UseObjectSetsAsync(request.Filter);
        await using var response = new JsonResponse();
        await call.Runtime.ClickHouse.QueryAsync(entity, request, permissions, call.Context, response.Writer, call.Aborted);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    private static EntityDescriptor RequireTelemetry(KeelCall call)
    {
        var entity = call.Entity();
        if (entity.Kind != EntityKind.Telemetry)
            throw new KeelQueryException($"'{entity.Caption}' is not a telemetry entity: use /api/data/{entity.Id}.");
        return entity;
    }
}

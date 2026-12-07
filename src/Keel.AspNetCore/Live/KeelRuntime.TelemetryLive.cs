using Keel.Metadata;
using Keel.Runtime.Live;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.AspNetCore;

public sealed partial class KeelRuntime
{
    /// <summary>
    /// The telemetry ingest path (<c>POST /api/telemetry/{entityId}</c>, and trusted server code such as simulators): validates and inserts
    /// the JSON array (<see cref="Keel.Data.ClickHouse.TelemetryIngest"/>, with business time when the entity has a zone), then hands the
    /// accepted rows to live telemetry — only when somebody subscribed to the entity in the caller's tenant (no work, no allocation
    /// otherwise; the hand-off never blocks).
    /// </summary>
    public Task<int> IngestTelemetryAsync(EntityDescriptor entity, ReadOnlyMemory<byte> utf8Json, EntityPermissions permissions,
        CriteriaContext context, string? idempotencyKey = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(context);
        var bus = Live.Telemetry;
        var tenant = context.TenantId;
        Action<List<TypedValue[]>>? accepted = Options.Live.IsActive && bus.Wants(tenant, entity.Id)
            ? rows => bus.Offer(new TelemetryLiveRows(tenant, entity, rows))
            : null;
        return Keel.Data.ClickHouse.TelemetryIngest.IngestAsync(ClickHouse.Client, utf8Json, entity, permissions, context, idempotencyKey,
            cancellationToken, Options.TelemetryIngest,
            entity.BusinessZone is null || !UsesBusinessTime ? null : BusinessTime.StampResolver(tenant, entity), accepted);
    }
}

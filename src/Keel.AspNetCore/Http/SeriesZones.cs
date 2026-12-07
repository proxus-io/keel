using Keel.AspNetCore.BusinessTime;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Telemetry;
using Keel.Runtime.Time;

namespace Keel.AspNetCore.Http;

/// <summary>
/// The zone of series buckets (<c>zoneMode</c>, README "Business time zones and work calendars"): a pinned <c>timeZone</c> wins; else
/// <c>business</c> (default for an object with a business zone: that object's zone and calendar; for telemetry with a business zone
/// production-day and shift buckets per site from the stored columns, other buckets in the organization zone), <c>tenant</c> (default for
/// cross-object telemetry with a business zone), <c>viewer</c> (default otherwise) or <c>utc</c>. Production-day and shift buckets in one zone
/// use that object's calendar, else the organization's default calendar. A caller who cannot read the telemetry's business-zone path
/// (<see cref="Keel.Runtime.BusinessTime.BusinessZonePath.ReadableBy"/>) is served as for telemetry without a business zone.
/// </summary>
internal static class SeriesZones
{
    /// <summary>Resolves the zone of a cross-object telemetry series.</summary>
    public static async Task<SeriesRequest> TelemetryAsync(KeelCall call, EntityDescriptor entity, SeriesRequest request)
    {
        // A caller who cannot read the site path is served as for telemetry without a business zone (the stored per-site columns stay unused).
        var business = entity.BusinessZone is not null && call.Runtime.UsesBusinessTime
            && Keel.Runtime.BusinessTime.BusinessZonePath.Of(call.Runtime.Registry, entity) is { } path && path.ReadableBy(call.Permissions);
        if (SeriesBuckets.IsBusiness(request.Bucket) && !business)
            throw new KeelQueryException($"'{request.Bucket}' buckets need telemetry with a business zone.");
        var mode = request.ZoneMode ?? (business ? SeriesZoneModes.Tenant : SeriesZoneModes.Viewer);
        if (request.TimeZone is null && mode == SeriesZoneModes.Business)
        {
            var tenantZone = KeelTimeZones.IdOf(call.Time.TenantZone);
            if (!business) return request.With(call.TimeZoneId, request.WeekStart ?? call.WeekStart, SeriesZoneModes.Viewer);
            if (!SeriesBuckets.IsBusiness(request.Bucket)) return request.With(tenantZone, request.WeekStart ?? DayOfWeek.Monday, SeriesZoneModes.Tenant);
            var snapshot = await SnapshotAsync(call);
            return request.With(tenantZone, DayOfWeek.Monday, mode, perSite: BucketPlan.ShiftOrder(snapshot.Calendars.Values));
        }
        return await SingleZoneAsync(call, request, mode, null);
    }

    /// <summary>Resolves the zone of one object's series (<paramref name="of"/>: the object's business time, null without a zone).</summary>
    public static Task<SeriesRequest> ObjectAsync(KeelCall call, SeriesRequest request, BusinessTimeOf? of)
    {
        var mode = request.ZoneMode ?? (of is not null ? SeriesZoneModes.Business : SeriesZoneModes.Viewer);
        if (SeriesBuckets.IsBusiness(request.Bucket) && of is null)
            throw new KeelQueryException($"'{request.Bucket}' buckets need an object with a business zone.");
        if (request.TimeZone is null && mode == SeriesZoneModes.Business && of is not null)
            return Task.FromResult(request.With(of.ZoneId, request.WeekStart ?? DayOfWeek.Monday, mode, of.Clock));
        return SingleZoneAsync(call, request, mode == SeriesZoneModes.Business ? SeriesZoneModes.Viewer : mode, of);
    }

    private static async Task<SeriesRequest> SingleZoneAsync(KeelCall call, SeriesRequest request, string mode, BusinessTimeOf? of)
    {
        var zone = request.TimeZone ?? mode switch
        {
            SeriesZoneModes.Tenant => KeelTimeZones.IdOf(call.Time.TenantZone),
            SeriesZoneModes.Utc => "UTC",
            _ => call.TimeZoneId,
        };
        var weekStart = request.WeekStart ?? (mode == SeriesZoneModes.Viewer ? call.WeekStart : DayOfWeek.Monday);
        BusinessClock? clock = null;
        if (SeriesBuckets.IsBusiness(request.Bucket))
        {
            var info = KeelTimeZones.Find(zone) ?? throw new KeelQueryException("Unknown time zone in 'timeZone'.");
            var calendar = of is not null ? of.Clock.Calendar : (await SnapshotAsync(call)).Calendar(null);
            clock = new BusinessClock(info, calendar);
        }
        return request.With(zone, weekStart, mode, clock);
    }

    private static async ValueTask<Keel.Runtime.BusinessTime.BusinessTimeSnapshot> SnapshotAsync(KeelCall call) =>
        call.Context.Business ?? await call.Runtime.BusinessTimeAsync(call.Context.TenantId, call.Aborted);
}

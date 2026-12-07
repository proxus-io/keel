namespace Keel.Runtime.Time;

/// <summary>
/// Where relative dates (<c>today</c>, <c>thisWeek</c>, day / week / month buckets) are cut: the anchor <see cref="Zone"/> and the first
/// day of the week. User requests anchor in the viewer's zone and week start; system sessions and jobs in the tenant's zone with ISO
/// Monday weeks. <see cref="TenantZone"/> is the organization zone (auto numbers) whatever the anchor is; null when not resolved.
/// </summary>
public sealed record TimeAnchor(TimeZoneInfo Zone, DayOfWeek WeekStart = DayOfWeek.Monday, TimeZoneInfo? TenantZone = null)
{
    /// <summary>UTC, Monday weeks, tenant zone unknown (the anchor when nothing else is known).</summary>
    public static TimeAnchor Utc { get; } = new(TimeZoneInfo.Utc);

    /// <summary>The IANA id of <see cref="Zone"/> (<c>UTC</c> for UTC).</summary>
    public string ZoneId => KeelTimeZones.IdOf(Zone);

    /// <summary>The local calendar date of <paramref name="instant"/> in <see cref="Zone"/>.</summary>
    public DateOnly LocalDate(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Zone).DateTime);

    /// <summary>The UTC instant where local day <paramref name="day"/> starts in <see cref="Zone"/> (a skipped midnight moves to the
    /// first valid local time).</summary>
    public DateTimeOffset StartOf(DateOnly day) => KeelTimeZones.StartOfDay(day, Zone);

    /// <summary>The first day of the week containing <paramref name="day"/>.</summary>
    public DateOnly WeekOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek - (int)WeekStart + 7) % 7));
}

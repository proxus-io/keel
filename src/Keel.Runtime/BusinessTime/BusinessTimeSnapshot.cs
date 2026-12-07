using Keel.Runtime.Time;

namespace Keel.Runtime.BusinessTime;

/// <summary>How relative dates of a request are anchored (<c>zoneMode</c>).</summary>
public enum ZoneMode : byte
{
    /// <summary>Per row in the row's business zone for entities that have one (the default); the anchor zone otherwise.</summary>
    Business,
    /// <summary>Always the request's anchor zone (viewer, organization, UTC or a pinned <c>timeZone</c>).</summary>
    Anchor,
}

/// <summary>
/// What per-row business time needs for one tenant, loaded once per request (cached briefly, <see cref="BusinessTimeCatalog"/>): the
/// distinct zones stored in <c>[TimeZone]</c> members (CASE branches) and the work calendars. The calendar named <c>Default</c> (any case)
/// applies to objects without one. A row whose zone is not listed falls back to the organization zone.
/// </summary>
public sealed class BusinessTimeSnapshot(IReadOnlyList<string> zones, IReadOnlyDictionary<string, WorkCalendar> calendars)
{
    /// <summary>The name of the organization's default calendar (matched ignoring case).</summary>
    public const string DefaultName = "Default";

    /// <summary>At most this many zones and calendars take part in per-row CASE branches.</summary>
    public const int MaxZones = 64, MaxCalendars = 32;

    public static BusinessTimeSnapshot Empty { get; } = new([], new Dictionary<string, WorkCalendar>());

    /// <summary>Distinct IANA ids in use (normalized, resolvable), ordered.</summary>
    public IReadOnlyList<string> Zones { get; } = zones;
    public IReadOnlyDictionary<string, WorkCalendar> Calendars { get; } = calendars;
    private readonly WorkCalendar _default = calendars.FirstOrDefault(c => string.Equals(c.Key, DefaultName, StringComparison.OrdinalIgnoreCase)).Value
        ?? WorkCalendar.None;

    /// <summary>The calendar named <paramref name="name"/>, else the <c>Default</c> calendar, else <see cref="WorkCalendar.None"/>.</summary>
    public WorkCalendar Calendar(string? name) => name is not null && Calendars.TryGetValue(name, out var c) ? c : _default;
}

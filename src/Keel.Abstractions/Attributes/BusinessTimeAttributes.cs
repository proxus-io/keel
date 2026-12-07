namespace Keel;

/// <summary>
/// Marks a <c>string</c> member as an IANA time zone id (<c>Europe/Berlin</c>): validated and normalized on every write like the
/// <c>TimeZone</c> setting kind (Windows ids are stored as their IANA zone, an unknown id is a validation error), edited with the zone
/// picker. An entity with one such member is its own business zone (see <see cref="BusinessZoneAttribute"/>). A tree entity
/// (<see cref="HierarchyAttribute"/>) with a nullable zone member inherits it: the nearest ancestor with a zone wins.
/// Problems are generator errors KEEL071–KEEL074.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class TimeZoneAttribute : Attribute;

/// <summary>
/// Marks a <c>string</c> member as the name of a work calendar (<c>keel.work_calendar</c>: production-day start, shift pattern,
/// holidays). The calendar of an object is the nearest non-empty calendar member along its business-zone path (the object itself first,
/// then each hop, then tree ancestors), else the organization's calendar named <c>Default</c> (none: production day = local day, no shifts).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class WorkCalendarAttribute : Attribute;

/// <summary>
/// Declares where the business zone of an entity's objects comes from: the zone in which its days, weeks, months, production days and
/// shifts are cut (a plant's local time), as opposed to the viewer's zone used for display.
/// <list type="bullet">
/// <item><c>[BusinessZone("Line.Area.Site.TimeZone")]</c>: reference names (the reference member without <c>Id</c>) followed by a
/// <see cref="TimeZoneAttribute"/> member of the last entity (at most 6 hops).</item>
/// <item>Telemetry: <c>[BusinessZone(Scope = nameof(MachineId), ScopeEntity = typeof(Machine))]</c>: a reading has the business zone of
/// the scope object (the scope entity must have one); ingest stores the derived production date and shift per row.</item>
/// <item>Without the attribute: an entity with one [TimeZone] member is its own zone; otherwise the nearest entity reached through
/// containment references (<c>[Reference&lt;T&gt;(Containment = true)]</c>) that has a zone.</item>
/// </list>
/// Errors: KEEL071 invalid path, KEEL072 the target is not a zone, KEEL073 a cycle, KEEL074 ambiguous.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class BusinessZoneAttribute : Attribute
{
    public BusinessZoneAttribute() { }

    public BusinessZoneAttribute(string path) => Path = path;

    /// <summary>Reference names and the zone member, separated by dots; null for telemetry (<see cref="Scope"/>).</summary>
    public string? Path { get; }

    /// <summary>Telemetry: the Guid member holding the id of the <see cref="ScopeEntity"/> object whose business zone applies.</summary>
    public string? Scope { get; set; }

    /// <summary>Telemetry: the [Entity] class of the scope objects.</summary>
    public Type? ScopeEntity { get; set; }
}

/// <summary>When an alarm rule may raise (<see cref="AlarmAttribute.Calendar"/>).</summary>
public enum AlarmCalendar : byte
{
    /// <summary>Always (default).</summary>
    Always,
    /// <summary>Only during a shift of the scope object's work calendar (holidays and gaps between shifts excluded).</summary>
    WorkingTime,
}

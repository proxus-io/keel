namespace Keel.Metadata;

/// <summary>Where an entity's business zone was found (<see cref="BusinessZoneDescriptor.Source"/>).</summary>
public enum BusinessZoneSource : byte
{
    /// <summary><c>[BusinessZone("Line.Site.TimeZone")]</c>.</summary>
    Declared,
    /// <summary>The entity has one <c>[TimeZone]</c> member.</summary>
    Self,
    /// <summary>Derived through containment references to the nearest entity with a zone.</summary>
    Containment,
    /// <summary>Telemetry: the business zone of the scope object (<c>[BusinessZone(Scope = .., ScopeEntity = ..)]</c>).</summary>
    Scope,
}

/// <summary>
/// The business-zone path of an entity (<see cref="BusinessZoneAttribute"/>; generated, never built by reflection): the reference members
/// walked from the entity (<see cref="Steps"/>, member names such as <c>LineId</c>) to the entity holding the <c>[TimeZone]</c> member.
/// Telemetry entities name a scope member and entity instead and take that entity's path.
/// </summary>
public sealed class BusinessZoneDescriptor
{
    /// <summary>The path as written in meta: reference names and the zone member (<c>Line.TimeZone</c>, <c>TimeZone</c> for the entity
    /// itself, <c>Machine</c> for a telemetry scope).</summary>
    public required string Path { get; init; }
    public required BusinessZoneSource Source { get; init; }
    /// <summary>Reference member names from the entity to <see cref="ZoneEntityId"/>, in order; empty for <see cref="BusinessZoneSource.Self"/>
    /// and <see cref="BusinessZoneSource.Scope"/>.</summary>
    public IReadOnlyList<string> Steps { get; init; } = [];
    /// <summary>The entity holding the zone member (for <see cref="BusinessZoneSource.Scope"/>: the scope entity's zone entity).</summary>
    public required string ZoneEntityId { get; init; }
    /// <summary>The <c>[TimeZone]</c> member of <see cref="ZoneEntityId"/>.</summary>
    public required string ZoneMember { get; init; }
    /// <summary>Telemetry: the Guid member holding the scope object id.</summary>
    public string? ScopeMember { get; init; }
    /// <summary>Telemetry: the scope entity (which has its own business zone).</summary>
    public string? ScopeEntityId { get; init; }
}

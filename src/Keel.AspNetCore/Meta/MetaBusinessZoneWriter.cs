using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.BusinessTime;
using Keel.Runtime.Security;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// <c>"businessZone":{"path","zoneEntity","zoneMember","source","inherit"?,"calendar"?,"scope"?:{"member","entity"}}</c> of an entity,
/// written only when the caller can read every hop of the path (the reference members, the hop entities and the zone member; for
/// telemetry also the scope member and the scope entity's path). Otherwise it is omitted and the server uses the organization zone for
/// the caller, so the path reveals nothing the caller could not read.
/// </summary>
public static class MetaBusinessZoneWriter
{
    public static void Write(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, EffectivePermissions permissions)
    {
        ArgumentNullException.ThrowIfNull(w);
        if (BusinessZonePath.Of(registry, e) is not { } path || !Readable(path, permissions)) return;
        var zonePath = path.Scope ?? path;
        w.WriteStartObject("businessZone");
        w.WriteString("path", path.Descriptor.Path);
        w.WriteString("zoneEntity", path.ZoneEntity.Id);
        w.WriteString("zoneMember", path.ZoneMember.Name);
        w.WriteString("source", path.Descriptor.Source switch
        {
            BusinessZoneSource.Declared => "declared",
            BusinessZoneSource.Self => "self",
            BusinessZoneSource.Containment => "containment",
            _ => "scope",
        });
        if (BusinessZonePath.Inherits(path.ZoneEntity, path.ZoneMember)) w.WriteBoolean("inherit", true);
        if (path.HasCalendar) w.WriteBoolean("calendar", true);
        if (path.Scope is not null)
        {
            w.WriteStartObject("scope");
            w.WriteString("member", path.Descriptor.ScopeMember);
            w.WriteString("entity", zonePath.Entity.Id);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    /// <summary>True when <paramref name="permissions"/> may read the whole path (see the class remarks).</summary>
    public static bool Readable(BusinessZonePath path, EffectivePermissions permissions)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(permissions);
        if (path.Scope is { } scope)
        {
            var own = permissions.For(path.Entity);
            var scopeMember = path.Entity.FindMember(path.Descriptor.ScopeMember ?? "");
            if (!own.CanRead || scopeMember is null || !own.CanReadMember(scopeMember.Index)) return false;
            return Readable(scope, permissions);
        }
        foreach (var hop in path.Hops)
        {
            var from = permissions.For(hop.From);
            if (!from.CanRead || !from.CanReadMember(hop.Reference.Index)) return false;
        }
        var zone = permissions.For(path.ZoneEntity);
        return zone.CanRead && zone.CanReadMember(path.ZoneMember.Index);
    }
}

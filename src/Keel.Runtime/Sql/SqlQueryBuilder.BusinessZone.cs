using System.Text;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.BusinessTime;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Time;

namespace Keel.Runtime.Sql;

/// <summary>
/// Per-row business time: a relative period (<c>inPeriod</c>) or a <c>today</c> comparison on an entity with a business zone is compiled
/// once per zone (and calendar) of the tenant's <see cref="BusinessTimeSnapshot"/> and chosen per row:
/// <c>(SELECT CASE k.z WHEN $z1 THEN (cond in z1) .. ELSE (cond in the organization zone) END FROM (SELECT zone AS z, calendar AS c) AS k)</c>.
/// <para>PostgreSQL: the zone and calendar are read through the path (one scalar subquery per hop, tenant-bound; in user mode with each
/// hop's read predicate and member permissions, so a hidden site yields NULL and the row falls back to the organization zone: nothing
/// about the hidden zone is observable). A tree member that is NULL is inherited from the nearest ancestor with a value (primary-key
/// lookups of the path ids). ClickHouse: the stored <c>business_zone</c> / <c>work_calendar</c> columns of the row (derived at ingest,
/// history frozen).</para>
/// Weeks of per-row periods start on Monday (ISO, site reports); calendar periods use the row's calendar, else the organization default.
/// </summary>
internal sealed partial class SqlQueryBuilder
{
    /// <summary>Most CASE branches (zones × calendars) of one per-row condition.</summary>
    public const int MaxBusinessBranches = 512;

    /// <summary>ClickHouse columns derived at ingest for telemetry with a business zone.</summary>
    public const string ZoneColumn = BusinessTimeColumns.Zone, CalendarColumn = BusinessTimeColumns.Calendar,
        ProductionDateColumn = BusinessTimeColumns.ProductionDate, ShiftColumn = BusinessTimeColumns.Shift;

    /// <summary>True when <paramref name="node"/> depends on the anchor zone and <paramref name="entity"/> resolves it per row.</summary>
    private bool PerRow(CriteriaNode node, EntityDescriptor entity, out BusinessZonePath path)
    {
        path = null!;
        if (Context.ZoneMode != ZoneMode.Business || Context.Business is null) return false;
        var zoneDependent = node switch
        {
            PeriodNode => true,
            CompareNode c => ZoneVariable(c.Value),
            InNode i => i.Values.Any(ZoneVariable),
            BetweenNode b => ZoneVariable(b.Low) || ZoneVariable(b.High),
            _ => false,
        };
        if (!zoneDependent || BusinessZonePath.Of(Resolver.Registry, entity) is not { } p) return false;
        path = p;
        return true;
    }

    private static bool ZoneVariable(Operand o) =>
        o.Kind == OperandKind.Variable && o.Text is CriteriaVariables.Today or CriteriaVariables.Now;

    /// <summary>Compiles <paramref name="node"/> per zone (and calendar for calendar periods) and selects the branch per row.</summary>
    private string PerRowCriteria(CriteriaNode node, EntityDescriptor entity, string alias, EntityPermissions? user, bool allowReferences,
        BusinessZonePath path)
    {
        var snapshot = Context.Business!;
        var calendars = node is PeriodNode p && PeriodNode.IsCalendar(p.Period) ? snapshot.Calendars.Keys.Order(StringComparer.Ordinal).ToList() : null;
        var zones = snapshot.Zones;
        if ((zones.Count + 1) * ((calendars?.Count ?? 0) + 1) > MaxBusinessBranches)
            throw new KeelQueryException("Too many business zones and work calendars for per-row periods; pin a zone with 'timeZone'.");

        var clickHouse = path.IsTelemetry;
        string zoneKey, calendarKey;
        string? derived = null;
        if (clickHouse)
        {
            zoneKey = Column(alias, ZoneColumn);
            calendarKey = Column(alias, CalendarColumn);
        }
        else
        {
            var z = ValueOf(path, 0, alias, user is not null, calendar: false) ?? "NULL";
            var c = calendars is null ? "NULL" : ValueOf(path, 0, alias, user is not null, calendar: true) ?? "NULL";
            derived = "(SELECT " + z + " AS z, " + c + " AS c) AS bk";
            zoneKey = "bk.z";
            calendarKey = "bk.c";
        }

        var outer = Context;
        var tenantZone = outer.Time.TenantZone ?? outer.Time.Zone;
        try
        {
            var sb = new StringBuilder("CASE ").Append(zoneKey);
            foreach (var zone in zones)
            {
                if (KeelTimeZones.Find(zone) is not { } info) continue;
                sb.Append(" WHEN ").Append(Param(TypedValue.String(zone), null)).Append(" THEN ")
                    .Append(Branch(node, entity, alias, user, allowReferences, info, calendars, calendarKey, outer));
            }
            sb.Append(" ELSE ").Append(Branch(node, entity, alias, user, allowReferences, tenantZone, calendars, calendarKey, outer)).Append(" END");
            return derived is null ? "(" + sb + ")" : "(SELECT " + sb + " FROM " + derived + ")";
        }
        finally
        {
            Context = outer;
        }
    }

    private string Branch(CriteriaNode node, EntityDescriptor entity, string alias, EntityPermissions? user, bool allowReferences,
        TimeZoneInfo zone, List<string>? calendars, string calendarKey, CriteriaContext outer)
    {
        var anchor = new TimeAnchor(zone, DayOfWeek.Monday, outer.Time.TenantZone);
        if (calendars is null)
        {
            Context = outer with { Time = anchor, ZoneMode = ZoneMode.Anchor };
            return "(" + Compile(node, entity, alias, user, allowReferences) + ")";
        }
        var snapshot = outer.Business!;
        var sb = new StringBuilder("(CASE ").Append(calendarKey);
        foreach (var name in calendars)
        {
            Context = outer with { Time = anchor, ZoneMode = ZoneMode.Anchor, WorkCalendar = snapshot.Calendars[name] };
            sb.Append(" WHEN ").Append(Param(TypedValue.String(name), null)).Append(" THEN (")
                .Append(Compile(node, entity, alias, user, allowReferences)).Append(')');
        }
        Context = outer with { Time = anchor, ZoneMode = ZoneMode.Anchor, WorkCalendar = snapshot.Calendar(null) };
        return sb.Append(" ELSE (").Append(Compile(node, entity, alias, user, allowReferences)).Append(") END)").ToString();
    }

    /// <summary>
    /// The zone (or calendar) of the row <paramref name="alias"/> at position <paramref name="position"/> of the path: its own member
    /// (calendar: nearest non-NULL first; tree members inherited), else the next hop's value through a scalar subquery. Null when nothing on
    /// the remaining path can supply it (or, in user mode, when the caller cannot read the needed reference or member).
    /// </summary>
    public string? ValueOf(BusinessZonePath path, int position, string alias, bool userMode, bool calendar)
    {
        var entity = path.Chain[position];
        var permissions = Permissions.Owner.For(entity);
        var member = calendar ? path.CalendarMembers[position] : position == path.Hops.Count ? path.ZoneMember : null;
        string? own = null;
        if (member is not null && (!userMode || permissions.CanReadMember(member.Index)))
        {
            own = Column(alias, member);
            if (BusinessZonePath.Inherits(entity, member)) own = "COALESCE(" + own + ", " + Ancestor(entity, member, alias, userMode) + ")";
        }
        if (position == path.Hops.Count) return own;
        var hop = path.Hops[position];
        string? inner = null;
        var target = Permissions.Owner.For(hop.To);
        if ((!userMode || (permissions.CanReadMember(hop.Reference.Index) && target.CanRead)))
        {
            var s = new SqlQueryBuilder(this, hop.To, target);
            if (s.ValueOf(path, position + 1, s.Alias, userMode, calendar) is { } value)
            {
                var where = new List<string>
                {
                    Column(s.Alias, TenantColumn) + " = " + Column(alias, TenantColumn),
                    Column(s.Alias, hop.To.Key!) + " = " + Column(alias, hop.Reference),
                };
                if (userMode && target.ReadPredicate is not ConstantNode)
                    where.Add(s.Compile(target.ReadPredicate, hop.To, s.Alias, null, allowReferences: true));
                inner = "(SELECT " + value + s.From() + " WHERE " + string.Join(" AND ", where) + ")";
            }
        }
        return own is null ? inner : inner is null ? own : "COALESCE(" + own + ", " + inner + ")";
    }

    /// <summary>The nearest ancestor's non-NULL <paramref name="member"/> (path ids: primary-key lookups; readable ancestors in user mode).</summary>
    private string Ancestor(EntityDescriptor tree, MemberDescriptor member, string alias, bool userMode)
    {
        var permissions = Permissions.Owner.For(tree);
        var a = new SqlQueryBuilder(this, tree, permissions);
        var where = new List<string>
        {
            Column(a.Alias, TenantColumn) + " = " + Column(alias, TenantColumn),
            Column(a.Alias, tree.Key!) + " = ANY (" + PathIds("NULLIF(" + Column(alias, HierarchyDescriptor.PathColumn) + ", '')") + ")",
            Column(a.Alias, tree.Key!) + " <> " + Column(alias, tree.Key!),
            Column(a.Alias, member) + " IS NOT NULL",
        };
        if (userMode && permissions.ReadPredicate is ConstantNode { Value: false }) return "NULL";
        if (userMode && permissions.ReadPredicate is not ConstantNode)
            where.Add(a.Compile(permissions.ReadPredicate, tree, a.Alias, null, allowReferences: true));
        return "(SELECT " + Column(a.Alias, member) + a.From() + " WHERE " + string.Join(" AND ", where)
            + " ORDER BY length(" + Column(a.Alias, HierarchyDescriptor.PathColumn) + ") DESC LIMIT 1)";
    }
}

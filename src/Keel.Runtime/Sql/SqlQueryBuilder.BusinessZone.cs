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
/// <c>((cond in z1) OR .. OR (cond in the organization zone)) AND (CASE zone WHEN $z1 THEN (cond in z1) .. ELSE (cond in the organization
/// zone) END)</c>: the disjunction on the row's own columns first, so the zone is looked up only for candidate rows.
/// <para>PostgreSQL: the zone and calendar are read through the path (one scalar subquery per hop, tenant-bound; in user mode with each
/// hop's read predicate and member permissions, so a hidden site yields NULL and the row falls back to the organization zone: nothing
/// about the hidden zone is observable). A tree member that is NULL is inherited from the nearest ancestor with a value (primary-key
/// lookups of the path ids). ClickHouse: the stored <c>business_zone</c> / <c>work_calendar</c> columns of the row (derived at ingest,
/// history frozen); in user mode only when the caller can read the site path (<see cref="BusinessZonePath.ReadableBy"/>), else every row
/// uses the organization zone and default calendar. All per-row conditions of a statement share <see cref="MaxStatementBranches"/>.</para>
/// Weeks of per-row periods start on Monday (ISO, site reports); calendar periods use the row's calendar, else the organization default.
/// </summary>
internal sealed partial class SqlQueryBuilder
{
    /// <summary>Most CASE branches (zones × calendars) of one per-row condition.</summary>
    public const int MaxBusinessBranches = 512;

    /// <summary>Most CASE branches of all per-row conditions of one statement (each condition is compiled once per branch).</summary>
    public const int MaxStatementBranches = 512;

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
        if (path.IsTelemetry && user is not null && !path.ReadableBy(Permissions.Owner))
            return HiddenSite(node, entity, alias, user, allowReferences, snapshot);
        var calendars = node is PeriodNode p && PeriodNode.IsCalendar(p.Period) ? snapshot.Calendars.Keys.Order(StringComparer.Ordinal).ToList() : null;
        var zones = snapshot.Zones;
        var branches = (zones.Count + 1) * ((calendars?.Count ?? 0) + 1);
        if (branches > MaxBusinessBranches)
            throw new KeelQueryException("Too many business zones and work calendars for per-row periods; pin a zone with 'timeZone'.");
        if ((_scopes[1] += branches) > MaxStatementBranches)
            throw new KeelQueryException("Too many per-row business-time conditions in one query; pin a zone with 'timeZone'.");

        // A simple CASE evaluates its operand once; the calendar operand sits in each zone branch and runs only in the chosen one.
        var lookedUp = !path.IsTelemetry;
        var zoneKey = lookedUp ? ValueOf(path, 0, alias, user is not null, calendar: false) ?? "NULL" : Column(alias, ZoneColumn);
        var calendarKey = !lookedUp ? Column(alias, CalendarColumn)
            : calendars is null ? "NULL" : ValueOf(path, 0, alias, user is not null, calendar: true) ?? "NULL";

        var outer = Context;
        var tenantZone = outer.Time.TenantZone ?? outer.Time.Zone;
        try
        {
            var sb = new StringBuilder("CASE ").Append(zoneKey);
            var any = new List<string>();
            foreach (var zone in zones)
            {
                if (KeelTimeZones.Find(zone) is not { } info) continue;
                sb.Append(" WHEN ").Append(Param(TypedValue.String(zone), null)).Append(" THEN ")
                    .Append(Branch(node, entity, alias, user, allowReferences, info, calendars, calendarKey, outer, any));
            }
            sb.Append(" ELSE ").Append(Branch(node, entity, alias, user, allowReferences, tenantZone, calendars, calendarKey, outer, any)).Append(" END");
            if (!lookedUp) return "(" + sb + ")";
            // The row matches some branch or none: test the branches on the row's own columns first (cheap, indexable), so the zone is
            // looked up only for candidates (same result in three-valued logic: the CASE implies the disjunction). Placeholders repeat.
            return "((" + string.Join(" OR ", any) + ") AND (" + sb + "))";
        }
        finally
        {
            Context = outer;
        }
    }

    /// <summary>
    /// Telemetry whose site path the caller cannot read: the row's stored zone and calendar stay unused and every row is evaluated in the
    /// organization zone and default calendar (as a hidden site on PostgreSQL), so nothing about the hidden site is observable.
    /// </summary>
    private string HiddenSite(CriteriaNode node, EntityDescriptor entity, string alias, EntityPermissions user, bool allowReferences,
        BusinessTimeSnapshot snapshot)
    {
        var outer = Context;
        try
        {
            Context = outer with { Time = new TimeAnchor(outer.Time.TenantZone ?? outer.Time.Zone, DayOfWeek.Monday, outer.Time.TenantZone),
                ZoneMode = ZoneMode.Anchor, WorkCalendar = snapshot.Calendar(null) };
            return "(" + Compile(node, entity, alias, user, allowReferences) + ")";
        }
        finally
        {
            Context = outer;
        }
    }

    /// <summary>One zone's condition (a CASE over the calendars for calendar periods); every compiled condition is added to <paramref name="any"/>.</summary>
    private string Branch(CriteriaNode node, EntityDescriptor entity, string alias, EntityPermissions? user, bool allowReferences,
        TimeZoneInfo zone, List<string>? calendars, string calendarKey, CriteriaContext outer, List<string> any)
    {
        var anchor = new TimeAnchor(zone, DayOfWeek.Monday, outer.Time.TenantZone);
        string Condition()
        {
            var c = "(" + Compile(node, entity, alias, user, allowReferences) + ")";
            any.Add(c);
            return c;
        }
        if (calendars is null)
        {
            Context = outer with { Time = anchor, ZoneMode = ZoneMode.Anchor };
            return Condition();
        }
        var snapshot = outer.Business!;
        var sb = new StringBuilder("(CASE ").Append(calendarKey);
        foreach (var name in calendars)
        {
            Context = outer with { Time = anchor, ZoneMode = ZoneMode.Anchor, WorkCalendar = snapshot.Calendars[name] };
            sb.Append(" WHEN ").Append(Param(TypedValue.String(name), null)).Append(" THEN ").Append(Condition());
        }
        Context = outer with { Time = anchor, ZoneMode = ZoneMode.Anchor, WorkCalendar = snapshot.Calendar(null) };
        return sb.Append(" ELSE ").Append(Condition()).Append(" END)").ToString();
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

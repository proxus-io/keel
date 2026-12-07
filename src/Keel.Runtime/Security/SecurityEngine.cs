using System.Collections.Concurrent;
using System.Collections.Frozen;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Security;

namespace Keel.Runtime.Security;

/// <summary>
/// Compiles role definitions into <see cref="EffectivePermissions"/>, cached per sorted set of known role names.
/// Semantics (see <see cref="RoleDefinition"/>):
/// <list type="number">
/// <item>Any administrative role ⇒ everything allowed, all predicates TRUE.</item>
/// <item>A type-level deny of an operation in ANY role denies it outright (deny wins across roles, over object and member allows).</item>
/// <item>A type-level allow (explicit, or by policy: AllowAllByDefault ⇒ all, ReadOnlyAllByDefault ⇒ Read|Navigate) grants the
/// operation on all objects except those matching an object deny: predicate = AND(NOT (deny_i IS TRUE)). A deny matches only
/// where its criteria are TRUE: an object whose deny field is NULL is not denied (see <see cref="CriteriaSimplifier.IsTrue"/>).
/// Object criteria are evaluated over true data: a reference path ("Category.Code") reads the referenced object even when the
/// caller cannot read it (it is NULL only for a NULL foreign key).</item>
/// <item>Otherwise object allows (Read/Write/Delete) grant matching objects: OR(allow_i) AND NOT deny_j.</item>
/// <item>Otherwise member allows (Read/Write) grant the operation on all objects (minus object denies), restricted to the allowed members.</item>
/// <item>Members: a member deny in any role wins; the key is always readable when the type is readable and never writable. Create
/// follows the member write rules: write denies apply, and a members-only Write grant limits creatable members to its allow-list
/// (plus the key); a role with Create but no Write grant at all may set every member.</item>
/// <item>Create and Navigate are type-level only.</item>
/// <item>Telemetry entities accept type-level and member rules, and object rules for Read only (other object rules are rejected at
/// construction): reads (rows, groups, series) filter by them, ingest (Create) stays type-level.</item>
/// </list>
/// Unknown role names grant nothing. Role definitions are validated eagerly (unknown entities, members, fields, operations).
/// </summary>
public sealed class SecurityEngine
{
    private readonly FrozenDictionary<string, RoleDefinition> _roles;
    private readonly ConcurrentDictionary<string, EffectivePermissions> _cache = new(StringComparer.Ordinal);

    private readonly FrozenDictionary<string, StateMachineDescriptor?[]> _stateOwned;
    private readonly bool _systemMode;

    public SecurityEngine(ModelRegistry registry, IEnumerable<RoleDefinition> roles, Audit.AuditPolicy? audit = null)
        : this(registry, roles, audit, systemMode: false)
    {
    }

    /// <param name="systemMode">Trusted server code (<see cref="SystemPermissions"/>): state members stay writable.</param>
    internal SecurityEngine(ModelRegistry registry, IEnumerable<RoleDefinition> roles, Audit.AuditPolicy? audit, bool systemMode)
    {
        Registry = registry;
        _systemMode = systemMode;
        _stateOwned = registry.StateMachines.GroupBy(m => m.EntityId, StringComparer.Ordinal).ToFrozenDictionary(g => g.Key, g =>
        {
            var owned = new StateMachineDescriptor?[registry.Get(g.Key).Members.Count];
            foreach (var m in g) owned[m.MemberIndex] = m;
            return owned;
        }, StringComparer.Ordinal);
        Audit = audit ?? Runtime.Audit.AuditPolicy.Default;
        var dict = new Dictionary<string, RoleDefinition>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            if (!dict.TryAdd(role.Name, role))
                throw new InvalidOperationException($"Duplicate role '{role.Name}'.");
            Validate(role);
        }
        _roles = dict.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public ModelRegistry Registry { get; }
    /// <summary>Which entities are audited and the history default (<see cref="EffectivePermissions.CanReadHistory"/>).</summary>
    public Audit.AuditPolicy Audit { get; }
    public IEnumerable<string> RoleNames => _roles.Keys;

    /// <summary>The definition of a known role (null when unknown). For administrative tools (<see cref="PermissionExplainer"/>,
    /// <see cref="SecurityMatrix"/>); enforcement always goes through <see cref="For(IEnumerable{string})"/>.</summary>
    public RoleDefinition? FindRole(string name) => _roles.GetValueOrDefault(name);

    /// <summary>Every known role definition (administrative tools only).</summary>
    public IReadOnlyCollection<RoleDefinition> Roles => _roles.Values;

    public EffectivePermissions For(CurrentUser user) => For(user.Roles);

    public EffectivePermissions For(IEnumerable<string> roleNames)
    {
        var known = roleNames.Where(_roles.ContainsKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var key = string.Join('\u001f', known);
        return _cache.GetOrAdd(key, static (_, state) => state.Engine.Build(state.Known), (Engine: this, Known: known));
    }

    private EffectivePermissions Build(string[] roleNames)
    {
        var roles = roleNames.Select(n => _roles[n]).ToArray();
        var admin = roles.Any(r => r.IsAdministrative);
        var allowed = roles.SelectMany(r => r.AllowedActions).ToHashSet(StringComparer.Ordinal);
        var denied = roles.SelectMany(r => r.DeniedActions).ToHashSet(StringComparer.Ordinal);
        return new EffectivePermissions(roleNames, admin,
            owner => Registry.Entities.Select(e =>
            {
                var owned = _stateOwned.GetValueOrDefault(e.Id);
                var ownership = owned is null || _systemMode ? null : new StateOwnership(owned, admin, allowed, denied, e.Id);
                var numbering = !_systemMode;
                return admin ? Administrative(owner, e, owned, ownership, numbering) : Compute(owner, e, roles, owned, ownership, numbering);
            }),
            allowed, denied, Audit);
    }

    /// <summary>
    /// The state member of a state machine is owned by its transitions: it is writable / creatable only with the <c>$setState</c>
    /// capability (allowed in some role, denied in none), or for administrative roles when the machine allows
    /// <see cref="Keel.Logic.StateDirectEdit.Administrators"/> (still subject to a deny).
    /// </summary>
    private sealed class StateOwnership(StateMachineDescriptor?[] owned, bool admin, HashSet<string> allowed, HashSet<string> denied, string entityId)
    {
        private readonly string _capability = entityId + "." + EffectivePermissions.SetStateCapability;

        public void Apply(bool[] write, bool[] create)
        {
            var isDenied = denied.Contains(_capability);
            var isAllowed = !isDenied && allowed.Contains(_capability);
            for (var i = 0; i < owned.Length; i++)
            {
                if (owned[i] is not { } machine) continue;
                var direct = !isDenied && (isAllowed || (admin && machine.DirectEdit == Keel.Logic.StateDirectEdit.Administrators));
                write[i] &= direct;
                create[i] &= direct;
            }
        }
    }

    /// <summary>
    /// An <see cref="AutoNumberAttribute"/> member is owned by the numbering: no role (administrators included) may write or create it;
    /// the session assigns it as a trusted value. Trusted server code (<see cref="SystemPermissions"/>) may still set it (imports).
    /// </summary>
    private static void OwnAutoNumbers(EntityDescriptor e, bool[] write, bool[] create)
    {
        foreach (var m in e.Members)
        {
            if (m.AutoNumber is null) continue;
            write[m.Index] = false;
            create[m.Index] = false;
        }
    }

    private static EntityPermissions Administrative(EffectivePermissions owner, EntityDescriptor e, StateMachineDescriptor?[]? owned,
        StateOwnership? ownership, bool numbering)
    {
        var all = Enumerable.Repeat(true, e.Members.Count).ToArray();
        var create = Enumerable.Repeat(true, e.Members.Count).ToArray();
        var write = e.Members.Select(m => !m.IsKey).ToArray();
        ownership?.Apply(write, create);
        if (numbering) OwnAutoNumbers(e, write, create);
        return new EntityPermissions(owner, e, true, true, ConstantNode.True, ConstantNode.True, ConstantNode.True, all, write, create,
            StateMembers(owned), Enumerable.Repeat(true, e.Series.Count).ToArray());
    }

    private static bool[]? StateMembers(StateMachineDescriptor?[]? owned) => owned?.Select(m => m is not null).ToArray();

    private sealed class Rules
    {
        public Operations Allow, Deny;
        public readonly List<CriteriaNode> ReadAllow = [], ReadDeny = [], WriteAllow = [], WriteDeny = [], DeleteAllow = [], DeleteDeny = [];
        public readonly HashSet<string> MemberReadAllow = new(StringComparer.Ordinal), MemberReadDeny = new(StringComparer.Ordinal);
        public readonly HashSet<string> MemberWriteAllow = new(StringComparer.Ordinal), MemberWriteDeny = new(StringComparer.Ordinal);
    }

    private static EntityPermissions Compute(EffectivePermissions owner, EntityDescriptor e, IEnumerable<RoleDefinition> roles,
        StateMachineDescriptor?[]? owned, StateOwnership? ownership, bool numbering)
    {
        var r = new Rules();
        foreach (var role in roles)
        {
            r.Allow |= role.Policy switch
            {
                PermissionPolicy.AllowAllByDefault => Operations.All,
                PermissionPolicy.ReadOnlyAllByDefault => Operations.Read | Operations.Navigate,
                _ => Operations.None,
            };
            foreach (var tp in role.Types)
            {
                if (!string.Equals(tp.EntityId, e.Id, StringComparison.Ordinal)) continue;
                r.Allow |= tp.Allow;
                r.Deny |= tp.Deny;
                foreach (var o in tp.Objects)
                {
                    if (o.Operations.HasFlag(Operations.Read)) (o.Deny ? r.ReadDeny : r.ReadAllow).Add(o.Criteria);
                    if (o.Operations.HasFlag(Operations.Write)) (o.Deny ? r.WriteDeny : r.WriteAllow).Add(o.Criteria);
                    if (o.Operations.HasFlag(Operations.Delete)) (o.Deny ? r.DeleteDeny : r.DeleteAllow).Add(o.Criteria);
                }
                foreach (var m in tp.MemberRules)
                {
                    if (m.Operations.HasFlag(Operations.Read)) (m.Deny ? r.MemberReadDeny : r.MemberReadAllow).UnionWith(m.Members);
                    if (m.Operations.HasFlag(Operations.Write)) (m.Deny ? r.MemberWriteDeny : r.MemberWriteAllow).UnionWith(m.Members);
                }
            }
        }

        // A deny field may be NULL when the member is nullable or the path crosses a reference (NULL FK or a NULL target member).
        // Permission predicates compile reference paths through trusted joins (true data, see SqlQueryBuilder), so an unreadable
        // target never turns a deny field NULL: the guard only keeps objects with a NULL foreign key visible.
        Func<string, bool> mayBeNull = path => path.Contains('.', StringComparison.Ordinal) || e.FindMember(path) is not { IsNullable: false };
        var (read, readMembersOnly) = Grant(r, Operations.Read, r.ReadAllow, r.ReadDeny, r.MemberReadAllow, mayBeNull);
        var (write, writeMembersOnly) = Grant(r, Operations.Write, r.WriteAllow, r.WriteDeny, r.MemberWriteAllow, mayBeNull);
        var (delete, _) = Grant(r, Operations.Delete, r.DeleteAllow, r.DeleteDeny, null, mayBeNull);
        var canCreate = Has(r, Operations.Create);
        var canNavigate = Has(r, Operations.Navigate);

        var n = e.Members.Count;
        bool[] readM = new bool[n], writeM = new bool[n], createM = new bool[n];
        var canRead = read is not ConstantNode { Value: false };
        var canWrite = write is not ConstantNode { Value: false };
        for (var i = 0; i < n; i++)
        {
            var m = e.Members[i];
            readM[i] = canRead && (m.IsKey || (!r.MemberReadDeny.Contains(m.Name) && (!readMembersOnly || r.MemberReadAllow.Contains(m.Name))));
            writeM[i] = canWrite && !m.IsKey && !r.MemberWriteDeny.Contains(m.Name)
                && (!writeMembersOnly || r.MemberWriteAllow.Contains(m.Name));
            // When Write comes from member allow-lists only, Create is limited to the same members (and the key): a create must not
            // set values the role could never write afterwards. A create-only role (no Write grant at all) keeps every member.
            createM[i] = canCreate && !r.MemberWriteDeny.Contains(m.Name)
                && (!writeMembersOnly || m.IsKey || r.MemberWriteAllow.Contains(m.Name));
        }
        ownership?.Apply(writeM, createM);
        if (numbering) OwnAutoNumbers(e, writeM, createM);
        // Time series are members for permissions: a member read deny (or a member-only grant without them) hides a series by name.
        var readS = e.Series.Select(s => canRead && !r.MemberReadDeny.Contains(s.Name) && (!readMembersOnly || r.MemberReadAllow.Contains(s.Name)))
            .ToArray();
        return new EntityPermissions(owner, e, canCreate, canNavigate, read, write, delete, readM, writeM, createM, StateMembers(owned), readS);
    }

    private static bool Has(Rules r, Operations op) => (r.Allow & op) != 0 && (r.Deny & op) == 0;

    /// <summary>Returns the row predicate for <paramref name="op"/> and whether the grant comes from member allows only.</summary>
    private static (CriteriaNode Predicate, bool MembersOnly) Grant(Rules r, Operations op,
        IReadOnlyCollection<CriteriaNode> allows, IEnumerable<CriteriaNode> denies, HashSet<string>? memberAllows, Func<string, bool> mayBeNull)
    {
        if ((r.Deny & op) != 0) return (ConstantNode.False, false);
        var notDenied = denies.Select(d => CriteriaSimplifier.Not(CriteriaSimplifier.IsTrue(d, mayBeNull))).ToList();
        if ((r.Allow & op) != 0) return (CriteriaSimplifier.And(notDenied), false);
        if (allows.Count > 0) return (CriteriaSimplifier.And([CriteriaSimplifier.Or(allows), .. notDenied]), false);
        if (memberAllows is { Count: > 0 }) return (CriteriaSimplifier.And(notDenied), true);
        return (ConstantNode.False, false);
    }

    // ----------------------------------------------------------------- validation

    /// <summary><c>{EntityId}.$history</c> / <c>{EntityId}.$export</c> / <c>{EntityId}.$setState</c> of a known entity, or the framework
    /// capabilities <c>Keel.$branding</c>, <c>Keel.$settings</c>, <c>Keel.$users</c>, <c>Keel.$alarms</c>, <c>Keel.$schedules</c>, <c>Keel.$dashboards</c>, <c>Keel.$dashboards.share</c> and <c>{RuleId}.$alarm</c> of a declared
    /// alarm rule.</summary>
    private bool IsCapability(string id)
    {
        if (id == EffectivePermissions.BrandingCapability) return true;
        if (id == EffectivePermissions.SettingsCapability) return true;
        if (id == EffectivePermissions.UsersCapability) return true;
        if (id == EffectivePermissions.AlarmsCapability) return true;
        if (id == EffectivePermissions.SchedulesCapability) return true;
        if (id is EffectivePermissions.DashboardsCapability or EffectivePermissions.DashboardsShareCapability) return true;
        // DenyAlarm: {RuleId}.$alarm of a rule the model declares.
        if (id.EndsWith("." + Keel.Security.RoleBuilder.AlarmRuleCapability, StringComparison.Ordinal))
        {
            var ruleId = id[..^(Keel.Security.RoleBuilder.AlarmRuleCapability.Length + 1)];
            return Registry.Entities.Any(e => e.Alarms.Any(a => string.Equals(a.Id, ruleId, StringComparison.Ordinal)));
        }
        foreach (var suffix in (ReadOnlySpan<string>)[EffectivePermissions.HistoryCapability, EffectivePermissions.ExportCapability,
                     EffectivePermissions.SetStateCapability, EffectivePermissions.ImportCapability, EffectivePermissions.BulkEditCapability,
                     EffectivePermissions.AttachmentsCapability])
            if (id.EndsWith("." + suffix, StringComparison.Ordinal) && Registry.Find(id[..^(suffix.Length + 1)]) is not null) return true;
        return false;
    }

    private void Validate(RoleDefinition role)
    {
        foreach (var id in role.AllowedActions.Concat(role.DeniedActions))
            if (Registry.FindAction(id) is null && !Registry.IsActionGroup(id) && !IsCapability(id))
                throw new InvalidOperationException($"Role '{role.Name}' references unknown action '{id}'.");
        var resolver = new FieldResolver(Registry);
        var probe = new CriteriaContext(Guid.Empty, Guid.Empty, DateTimeOffset.UnixEpoch);
        foreach (var tp in role.Types)
        {
            var entity = Registry.Find(tp.EntityId)
                ?? throw new InvalidOperationException($"Role '{role.Name}' references unknown entity '{tp.EntityId}'.");
            // Telemetry object rules restrict reading only (rows/groups/series filter by them in SQL): telemetry is append-only, and
            // ingested rows are never checked against object criteria, so object Write/Delete (and Create, always type-level) do not apply.
            if (entity.Kind == EntityKind.Telemetry && tp.Objects.Any(o => o.Operations != Operations.Read))
                throw new InvalidOperationException(
                    $"Role '{role.Name}': object permissions on telemetry entity '{tp.EntityId}' support only Read. Telemetry is " +
                    "append-only and ingested rows are not checked against object criteria; use type-level permissions for ingest.");
            foreach (var o in tp.Objects)
            {
                if (o.Operations == Operations.None || (o.Operations & ~(Operations.Read | Operations.Write | Operations.Delete)) != 0)
                    throw new InvalidOperationException($"Role '{role.Name}': object permissions on '{tp.EntityId}' support only Read, Write and Delete.");
                if (CriteriaWalker.HasCollections(o.Criteria))
                    throw new InvalidOperationException($"Role '{role.Name}': object criteria on '{tp.EntityId}' cannot use collection criteria " +
                        "(any/all/count): writes re-check object criteria on the stored row, where collections are not loaded.");
                if (RelationCriteria.Contains(o.Criteria))
                    throw new InvalidOperationException($"Role '{role.Name}': object criteria on '{tp.EntityId}' cannot use relation criteria " +
                        "({\"relation\":..}): they are client criteria, evaluated per hop with the caller's own read permissions.");
                try
                {
                    CriteriaWalker.Validate(resolver, entity, o.Criteria, null, probe);
                }
                catch (KeelQueryException ex)
                {
                    throw new InvalidOperationException($"Role '{role.Name}': invalid object criteria on '{tp.EntityId}': {ex.Message}", ex);
                }
            }
            foreach (var m in tp.MemberRules)
            {
                if (m.Operations == Operations.None || (m.Operations & ~(Operations.Read | Operations.Write)) != 0)
                    throw new InvalidOperationException($"Role '{role.Name}': member permissions on '{tp.EntityId}' support only Read and Write.");
                foreach (var name in m.Members)
                {
                    if (entity.FindMember(name) is not null) continue;
                    // A time series is a read-only member for permissions (Write on a series is accepted and means nothing).
                    if (entity.FindSeries(name) is null)
                        throw new InvalidOperationException($"Role '{role.Name}' references unknown member '{tp.EntityId}.{name}'.");
                }
            }
        }
    }
}

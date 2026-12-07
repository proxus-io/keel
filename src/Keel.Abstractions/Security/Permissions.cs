using Keel.Criteria;

namespace Keel.Security;

[Flags]
public enum Operations : byte
{
    None = 0,
    Read = 1,
    Write = 2,
    Create = 4,
    Delete = 8,
    Navigate = 16,
    ReadWrite = Read | Write,
    CRUD = Read | Write | Create | Delete,
    All = Read | Write | Create | Delete | Navigate,
}

/// <summary>XAF-compatible role policy: what is allowed when no explicit permission matches.</summary>
public enum PermissionPolicy : byte
{
    DenyAllByDefault,
    ReadOnlyAllByDefault,
    AllowAllByDefault,
}

/// <summary>
/// Object-level permission: grants (or denies) <see cref="Operations"/> on objects matching <see cref="Criteria"/>.
/// Valid operations: Read, Write, Delete. Criteria may use variables (currentUserId, ...).
/// </summary>
public sealed record ObjectPermission(CriteriaNode Criteria, Operations Operations, bool Deny = false);

/// <summary>Member-level permission for listed member names. Valid operations: Read, Write.</summary>
public sealed record MemberPermission(IReadOnlyList<string> Members, Operations Operations, bool Deny = false);

/// <summary>Permissions of one role on one entity type.</summary>
public sealed class TypePermission
{
    public required string EntityId { get; init; }
    public Operations Allow { get; init; }
    public Operations Deny { get; init; }
    public IReadOnlyList<ObjectPermission> Objects { get; init; } = [];
    public IReadOnlyList<MemberPermission> MemberRules { get; init; } = [];
}

/// <summary>
/// A role. Semantics (enforced by Keel.Runtime SecurityEngine, XAF-like):
/// <list type="bullet">
/// <item>Administrative roles allow everything.</item>
/// <item>Across roles and rules, an explicit <b>deny wins</b> over any allow.</item>
/// <item>Type-level allow grants the operation for all objects (minus object denies).</item>
/// <item>Without a type-level allow, object permissions grant the operation for matching objects only (OR across rules/roles).</item>
/// <item>Member rules restrict/extend Read/Write per member; unreadable members are never returned, filtered, sorted, grouped or aggregated on.</item>
/// <item>Otherwise the policy applies (ReadOnlyAllByDefault ⇒ Read|Navigate).</item>
/// </list>
/// </summary>
public sealed class RoleDefinition
{
    public required string Name { get; init; }
    public PermissionPolicy Policy { get; init; } = PermissionPolicy.DenyAllByDefault;
    public bool IsAdministrative { get; init; }
    /// <summary>May a tenant's user administrator assign this role to users in the database (<see cref="RoleBuilder.Assignable"/>)?</summary>
    public bool IsAssignable { get; init; }
    public IReadOnlyList<TypePermission> Types { get; init; } = [];
    /// <summary>Action ids explicitly allowed (even without the action's required operation on the type).</summary>
    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    /// <summary>Action ids denied; a deny in any role of the caller wins.</summary>
    public IReadOnlyList<string> DeniedActions { get; init; } = [];

    public static RoleBuilder Create(string name, PermissionPolicy policy = PermissionPolicy.DenyAllByDefault) => new(name, policy);
}

/// <summary>Fluent role builder. Use generated constants: <c>Product.EntityId</c>, <c>Product.Fields.Cost</c>.</summary>
public sealed class RoleBuilder(string name, PermissionPolicy policy)
{
    private readonly Dictionary<string, (Operations Allow, Operations Deny, List<ObjectPermission> Objects, List<MemberPermission> Members)> _types = new(StringComparer.Ordinal);
    private bool _admin, _assignable;
    private readonly List<string> _allowedActions = [], _deniedActions = [];

    private (Operations Allow, Operations Deny, List<ObjectPermission> Objects, List<MemberPermission> Members) Get(string entityId) =>
        _types.TryGetValue(entityId, out var t) ? t : (_types[entityId] = (Operations.None, Operations.None, [], []));

    public RoleBuilder Administrative() { _admin = true; return this; }

    /// <summary>
    /// Lets user administrators (<see cref="AllowUserAdmin"/> or administrative roles) assign this role to users in the database
    /// (<c>Keel:Users:RoleSource</c> = database or union). Administrative roles stay assignable by administrative callers only.
    /// </summary>
    public RoleBuilder Assignable() { _assignable = true; return this; }

    public RoleBuilder Allow(string entityId, Operations operations)
    {
        var t = Get(entityId); _types[entityId] = t with { Allow = t.Allow | operations }; return this;
    }

    public RoleBuilder Deny(string entityId, Operations operations)
    {
        var t = Get(entityId); _types[entityId] = t with { Deny = t.Deny | operations }; return this;
    }

    public RoleBuilder AllowObjects(string entityId, CriteriaNode criteria, Operations operations)
    {
        Get(entityId).Objects.Add(new(criteria, operations)); return this;
    }

    public RoleBuilder DenyObjects(string entityId, CriteriaNode criteria, Operations operations)
    {
        Get(entityId).Objects.Add(new(criteria, operations, Deny: true)); return this;
    }

    public RoleBuilder AllowMembers(string entityId, Operations operations, params string[] members)
    {
        Get(entityId).Members.Add(new(members, operations)); return this;
    }

    public RoleBuilder DenyMembers(string entityId, Operations operations, params string[] members)
    {
        Get(entityId).Members.Add(new(members, operations, Deny: true)); return this;
    }

    /// <summary>
    /// Grants <paramref name="operations"/> on the parts of an aggregated (or any one-to-many) collection, e.g.
    /// <c>.Allow(PurchaseOrder.EntityId, CRUD | Navigate).AllowAggregated(PurchaseOrder.Collections.Lines, CRUD)</c>. Element permissions
    /// are never inherited implicitly from the owner: this helper only spells the grant out (Navigate is dropped: parts are edited inside
    /// the owner).
    /// </summary>
    public RoleBuilder AllowAggregated(Metadata.CollectionHandle collection, Operations operations)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return Allow(collection.ElementEntityId, operations & ~Operations.Navigate);
    }

    /// <summary>
    /// Object-level variant of <see cref="AllowAggregated(Metadata.CollectionHandle, Operations)"/>: the elements whose owner satisfies
    /// <paramref name="ownerCriteria"/> (a criteria of the owner, e.g. <c>Crit.IsCurrentUser(PurchaseOrder.Fields.OwnerId)</c>), rewritten to
    /// the element through its inverse reference (<c>Order.OwnerId</c>). Owner criteria must use the owner's own members (one hop).
    /// </summary>
    public RoleBuilder AllowAggregatedObjects(Metadata.CollectionHandle collection, CriteriaNode ownerCriteria, Operations operations)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (collection.InverseMember is not { } inverse)
            throw new ArgumentException($"'{collection.Id}' is a many-to-many collection; grant the target entity directly.", nameof(collection));
        var prefix = (inverse.Length > 2 && inverse.EndsWith("Id", StringComparison.Ordinal) ? inverse[..^2] : inverse) + ".";
        return AllowObjects(collection.ElementEntityId, Prefix(ownerCriteria, prefix), operations & (Operations.Read | Operations.Write | Operations.Delete));
    }

    private static CriteriaNode Prefix(CriteriaNode node, string prefix)
    {
        string P(string field) => field.Contains('.', StringComparison.Ordinal)
            ? throw new ArgumentException($"Owner criteria field '{field}' is already a reference path; only the owner's own members can be rewritten.")
            : prefix + field;
        return node switch
        {
            GroupNode g => new GroupNode(g.Operator, [.. g.Operands.Select(o => Prefix(o, prefix))]),
            NotNode n => new NotNode(Prefix(n.Operand, prefix)),
            ConstantNode c => c,
            CompareNode c => c with { Field = P(c.Field) },
            InNode i => i with { Field = P(i.Field) },
            BetweenNode b => b with { Field = P(b.Field) },
            NullCheckNode n => n with { Field = P(n.Field) },
            PeriodNode p => p with { Field = P(p.Field) },
            _ => throw new ArgumentException("Collection criteria cannot be rewritten onto an element.", nameof(node)),
        };
    }

    /// <summary>Allows an action (id <c>{Module}.{Entity}.{Method}</c>) even without its required operation on the type. The
    /// targets are still loaded with the caller's object permissions, and every change is still permission-checked on commit.</summary>
    public RoleBuilder AllowAction(string actionId)
    {
        _allowedActions.Add(actionId); return this;
    }

    /// <summary>Denies an action; a deny in any of the caller's roles wins over every allow.</summary>
    public RoleBuilder DenyAction(string actionId)
    {
        _deniedActions.Add(actionId); return this;
    }

    /// <summary>Suffix of the history capability (<c>{EntityId}.$history</c> in the action lists; <c>$</c> cannot occur in action ids).</summary>
    public const string HistoryCapability = "$history";
    /// <summary>Suffix of the export capability (<c>{EntityId}.$export</c>).</summary>
    public const string ExportCapability = "$export";

    /// <summary>Allows the change history of <paramref name="entityId"/> (needed when <c>Keel:Audit:HistoryForReaders</c> is false).</summary>
    public RoleBuilder AllowHistory(string entityId) => AllowAction(entityId + "." + HistoryCapability);

    /// <summary>Denies the change history of <paramref name="entityId"/>; a deny in any role wins (also over administrative roles).</summary>
    public RoleBuilder DenyHistory(string entityId) => DenyAction(entityId + "." + HistoryCapability);

    /// <summary>Denies CSV/XLSX export of <paramref name="entityId"/>; a deny in any role wins (also over administrative roles).</summary>
    public RoleBuilder DenyExport(string entityId) => DenyAction(entityId + "." + ExportCapability);

    /// <summary>Capability suffix: set the state member(s) of an entity's state machines directly (<c>{EntityId}.$setState</c>).</summary>
    public const string SetStateCapability = "$setState";

    /// <summary>Lets the role set the state member(s) of <paramref name="entityId"/> directly (PATCH / POST / action code), bypassing
    /// transitions. Member and object permissions still apply.</summary>
    public RoleBuilder AllowSetState(string entityId) => AllowAction(entityId + "." + SetStateCapability);

    /// <summary>Forbids setting the state member(s) directly, also for administrative roles and <c>DirectEdit(Administrators)</c>.</summary>
    public RoleBuilder DenySetState(string entityId) => DenyAction(entityId + "." + SetStateCapability);

    /// <summary>The framework capability to change the tenant's branding (<c>/api/branding</c>); <c>$</c> cannot occur in action ids.</summary>
    public const string BrandingCapability = "Keel.$branding";

    /// <summary>Lets the role change the tenant's branding (app name, colors, logos) without being administrative.</summary>
    public RoleBuilder AllowBranding() => AllowAction(BrandingCapability);

    /// <summary>Forbids changing the branding; a deny in any role wins (also over administrative roles).</summary>
    public RoleBuilder DenyBranding() => DenyAction(BrandingCapability);

    /// <summary>The framework capability to change the organization's default settings and locks (<c>PUT /api/settings/tenant</c>).</summary>
    public const string SettingsCapability = "Keel.$settings";

    /// <summary>Lets the role change the tenant's default settings (and lock them) without being administrative.</summary>
    public RoleBuilder AllowSettings() => AllowAction(SettingsCapability);

    /// <summary>Forbids changing the tenant's default settings; a deny in any role wins (also over administrative roles).</summary>
    public RoleBuilder DenySettings() => DenyAction(SettingsCapability);

    /// <summary>The framework capability to create scheduled reports and subscriptions (<c>/api/schedules</c>).</summary>
    public const string SchedulesCapability = "Keel.$schedules";

    /// <summary>Lets the role create schedules when <c>Keel:Schedules:RequireCapability</c> is on (otherwise every user may).</summary>
    public RoleBuilder AllowSchedules() => AllowAction(SchedulesCapability);

    /// <summary>Forbids creating and running schedules; a deny in any role wins (also over administrative roles). Existing schedules of
    /// the user pause at their next run.</summary>
    public RoleBuilder DenySchedules() => DenyAction(SchedulesCapability);

    /// <summary>The framework capability to build runtime dashboards (<c>/api/dashboards</c>).</summary>
    public const string DashboardsCapability = "Keel.$dashboards";

    /// <summary>The framework capability to share runtime dashboards with roles or the whole tenant (<c>Keel.$dashboards.share</c>).</summary>
    public const string DashboardsShareCapability = "Keel.$dashboards.share";

    /// <summary>Lets the role create dashboards when <c>Keel:Dashboards:RequireCapability</c> is on (otherwise every user may build personal ones).</summary>
    public RoleBuilder AllowDashboards() => AllowAction(DashboardsCapability);

    /// <summary>Forbids creating, editing and sharing runtime dashboards; a deny in any role wins (also over administrative roles). Shared
    /// dashboards stay visible to the role.</summary>
    public RoleBuilder DenyDashboards() => DenyAction(DashboardsCapability);

    /// <summary>Lets the role share its dashboards with roles or the whole tenant (organization-settings editors may anyway).</summary>
    public RoleBuilder AllowShareDashboards() => AllowAction(DashboardsShareCapability);

    /// <summary>Suffix of the import capability (<c>{EntityId}.$import</c>).</summary>
    public const string ImportCapability = "$import";

    /// <summary>Denies CSV/XLSX import into <paramref name="entityId"/>; a deny in any role wins (also over administrative roles).</summary>
    public RoleBuilder DenyImport(string entityId) => DenyAction(entityId + "." + ImportCapability);

    /// <summary>Suffix of the bulk edit capability (<c>{EntityId}.$bulk</c>).</summary>
    public const string BulkEditCapability = "$bulk";

    /// <summary>Denies bulk edit and bulk delete of <paramref name="entityId"/> (list selection → one request); single-object PATCH /
    /// DELETE stay allowed. A deny in any role wins (also over administrative roles).</summary>
    public RoleBuilder DenyBulkEdit(string entityId) => DenyAction(entityId + "." + BulkEditCapability);

    /// <summary>Suffix of the attachments capability (<c>{EntityId}.$attachments</c>).</summary>
    public const string AttachmentsCapability = "$attachments";

    /// <summary>Hides the attachments of <paramref name="entityId"/> (no list, download, upload or delete) while the objects stay readable;
    /// a deny in any role wins (also over administrative roles).</summary>
    public RoleBuilder DenyAttachments(string entityId) => DenyAction(entityId + "." + AttachmentsCapability);

    /// <summary>The framework capability to administer the tenant's users (<c>/api/users</c>: list, roles, deactivate).</summary>
    public const string UsersCapability = "Keel.$users";

    /// <summary>Lets the role administer the tenant's users without being administrative. It may then assign only assignable roles it
    /// holds itself, never administrative roles, and cannot change administrators.</summary>
    public RoleBuilder AllowUserAdmin() => AllowAction(UsersCapability);

    /// <summary>Forbids user administration; a deny in any role wins (also over administrative roles).</summary>
    public RoleBuilder DenyUserAdmin() => DenyAction(UsersCapability);

    /// <summary>The framework capability to acknowledge, shelve and comment the alarms the role can see (<c>/api/alarms</c>).</summary>
    public const string AlarmsCapability = "Keel.$alarms";

    /// <summary>Suffix of an alarm rule's visibility (<c>{RuleId}.$alarm</c>, see <see cref="DenyAlarm"/>).</summary>
    public const string AlarmRuleCapability = "$alarm";

    /// <summary>Lets the role acknowledge, shelve and comment every alarm it can see (rules may also name roles that may).</summary>
    public RoleBuilder AllowAlarms() => AllowAction(AlarmsCapability);

    /// <summary>Forbids acknowledging, shelving and commenting alarms; a deny in any role wins (also over administrative roles and rule roles).</summary>
    public RoleBuilder DenyAlarms() => DenyAction(AlarmsCapability);

    /// <summary>Hides the alarms of rule <paramref name="ruleId"/> (<c>{EntityId}.{Name}</c>); a deny in any role wins (also over
    /// administrative roles).</summary>
    public RoleBuilder DenyAlarm(string ruleId) => DenyAction(ruleId + "." + AlarmRuleCapability);

    public RoleDefinition Build() => new()
    {
        Name = name,
        Policy = policy,
        IsAdministrative = _admin,
        IsAssignable = _assignable,
        AllowedActions = [.. _allowedActions],
        DeniedActions = [.. _deniedActions],
        Types = [.. _types.Select(kv => new TypePermission
        {
            EntityId = kv.Key,
            Allow = kv.Value.Allow,
            Deny = kv.Value.Deny,
            Objects = [.. kv.Value.Objects],
            MemberRules = [.. kv.Value.Members],
        })],
    };

    public static implicit operator RoleDefinition(RoleBuilder b) => b.Build();
}

/// <summary>The authenticated caller. Produced by the host from the JWT (tenant claim + roles).</summary>
public sealed record CurrentUser(Guid UserId, Guid TenantId, string UserName, IReadOnlyList<string> Roles);

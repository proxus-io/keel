using System.Collections.Frozen;
using Keel.Metadata;

namespace Keel.Runtime.Security;

/// <summary>Permissions of one (sorted, de-duplicated, known) role set on every entity of the model.</summary>
public sealed class EffectivePermissions
{
    private readonly FrozenDictionary<string, EntityPermissions> _byEntity;

    private readonly FrozenSet<string> _allowedActions;
    private readonly FrozenSet<string> _deniedActions;

    internal EffectivePermissions(IReadOnlyList<string> roles, bool isAdministrative,
        Func<EffectivePermissions, IEnumerable<EntityPermissions>> build,
        IEnumerable<string>? allowedActions = null, IEnumerable<string>? deniedActions = null, Audit.AuditPolicy? audit = null)
    {
        Audit = audit ?? Runtime.Audit.AuditPolicy.Default;
        Roles = roles;
        IsAdministrative = isAdministrative;
        _byEntity = build(this).ToFrozenDictionary(p => p.Entity.Id, StringComparer.Ordinal);
        _allowedActions = (allowedActions ?? []).ToFrozenSet(StringComparer.Ordinal);
        _deniedActions = (deniedActions ?? []).ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// May the caller run (and see) <paramref name="action"/>? A <c>DenyAction</c> in any role wins (also over administrative roles);
    /// otherwise administrative roles, an explicit <c>AllowAction</c>, or the action's <see cref="ActionDescriptor.RequiredOperation"/>
    /// on the entity type (Read ⇒ some objects readable, Write ⇒ some objects writable) allow it. Allowing an action never grants data
    /// access: its targets are still loaded with the caller's read (and, for Write actions, write) predicates.
    /// </summary>
    /// <remarks>
    /// Actions expanded from <c>InterfaceActions&lt;T&gt;</c> also honor their group id (<see cref="ActionDescriptor.Group"/>,
    /// <c>{Module}.*.{Method}</c>): a deny of the id or the group wins, an allow of either allows. App actions
    /// (<see cref="ActionDescriptor.IsApp"/>) have no entity and are <b>denied by default</b>: only administrative roles and an explicit
    /// <c>AllowAction</c> allow them.
    /// </remarks>
    public bool CanExecute(ActionDescriptor action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_deniedActions.Contains(action.Id) || (action.Group is { } group && _deniedActions.Contains(group))) return false;
        if (IsAdministrative || _allowedActions.Contains(action.Id) || (action.Group is { } g && _allowedActions.Contains(g))) return true;
        if (action.IsApp) return false;
        var p = For(action.EntityId);
        return action.RequiredOperation == Keel.Security.Operations.Read ? p.CanRead : p.CanWrite;
    }

    /// <summary>
    /// May the caller see the elements of <paramref name="collection"/> of a (readable) owner? The element entity must be readable and,
    /// for a one-to-many collection, its inverse reference member too: listing, counting or filtering the elements by owner would
    /// otherwise reveal that unreadable foreign key. Many-to-many collections need only a readable element entity.
    /// </summary>
    public bool CanReadCollection(CollectionDescriptor collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        var element = For(collection.ElementEntityId);
        if (!element.CanRead) return false;
        if (collection.InverseMember is not { } inverse) return true;
        return element.Entity.FindMember(inverse) is { } m && element.CanReadMember(m.Index);
    }

    /// <summary>The audit policy the permissions were built with (which entities have a history).</summary>
    public Audit.AuditPolicy Audit { get; }

    public const string HistoryCapability = Keel.Security.RoleBuilder.HistoryCapability;
    public const string ExportCapability = Keel.Security.RoleBuilder.ExportCapability;
    /// <summary>Set a state machine's state member directly (<c>{EntityId}.$setState</c>, see <see cref="Keel.Security.RoleBuilder.AllowSetState"/>).</summary>
    public const string SetStateCapability = Keel.Security.RoleBuilder.SetStateCapability;

    /// <summary>
    /// May the caller read the change history of <paramref name="entity"/>? Only audited entities have one. A <c>DenyHistory</c> in any role
    /// wins (also over administrative roles); otherwise the caller must be able to read the type and be administrative, explicitly
    /// allowed (<c>AllowHistory</c>), or <see cref="Audit.AuditPolicy.HistoryForReaders"/> applies. Object-level readability and member
    /// trimming are applied per request on top of this.
    /// </summary>
    public bool CanReadHistory(EntityDescriptor entity) =>
        Audit.IsAudited(entity) && Capability(entity, HistoryCapability, Audit.HistoryForReaders);

    /// <summary>
    /// May the caller see the entries of the aggregated part entity <paramref name="part"/> inside its owner's history (the owner's
    /// <see cref="CanReadHistory"/> is checked separately; parts are audited through their owner)? The part type must be readable and its
    /// history not denied (<c>DenyHistory(part)</c> wins, also over administrative roles). Part objects are checked per id on top.
    /// </summary>
    public bool CanReadPartHistory(EntityDescriptor part) =>
        !_deniedActions.Contains(part.Id + "." + HistoryCapability) && For(part).CanRead;

    /// <summary>May the caller export (CSV/XLSX) <paramref name="entity"/>? Readers may, unless a role denies it (<c>DenyExport</c> wins).
    /// Telemetry export is not supported.</summary>
    public bool CanExport(EntityDescriptor entity) => entity.Kind == EntityKind.Entity && Capability(entity, ExportCapability, true);

    /// <summary>Change the tenant's branding (<c>Keel.$branding</c>, see <see cref="Keel.Security.RoleBuilder.AllowBranding"/>).</summary>
    public const string BrandingCapability = Keel.Security.RoleBuilder.BrandingCapability;

    /// <summary>
    /// May the caller change the tenant's branding? A <c>DenyBranding</c> in any role wins (also over administrative roles); otherwise
    /// administrative roles and roles with <c>AllowBranding</c> may. Everyone of the tenant may read it.
    /// </summary>
    public bool CanEditBranding => !_deniedActions.Contains(BrandingCapability) && (IsAdministrative || _allowedActions.Contains(BrandingCapability));

    /// <summary>Change the organization's default settings (<c>Keel.$settings</c>, see <see cref="Keel.Security.RoleBuilder.AllowSettings"/>).</summary>
    public const string SettingsCapability = Keel.Security.RoleBuilder.SettingsCapability;

    /// <summary>
    /// May the caller change the tenant's default settings and locks? A <c>DenySettings</c> in any role wins (also over administrative
    /// roles); otherwise administrative roles and roles with <c>AllowSettings</c> may. Every user may change their own preferences.
    /// </summary>
    public bool CanEditTenantSettings => !_deniedActions.Contains(SettingsCapability) && (IsAdministrative || _allowedActions.Contains(SettingsCapability));

    /// <summary>Create and run schedules (<c>Keel.$schedules</c>, see <see cref="Keel.Security.RoleBuilder.AllowSchedules"/>).</summary>
    public const string SchedulesCapability = Keel.Security.RoleBuilder.SchedulesCapability;

    /// <summary>
    /// May the caller own schedules? A <c>DenySchedules</c> in any role wins (also over administrative roles); otherwise everyone, or with
    /// <paramref name="requireAllow"/> only administrative roles and roles with <c>AllowSchedules</c>.
    /// </summary>
    public bool CanSchedule(bool requireAllow) =>
        !_deniedActions.Contains(SchedulesCapability) && (!requireAllow || IsAdministrative || _allowedActions.Contains(SchedulesCapability));

    /// <summary>Build runtime dashboards (<c>Keel.$dashboards</c>, see <see cref="Keel.Security.RoleBuilder.AllowDashboards"/>).</summary>
    public const string DashboardsCapability = Keel.Security.RoleBuilder.DashboardsCapability;

    /// <summary>Share runtime dashboards (<c>Keel.$dashboards.share</c>, see <see cref="Keel.Security.RoleBuilder.AllowShareDashboards"/>).</summary>
    public const string DashboardsShareCapability = Keel.Security.RoleBuilder.DashboardsShareCapability;

    /// <summary>
    /// May the caller create and edit runtime dashboards? A <c>DenyDashboards</c> in any role wins (also over administrative roles); otherwise
    /// everyone, or with <paramref name="requireAllow"/> only administrative roles and roles with <c>AllowDashboards</c>.
    /// </summary>
    public bool CanBuildDashboards(bool requireAllow) =>
        !_deniedActions.Contains(DashboardsCapability) && (!requireAllow || IsAdministrative || _allowedActions.Contains(DashboardsCapability));

    /// <summary>May the caller share dashboards beyond personal (roles, tenant)? Organization-settings editors and <c>AllowShareDashboards</c>
    /// roles may, unless a role denies dashboards.</summary>
    public bool CanShareDashboards =>
        !_deniedActions.Contains(DashboardsCapability) && (CanEditTenantSettings || _allowedActions.Contains(DashboardsShareCapability));

    /// <summary>Administer the tenant's users (<c>Keel.$users</c>, see <see cref="Keel.Security.RoleBuilder.AllowUserAdmin"/>).</summary>
    public const string UsersCapability = Keel.Security.RoleBuilder.UsersCapability;

    /// <summary>
    /// May the caller administer the tenant's users (list with emails, assign roles, deactivate)? A <c>DenyUserAdmin</c> in any role wins
    /// (also over administrative roles); otherwise administrative roles and roles with <c>AllowUserAdmin</c> may. What a user administrator
    /// may assign is limited further by <c>UserRoleRules</c>.
    /// </summary>
    public bool CanAdminUsers => !_deniedActions.Contains(UsersCapability) && (IsAdministrative || _allowedActions.Contains(UsersCapability));

    /// <summary>Acknowledge, shelve and comment alarms (<c>Keel.$alarms</c>, see <see cref="Keel.Security.RoleBuilder.AllowAlarms"/>).</summary>
    public const string AlarmsCapability = Keel.Security.RoleBuilder.AlarmsCapability;

    /// <summary>Is the alarm rule hidden from the caller (<c>DenyAlarm(ruleId)</c> in any role; wins also over administrative roles)?</summary>
    public bool IsAlarmRuleDenied(AlarmRuleDescriptor rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return _deniedActions.Contains(rule.Id + "." + Keel.Security.RoleBuilder.AlarmRuleCapability);
    }

    /// <summary>
    /// May the caller acknowledge, shelve and comment the (visible) alarms of <paramref name="rule"/>? A <c>DenyAlarms</c> in any role
    /// wins (also over administrative roles and rule roles); otherwise administrative roles, <c>AllowAlarms</c> and the rule's
    /// <see cref="AlarmRuleDescriptor.Roles"/> may.
    /// </summary>
    public bool CanHandleAlarms(AlarmRuleDescriptor rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (_deniedActions.Contains(AlarmsCapability)) return false;
        return IsAdministrative || _allowedActions.Contains(AlarmsCapability) || rule.Roles.Any(r => Roles.Contains(r, StringComparer.Ordinal));
    }

    /// <summary>Import capability (<c>{EntityId}.$import</c>, see <see cref="Keel.Security.RoleBuilder.DenyImport"/>).</summary>
    public const string ImportCapability = Keel.Security.RoleBuilder.ImportCapability;

    /// <summary>
    /// The permission part of import: a stored entity the caller can read, create or write, and no <c>DenyImport</c> in any role. The
    /// model checks (importable, not an aggregated part, at least one eligible member) are in <c>ImportRules.CanImport</c>.
    /// </summary>
    public bool CanImportCapability(EntityDescriptor entity) => entity.Kind == EntityKind.Entity
        && Capability(entity, ImportCapability, true) && (For(entity).CanCreate || For(entity).CanWrite);

    /// <summary>Bulk edit capability (<c>{EntityId}.$bulk</c>, see <see cref="Keel.Security.RoleBuilder.DenyBulkEdit"/>).</summary>
    public const string BulkEditCapability = Keel.Security.RoleBuilder.BulkEditCapability;

    /// <summary>
    /// The permission part of bulk edit / delete: a stored entity the caller can read and write or delete, and no <c>DenyBulkEdit</c>
    /// in any role. The model checks (not an aggregated part, eligible members) are in <c>BulkRules</c>.
    /// </summary>
    public bool CanBulkEditCapability(EntityDescriptor entity) => entity.Kind == EntityKind.Entity
        && Capability(entity, BulkEditCapability, true) && (For(entity).CanWrite || For(entity).CanDelete);

    /// <summary>Attachments capability (<c>{EntityId}.$attachments</c>, see <see cref="Keel.Security.RoleBuilder.DenyAttachments"/>).</summary>
    public const string AttachmentsCapability = Keel.Security.RoleBuilder.AttachmentsCapability;

    /// <summary>
    /// May the caller see the attachments of <paramref name="entity"/> objects it can read? Only entities with <c>[Attachments]</c> have
    /// them; readers may unless a role denies it (<c>DenyAttachments</c> wins, also over administrative roles). Adding and removing also
    /// needs write permission on the object.
    /// </summary>
    public bool CanReadAttachments(EntityDescriptor entity) =>
        entity is { Kind: EntityKind.Entity, Attachments: not null } && Capability(entity, AttachmentsCapability, true);

    private bool Capability(EntityDescriptor entity, string capability, bool defaultForReaders)
    {
        var id = entity.Id + "." + capability;
        if (_deniedActions.Contains(id) || !For(entity).CanRead) return false;
        return IsAdministrative || _allowedActions.Contains(id) || defaultForReaders;
    }

    /// <summary>The known roles this set was built from, sorted ordinally.</summary>
    public IReadOnlyList<string> Roles { get; }
    public bool IsAdministrative { get; }

    public EntityPermissions For(EntityDescriptor entity) => For(entity.Id);

    public EntityPermissions For(string entityId) =>
        _byEntity.TryGetValue(entityId, out var p) ? p : throw new KeyNotFoundException($"Unknown entity '{entityId}'.");
}

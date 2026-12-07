using Keel.Criteria;
using Keel.Metadata;
using Keel.Security;

namespace Keel.Runtime.Security;

/// <summary>The operation a permission explanation is about.</summary>
public enum ExplainOperation : byte { Read, Write, Create, Delete, Navigate, Execute, History, Export }

/// <summary>An object rule of a role on the explained entity, with its index among that role's object rules of the entity.</summary>
public sealed record ObjectRuleRef(int Index, ObjectPermission Rule);

/// <summary>What one known role says about the explained entity (and action / capability for Execute, History and Export).</summary>
/// <param name="ActionAllowed">True when the role allows the action / capability explicitly; null when it does not mention it.</param>
public sealed record RoleContribution(string Role, bool Administrative, PermissionPolicy Policy, Operations PolicyGrants,
    Operations TypeAllow, Operations TypeDeny, IReadOnlyList<ObjectRuleRef> ObjectRules, IReadOnlyList<MemberPermission> MemberRules,
    bool? ActionAllowed, bool ActionDenied);

/// <summary>The decision: <see cref="Result"/> is <c>allowed</c>, <c>conditional</c> (some objects) or <c>denied</c>; <see cref="Code"/>
/// names the rule that decided it and <see cref="Roles"/> the roles behind that rule.</summary>
public sealed record ExplainDecision(string Result, string Code, IReadOnlyList<string> Roles, string Detail);

/// <summary>Member-level answer: readable / writable (as the meta's <c>canRead</c> / <c>canWrite</c>) and why not.</summary>
public sealed record MemberExplanation(string Name, bool Readable, bool Writable, IReadOnlyList<string> Reasons);

/// <summary>The full explanation of one (role set, entity, operation[, member][, action]) question.</summary>
public sealed record PermissionExplanation(IReadOnlyList<string> KnownRoles, IReadOnlyList<string> UnknownRoles, bool Administrative,
    IReadOnlyList<RoleContribution> Contributions, CriteriaNode? Predicate, ExplainDecision Decision, MemberExplanation? Member);

/// <summary>
/// Explains a permission decision of the <see cref="SecurityEngine"/>: which role and rule granted or denied an operation (deny wins).
/// The result is always taken from <see cref="SecurityEngine.For(IEnumerable{string})"/> — the object that enforces the API — and the
/// role contributions only explain it, so the explanation cannot drift from enforcement. Pure: no database, no request values.
/// <para>Codes: <c>administrative</c>, <c>typeDeny</c>, <c>typeAllow</c>, <c>typeAllowExceptObjects</c>, <c>objectRules</c>,
/// <c>memberOnly</c>, <c>noGrant</c>, <c>appendOnly</c> (telemetry Write / Delete); Execute: <c>actionDenied</c>, <c>actionAllowed</c>, <c>actionByOperation</c>; History / Export:
/// <c>notAudited</c>, <c>notSupported</c>, <c>capabilityDenied</c>, <c>capabilityAllowed</c>, <c>historyForReaders</c>,
/// <c>historyNotGranted</c>, <c>exportForReaders</c>. Member reasons: <c>typeNotReadable</c>, <c>typeNotWritable</c>,
/// <c>memberDeny:{role}</c>, <c>memberWriteDeny:{role}</c>, <c>notInMemberAllowList</c>, <c>notInMemberWriteAllowList</c>,
/// <c>calculatedMember</c>, <c>dependsOnUnreadable:{member}</c>, <c>keyNeverWritable</c>, <c>appendOnly</c> (telemetry), <c>autoNumberMember</c>, <c>readOnlyMember</c>, <c>stateMachineMember</c>.</para>
/// </summary>
public static class PermissionExplainer
{
    public const string Allowed = "allowed", Conditional = "conditional", Denied = "denied";

    public static PermissionExplanation Explain(SecurityEngine engine, IReadOnlyList<string> roles, EntityDescriptor entity,
        ExplainOperation op, string? member = null, ActionDescriptor? action = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(entity);
        if (op == ExplainOperation.Execute && action is null) throw new ArgumentException("Execute needs an action.", nameof(action));
        if (action is not null && !string.Equals(action.EntityId, entity.Id, StringComparison.Ordinal))
            throw new ArgumentException($"Action '{action.Id}' is not an action of '{entity.Id}'.", nameof(action));

        var distinct = roles.Distinct(StringComparer.Ordinal).ToList();
        var known = distinct.Where(r => engine.FindRole(r) is not null).Order(StringComparer.Ordinal).ToList();
        var unknown = distinct.Where(r => engine.FindRole(r) is null).Order(StringComparer.Ordinal).ToList();
        var effective = engine.For(known);
        var p = effective.For(entity);
        var capability = op switch
        {
            ExplainOperation.Execute => action!.Id,
            ExplainOperation.History => entity.Id + "." + EffectivePermissions.HistoryCapability,
            ExplainOperation.Export => entity.Id + "." + EffectivePermissions.ExportCapability,
            _ => null,
        };
        var group = op == ExplainOperation.Execute ? action!.Group : null;
        var contributions = known.Select(r => Contribution(engine.FindRole(r)!, entity, capability, group)).ToList();
        CriteriaNode? predicate = op switch
        {
            ExplainOperation.Read => p.ReadPredicate,
            ExplainOperation.Write => p.WritePredicate,
            ExplainOperation.Delete => p.DeletePredicate,
            _ => null,
        };
        var decision = op switch
        {
            ExplainOperation.Write or ExplainOperation.Delete when entity.Kind != EntityKind.Entity =>
                new ExplainDecision(Denied, "appendOnly", [], "Telemetry is append-only: rows are never updated or deleted."),
            ExplainOperation.Read or ExplainOperation.Write or ExplainOperation.Delete => Predicate(contributions, Flag(op), predicate!),
            ExplainOperation.Create => TypeOnly(contributions, Operations.Create, p.CanCreate),
            ExplainOperation.Navigate => TypeOnly(contributions, Operations.Navigate, p.CanNavigate),
            ExplainOperation.Execute => Execute(contributions, effective, p, action!),
            ExplainOperation.History => History(contributions, effective, p, entity),
            _ => Export(contributions, effective, p, entity),
        };
        var memberExplanation = member is null ? null : Member(contributions, p, entity, member);
        return new PermissionExplanation(known, unknown, effective.IsAdministrative, contributions, predicate, decision, memberExplanation);
    }

    private static Operations Flag(ExplainOperation op) => op switch
    {
        ExplainOperation.Read => Operations.Read,
        ExplainOperation.Write => Operations.Write,
        ExplainOperation.Create => Operations.Create,
        ExplainOperation.Delete => Operations.Delete,
        _ => Operations.Navigate,
    };

    internal static Operations PolicyGrants(PermissionPolicy policy) => policy switch
    {
        PermissionPolicy.AllowAllByDefault => Operations.All,
        PermissionPolicy.ReadOnlyAllByDefault => Operations.Read | Operations.Navigate,
        _ => Operations.None,
    };

    /// <param name="group">The group id of an expanded interface action (<c>{Module}.*.{Method}</c>): allows and denies of it count too.</param>
    internal static RoleContribution Contribution(RoleDefinition role, EntityDescriptor entity, string? capability, string? group = null)
    {
        Operations allow = Operations.None, deny = Operations.None;
        var objects = new List<ObjectRuleRef>();
        var members = new List<MemberPermission>();
        foreach (var tp in role.Types)
        {
            if (!string.Equals(tp.EntityId, entity.Id, StringComparison.Ordinal)) continue;
            allow |= tp.Allow;
            deny |= tp.Deny;
            foreach (var o in tp.Objects) objects.Add(new ObjectRuleRef(objects.Count, o));
            members.AddRange(tp.MemberRules);
        }
        bool Lists(IReadOnlyList<string> ids) => (capability is not null && ids.Contains(capability, StringComparer.Ordinal))
            || (group is not null && ids.Contains(group, StringComparer.Ordinal));
        bool? allowed = Lists(role.AllowedActions) ? true : null;
        var denied = Lists(role.DeniedActions);
        return new RoleContribution(role.Name, role.IsAdministrative, role.Policy, PolicyGrants(role.Policy), allow, deny, objects, members,
            allowed, denied);
    }

    private static string[] Names(IEnumerable<RoleContribution> roles) => [.. roles.Select(r => r.Role)];

    private static bool GrantsType(RoleContribution c, Operations op) => ((c.PolicyGrants | c.TypeAllow) & op) != 0;

    private static ExplainDecision? AdminOrDeny(List<RoleContribution> contributions, Operations op)
    {
        var admins = contributions.Where(c => c.Administrative).ToList();
        if (admins.Count > 0) return new(Allowed, "administrative", Names(admins), "An administrative role allows everything.");
        var deniers = contributions.Where(c => (c.TypeDeny & op) != 0).ToList();
        return deniers.Count > 0
            ? new(Denied, "typeDeny", Names(deniers), $"A type-level deny of {op} wins over every allow in the other roles.")
            : null;
    }

    private static ExplainDecision Predicate(List<RoleContribution> contributions, Operations op, CriteriaNode predicate)
    {
        if (AdminOrDeny(contributions, op) is { } decided) return decided;
        if (predicate is ConstantNode { Value: false })
            return new(Denied, "noGrant", [], $"No role grants {op}: no type-level allow, object rule or member allow applies.");
        var result = predicate is ConstantNode { Value: true } ? Allowed : Conditional;
        var typeLevel = contributions.Where(c => GrantsType(c, op)).ToList();
        if (typeLevel.Count > 0)
        {
            var objectDenies = contributions.Any(c => c.ObjectRules.Any(o => o.Rule.Deny && o.Rule.Operations.HasFlag(op)));
            return objectDenies
                ? new(result, "typeAllowExceptObjects", Names(typeLevel), $"{op} is allowed on every object except those matching an object deny.")
                : new(result, "typeAllow", Names(typeLevel), $"{op} is allowed on every object by a type-level allow or the role policy.");
        }
        var objectAllows = contributions.Where(c => c.ObjectRules.Any(o => !o.Rule.Deny && o.Rule.Operations.HasFlag(op))).ToList();
        if (objectAllows.Count > 0)
            return new(result, "objectRules", Names(objectAllows), $"{op} is allowed for objects matching the merged criteria.");
        var memberAllows = contributions.Where(c => c.MemberRules.Any(m => !m.Deny && m.Operations.HasFlag(op))).ToList();
        return new(result, "memberOnly", Names(memberAllows), $"{op} is allowed through member allows only: just the listed members.");
    }

    private static ExplainDecision TypeOnly(List<RoleContribution> contributions, Operations op, bool enforced)
    {
        if (AdminOrDeny(contributions, op) is { } decided) return decided;
        var granting = contributions.Where(c => GrantsType(c, op)).ToList();
        if (enforced) return new(Allowed, "typeAllow", Names(granting), $"{op} is a type-level operation granted by these roles.");
        return new(Denied, "noGrant", [], $"No role grants {op} ({op} is type-level only).");
    }

    private static ExplainDecision Execute(List<RoleContribution> contributions, EffectivePermissions effective, EntityPermissions p,
        ActionDescriptor action)
    {
        var allowed = effective.CanExecute(action);
        var deniers = contributions.Where(c => c.ActionDenied).ToList();
        if (deniers.Count > 0) return new(Denied, "actionDenied", Names(deniers), "A DenyAction in any role wins, also over administrative roles.");
        var admins = contributions.Where(c => c.Administrative).ToList();
        if (admins.Count > 0) return new(Allowed, "administrative", Names(admins), "An administrative role may run every action.");
        var allowers = contributions.Where(c => c.ActionAllowed == true).ToList();
        if (allowers.Count > 0)
            return new(Allowed, "actionAllowed", Names(allowers), "Explicitly allowed (AllowAction); targets are still loaded with the caller's object permissions.");
        var write = action.RequiredOperation != Operations.Read;
        var predicate = write ? p.WritePredicate : p.ReadPredicate;
        var op = write ? "Write" : "Read";
        if (!allowed) return new(Denied, "actionByOperation", [], $"The action requires {op} on the type, which no role grants.");
        var granting = contributions.Where(c => GrantsType(c, write ? Operations.Write : Operations.Read)
            || c.ObjectRules.Any(o => !o.Rule.Deny && o.Rule.Operations.HasFlag(write ? Operations.Write : Operations.Read))
            || c.MemberRules.Any(m => !m.Deny && m.Operations.HasFlag(write ? Operations.Write : Operations.Read))).ToList();
        return new(predicate is ConstantNode { Value: true } ? Allowed : Conditional, "actionByOperation", Names(granting),
            $"The action follows the {op} permission: it runs on the objects the caller may {op.ToLowerInvariant()}.");
    }

    private static ExplainDecision History(List<RoleContribution> contributions, EffectivePermissions effective, EntityPermissions p,
        EntityDescriptor entity)
    {
        var allowed = effective.CanReadHistory(entity);
        if (!effective.Audit.IsAudited(entity)) return new(Denied, "notAudited", [], "The entity is not audited, so it has no history.");
        if (Capability(contributions, p) is { } decided) return decided;
        if (allowed) return new(Allowed, "historyForReaders", [], "Readers of the type may read its history (Keel:Audit:HistoryForReaders).");
        return new(Denied, "historyNotGranted", [], "History needs AllowHistory (Keel:Audit:HistoryForReaders is off).");
    }

    private static ExplainDecision Export(List<RoleContribution> contributions, EffectivePermissions effective, EntityPermissions p,
        EntityDescriptor entity)
    {
        if (entity.Kind != EntityKind.Entity) return new(Denied, "notSupported", [], "Telemetry export is not supported.");
        if (Capability(contributions, p) is { } decided) return decided;
        return effective.CanExport(entity)
            ? new(Allowed, "exportForReaders", [], "Readers of the type may export it unless a role denies it.")
            : new(Denied, "noGrant", [], "The type is not readable.");
    }

    private static ExplainDecision? Capability(List<RoleContribution> contributions, EntityPermissions p)
    {
        var deniers = contributions.Where(c => c.ActionDenied).ToList();
        if (deniers.Count > 0) return new(Denied, "capabilityDenied", Names(deniers), "A capability deny in any role wins, also over administrative roles.");
        if (!p.CanRead) return new(Denied, "noGrant", [], "The type is not readable.");
        var admins = contributions.Where(c => c.Administrative).ToList();
        if (admins.Count > 0) return new(Allowed, "administrative", Names(admins), "An administrative role allows the capability.");
        var allowers = contributions.Where(c => c.ActionAllowed == true).ToList();
        return allowers.Count > 0 ? new(Allowed, "capabilityAllowed", Names(allowers), "Explicitly allowed by these roles.") : null;
    }

    private static MemberExplanation Member(List<RoleContribution> contributions, EntityPermissions p, EntityDescriptor entity, string name)
    {
        if (entity.FindMember(name) is not { } m)
        {
            // A calculated member: never writable, readable only when every member it depends on is.
            var calculated = entity.FindCalculated(name) ?? throw new ArgumentException($"'{entity.Id}' has no member '{name}'.", nameof(name));
            var calculatedReasons = new List<string> { "calculatedMember" };
            if (!p.CanRead) calculatedReasons.Add("typeNotReadable");
            else calculatedReasons.AddRange(calculated.DependsOn.Where(d => !p.CanReadMember(d)).Select(d => "dependsOnUnreadable:" + d));
            return new MemberExplanation(calculated.Name, p.CanReadCalculated(calculated), false, calculatedReasons);
        }
        var readable = p.CanReadMember(m.Index);
        var editable = entity.Kind == EntityKind.Entity && !m.ReadOnly && !m.IsKey;
        var writable = editable && p.CanWriteMember(m.Index);
        var reasons = new List<string>();
        var admin = contributions.Any(c => c.Administrative);
        if (!readable)
        {
            if (!p.CanRead) reasons.Add("typeNotReadable");
            foreach (var c in contributions.Where(c => c.MemberRules.Any(r => r.Deny && r.Operations.HasFlag(Operations.Read) && r.Members.Contains(m.Name))))
                reasons.Add("memberDeny:" + c.Role);
            if (p.CanRead && reasons.Count == 0) reasons.Add("notInMemberAllowList");
        }
        if (!writable)
        {
            if (m.IsKey) reasons.Add("keyNeverWritable");
            else if (entity.Kind != EntityKind.Entity) reasons.Add("appendOnly");
            else if (m.AutoNumber is not null) reasons.Add("autoNumberMember");
            else if (m.ReadOnly) reasons.Add("readOnlyMember");
            else
            {
                var before = reasons.Count;
                if (!p.CanWrite) reasons.Add("typeNotWritable");
                if (!admin)
                    foreach (var c in contributions.Where(c => c.MemberRules.Any(r => r.Deny && r.Operations.HasFlag(Operations.Write) && r.Members.Contains(m.Name))))
                        reasons.Add("memberWriteDeny:" + c.Role);
                if (p.IsStateMember(m.Index)) reasons.Add("stateMachineMember");
                if (p.CanWrite && reasons.Count == before) reasons.Add("notInMemberWriteAllowList");
            }
        }
        return new MemberExplanation(m.Name, readable, writable, reasons);
    }
}

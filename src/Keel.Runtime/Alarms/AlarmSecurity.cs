using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Alarms;

/// <summary>How much of a rule's alarms a caller may see without a per-object check.</summary>
public enum AlarmAccess : byte
{
    /// <summary>Nothing (rule denied, scope entity or watched member unreadable).</summary>
    None,
    /// <summary>Only alarms whose scope object passes the caller's read predicate (checked per object).</summary>
    Restricted,
    /// <summary>Every alarm of the rule (the read predicates are unconditionally TRUE).</summary>
    Full,
}

/// <summary>
/// Who sees which alarm (pure). An alarm is visible to a caller only when
/// <list type="number">
/// <item>no role hides its rule (<c>DenyAlarm</c>);</item>
/// <item>the caller can read the scope entity and the scope object (its read predicate, i.e. object permissions);</item>
/// <item>for telemetry rules also the telemetry entity and the watched member (the alarm carries its value), and the telemetry read
/// predicate admits the scope object: a predicate that uses only the scope member is evaluated for the object id, any other
/// conditional predicate hides the rule (fail closed).</item>
/// </list>
/// Unreadable and unknown alarms are answered alike (404), so the API is no existence oracle.
/// </summary>
public static class AlarmSecurity
{
    public static AlarmAccess Access(EffectivePermissions permissions, ModelRegistry registry, AlarmRuleDescriptor rule)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(rule);
        if (permissions.IsAlarmRuleDenied(rule)) return AlarmAccess.None;
        if (registry.Find(rule.ScopeEntityId) is not { } scopeEntity || registry.Find(rule.EntityId) is not { } entity) return AlarmAccess.None;
        var scope = permissions.For(scopeEntity);
        if (!scope.CanRead) return AlarmAccess.None;
        var full = scope.ReadPredicate is ConstantNode { Value: true };
        if (rule.IsTelemetry)
        {
            var telemetry = permissions.For(entity);
            if (!telemetry.CanRead || (rule.Member >= 0 && !telemetry.CanReadMember(rule.Member))) return AlarmAccess.None;
            if (telemetry.ReadPredicate is not ConstantNode { Value: true })
            {
                if (!UsesOnlyScope(entity, rule, telemetry.ReadPredicate)) return AlarmAccess.None;
                full = false;
            }
        }
        return full ? AlarmAccess.Full : AlarmAccess.Restricted;
    }

    /// <summary>
    /// The telemetry part of the per-object check: does the telemetry read predicate admit readings of <paramref name="scopeId"/>? (The
    /// scope object's own read predicate is checked against the database by the caller.)
    /// </summary>
    public static bool TelemetryAdmits(EffectivePermissions permissions, ModelRegistry registry, AlarmRuleDescriptor rule, Guid scopeId,
        CriteriaContext context)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(rule);
        if (!rule.IsTelemetry || registry.Find(rule.EntityId) is not { } entity) return true;
        var predicate = permissions.For(entity).ReadPredicate;
        if (predicate is ConstantNode { Value: var all }) return all;
        if (rule.Scope < 0 || !UsesOnlyScope(entity, rule, predicate)) return false;
        var row = new object?[entity.Members.Count];
        row[rule.Scope] = scopeId;
        return new CriteriaEvaluator(registry, context).Matches(entity, predicate, row);
    }

    private static bool UsesOnlyScope(EntityDescriptor entity, AlarmRuleDescriptor rule, CriteriaNode predicate) =>
        rule.Scope >= 0 && Query.CriteriaWalker.Fields(predicate).All(f => string.Equals(f, entity.Members[rule.Scope].Name, StringComparison.Ordinal));

    /// <summary>May the caller acknowledge / shelve / comment alarms of <paramref name="rule"/> (visibility is checked separately)?</summary>
    public static bool CanHandle(EffectivePermissions permissions, AlarmRuleDescriptor rule)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return permissions.CanHandleAlarms(rule);
    }

    /// <summary>The rules (of <paramref name="registry"/>) whose alarms the caller may see at all, with their access.</summary>
    public static Dictionary<string, (AlarmRuleDescriptor Rule, AlarmAccess Access)> VisibleRules(EffectivePermissions permissions, ModelRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var result = new Dictionary<string, (AlarmRuleDescriptor, AlarmAccess)>(StringComparer.Ordinal);
        foreach (var rule in AllRules(registry))
            if (Access(permissions, registry, rule) is not AlarmAccess.None and var access) result[rule.Id] = (rule, access);
        return result;
    }

    /// <summary>Every alarm rule of the model, in entity order.</summary>
    public static IEnumerable<AlarmRuleDescriptor> AllRules(ModelRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return registry.Entities.SelectMany(e => e.Alarms);
    }
}

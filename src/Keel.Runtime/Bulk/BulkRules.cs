using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Bulk;

/// <summary>
/// Model and permission rules of bulk edit / bulk delete (pure). A bulk request never does more than the caller's PATCH / DELETE of
/// each row could: the editable members are the ones a PATCH body may write (member write masks), minus what a bulk edit never sets
/// (the key, read-only, auto-numbered, state machine members — even with <c>$setState</c> —, <c>[File]</c> and Json members).
/// </summary>
public static class BulkRules
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModelRegistry, HashSet<string>> Parts = new();

    /// <summary>A stored entity that is not the element of an aggregated collection (parts are edited with their owner).</summary>
    public static bool IsBulkEditable(ModelRegistry registry, EntityDescriptor e) =>
        e.Kind == EntityKind.Entity && e.Key is not null && e.Type is not null && !AggregatedParts(registry).Contains(e.Id);

    /// <summary>A member a bulk edit can ever set (before permissions).</summary>
    public static bool IsEligible(ModelRegistry registry, EntityDescriptor e, MemberDescriptor m) =>
        !m.IsKey && !m.ReadOnly && m.AutoNumber is null && m.File is null && m.DataType != DataType.Json
        && registry.StateMachineOf(e.Id, m.Index) is null;

    /// <summary>An eligible member the caller may write (type-level write and the member write mask).</summary>
    public static bool CanEditMember(ModelRegistry registry, EntityPermissions p, MemberDescriptor m) =>
        p.CanWrite && p.CanWriteMember(m.Index) && IsEligible(registry, p.Entity, m);

    /// <summary>May the caller bulk edit <paramref name="e"/>? The <c>$bulk</c> capability, Write, and at least one editable member.</summary>
    public static bool CanBulkEdit(ModelRegistry registry, EffectivePermissions permissions, EntityDescriptor e)
    {
        if (!IsBulkEditable(registry, e) || !permissions.CanBulkEditCapability(e)) return false;
        var p = permissions.For(e);
        if (!p.CanWrite) return false;
        foreach (var m in e.Members)
            if (CanEditMember(registry, p, m)) return true;
        return false;
    }

    /// <summary>May the caller bulk delete <paramref name="e"/>? The <c>$bulk</c> capability and Delete.</summary>
    public static bool CanBulkDelete(ModelRegistry registry, EffectivePermissions permissions, EntityDescriptor e) =>
        IsBulkEditable(registry, e) && permissions.CanBulkEditCapability(e) && permissions.For(e).CanDelete;

    private static HashSet<string> AggregatedParts(ModelRegistry registry) => Parts.GetValue(registry, static r =>
    {
        var parts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var owner in r.Entities)
            foreach (var c in owner.Collections)
                if (c.IsAggregated) parts.Add(c.ElementEntityId);
        return parts;
    });
}

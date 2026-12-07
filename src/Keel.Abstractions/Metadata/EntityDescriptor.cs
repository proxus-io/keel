using System.Collections.Frozen;

namespace Keel.Metadata;

/// <summary>Compile-time generated, immutable description of an entity. Never built by reflection.</summary>
public sealed partial class EntityDescriptor
{
    private FrozenDictionary<string, MemberDescriptor>? _byName;

    /// <summary>Stable id: <c>{Module}.{Entity}</c>.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Module { get; init; }
    /// <summary>Unquoted, already-validated schema name.</summary>
    public required string Schema { get; init; }
    /// <summary>Unquoted, already-validated table name.</summary>
    public required string Table { get; init; }
    public required string Caption { get; init; }
    public required EntityKind Kind { get; init; }
    public required IReadOnlyList<MemberDescriptor> Members { get; init; }
    /// <summary>Index of the key member; -1 for telemetry entities.</summary>
    public int KeyIndex { get; init; } = -1;
    /// <summary>Index of the display member used for lookups.</summary>
    public int DisplayIndex { get; init; }
    public string? NavigationGroup { get; init; }
    /// <summary>Telemetry: index of the time member.</summary>
    public int TimeIndex { get; init; } = -1;
    /// <summary>Telemetry: ORDER BY members after tenant_id (dimensions first, time last).</summary>
    public IReadOnlyList<int> OrderBy { get; init; } = [];
    public int TtlDays { get; init; }
    public IReadOnlyList<string> RenamedFrom { get; init; } = [];
    /// <summary>Fully-qualified CLR type name; informational only.</summary>
    public string? ClrType { get; init; }
    /// <summary>Typed, reflection-free access to instances (generated <see cref="Data.EntityType{T}"/>). Null for hand-built descriptors.</summary>
    public Data.IEntityType? Type { get; init; }
    /// <summary>Non-persistent members computed in C# (<see cref="CalculatedAttribute"/>), in declaration order.</summary>
    public IReadOnlyList<CalculatedMemberDescriptor> Calculated { get; init; } = [];
    /// <summary>Tenant-scoped unique keys (<see cref="UniqueAttribute"/>).</summary>
    public IReadOnlyList<UniqueKeyDescriptor> UniqueKeys { get; init; } = [];
    /// <summary>Criteria validation rules (<see cref="RuleCriteriaAttribute"/>).</summary>
    public IReadOnlyList<RuleDescriptor> Rules { get; init; } = [];
    /// <summary>Collections (<see cref="CollectionAttribute{TElement}"/>, <see cref="ManyToManyAttribute{TTarget}"/>), in declaration order.</summary>
    public IReadOnlyList<CollectionDescriptor> Collections { get; init; } = [];
    /// <summary>Conditional Appearance rules (<see cref="AppearanceAttribute"/>), in declaration order. UI only, never enforced.</summary>
    public IReadOnlyList<AppearanceRuleDescriptor> Appearance { get; init; } = [];
    /// <summary>[Audited] / [Audited(false)]; <see cref="AuditMode.Inherit"/> follows <c>Keel:Audit:Mode</c>.</summary>
    public AuditMode Audit { get; init; }
    /// <summary>False with <c>[Importable(false)]</c>: the entity has no CSV/XLSX import.</summary>
    public bool Importable { get; init; } = true;
    /// <summary><c>[ImportKey]</c>: index of the member that matches import rows to existing objects; -1 = none.</summary>
    public int ImportKeyIndex { get; init; } = -1;
    /// <summary><see cref="HierarchyAttribute"/>: the entity is a tree (parent member, depth limit); null otherwise.</summary>
    public HierarchyDescriptor? Hierarchy { get; init; }
    /// <summary>Telemetry: default trend charts (<see cref="TrendChartAttribute"/>), in declaration order.</summary>
    public IReadOnlyList<TrendChartDescriptor> TrendCharts { get; init; } = [];
    /// <summary>Entities: Kanban boards (<see cref="KanbanAttribute"/>), in declaration order.</summary>
    public IReadOnlyList<KanbanDescriptor> Kanbans { get; init; } = [];
    /// <summary>Entities: the attachments panel (<see cref="AttachmentsAttribute"/>), or null.</summary>
    public AttachmentsDescriptor? Attachments { get; init; }
    /// <summary>Alarm rules (<see cref="AlarmAttribute"/>), in declaration order.</summary>
    public IReadOnlyList<AlarmRuleDescriptor> Alarms { get; init; } = [];
    /// <summary>The business-zone path (<see cref="BusinessZoneAttribute"/>, a [TimeZone] member, or containment); null = none (relative
    /// dates of the entity are cut in the viewer's zone).</summary>
    public BusinessZoneDescriptor? BusinessZone { get; init; }
    /// <summary>The parent reference member of a tree entity, or null.</summary>
    public MemberDescriptor? HierarchyParent => Hierarchy is { } h ? Members[h.ParentIndex] : null;
    /// <summary>The <c>[ImportKey]</c> member, or null.</summary>
    public MemberDescriptor? ImportKey => ImportKeyIndex >= 0 ? Members[ImportKeyIndex] : null;

    public MemberDescriptor? Key => KeyIndex >= 0 ? Members[KeyIndex] : null;
    public MemberDescriptor Display => Members[DisplayIndex];

    /// <summary>Case-sensitive lookup by member name.</summary>
    public MemberDescriptor? FindMember(string name)
    {
        _byName ??= Members.ToFrozenDictionary(m => m.Name, StringComparer.Ordinal);
        return _byName.TryGetValue(name, out var m) ? m : null;
    }

    /// <summary>Case-sensitive lookup of a collection by name.</summary>
    public CollectionDescriptor? FindCollection(string name)
    {
        foreach (var c in Collections)
            if (string.Equals(c.Name, name, StringComparison.Ordinal)) return c;
        return null;
    }

    /// <summary>Case-sensitive lookup of a calculated member by name.</summary>
    public CalculatedMemberDescriptor? FindCalculated(string name)
    {
        foreach (var c in Calculated)
            if (string.Equals(c.Name, name, StringComparison.Ordinal)) return c;
        return null;
    }

    public override string ToString() => Id;
}

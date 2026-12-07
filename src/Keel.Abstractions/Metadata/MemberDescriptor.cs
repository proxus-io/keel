namespace Keel.Metadata;

/// <summary>Compile-time generated, immutable description of an entity member. Never built by reflection.</summary>
public sealed partial class MemberDescriptor
{
    /// <summary>Stable id: <c>{Module}.{Entity}.{Member}</c>. Used by model diffs, permissions and the UI.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>Unquoted, already-validated SQL column name (snake_case).</summary>
    public required string Column { get; init; }
    /// <summary>Position in <see cref="EntityDescriptor.Members"/>; the ordinal used by value sinks/sources.</summary>
    public required int Index { get; init; }
    public required DataType DataType { get; init; }
    public required string Caption { get; init; }
    public bool IsKey { get; init; }
    public bool IsNullable { get; init; }
    public bool IsRequired { get; init; }
    public int? MaxLength { get; init; }
    public int? Precision { get; init; }
    public int? Scale { get; init; }
    public double? RangeMin { get; init; }
    public double? RangeMax { get; init; }
    public bool Filterable { get; init; } = true;
    public bool Sortable { get; init; } = true;
    public bool Groupable { get; init; } = true;
    public bool ReadOnly { get; init; }
    public bool Hidden { get; init; }
    public bool LowCardinality { get; init; }
    public int Order { get; init; }
    public string? EditorAlias { get; init; }
    /// <summary>Unit symbol shown next to values (<see cref="MemberAttribute.Unit"/>, e.g. <c>°C</c>); null = none.</summary>
    public string? Unit { get; init; }
    /// <summary>Display format of a numeric member (<see cref="MemberAttribute.Format"/>: <c>percent</c> or <c>currency:EUR</c>); null = plain number.</summary>
    public string? Format { get; init; }
    /// <summary><see cref="CurrencyAttribute"/>: the string member of the same entity holding the row's ISO 4217 code; null = none.</summary>
    public string? CurrencyMember { get; init; }
    /// <summary><see cref="MemberAttribute.ConvertUnits"/>: imperial users see the value converted for display.</summary>
    public bool ConvertUnits { get; init; }
    /// <summary>Target entity id when this member is a reference (FK). Null otherwise.</summary>
    public string? ReferenceEntityId { get; init; }
    /// <summary>References: <see cref="ReferenceAttribute{TTarget}.DataSourceCriteria"/> (criteria JSON over the target entity, operands may be
    /// <c>{"var":"this.Member"}</c>); null = every readable target object.</summary>
    public string? DataSourceCriteria { get; init; }
    /// <summary>Members of the declaring entity used as <c>this.</c> parameters by <see cref="DataSourceCriteria"/> (a change of one of them
    /// may invalidate the reference).</summary>
    public IReadOnlyList<string> DataSourceParameters { get; init; } = [];
    /// <summary>References: what deleting the target does to objects holding this reference.</summary>
    public DeleteBehavior OnDelete { get; init; } = DeleteBehavior.Restrict;
    public IReadOnlyList<EnumValue> EnumValues { get; init; } = [];
    public IReadOnlyList<string> RenamedFrom { get; init; } = [];
    /// <summary>What the audit log records for this member (<see cref="SensitiveAttribute"/> ⇒ ChangeOnly, <c>[Member(Audit = false)]</c> ⇒ None).</summary>
    public MemberAudit Audit { get; init; }
    /// <summary><see cref="SensitiveAttribute"/>: values never reach audit, outbox, logs or (by default) exports.</summary>
    public bool Sensitive { get; init; }
    /// <summary>False with <c>[Importable(false)]</c>: never mapped by a CSV/XLSX import.</summary>
    public bool Importable { get; init; } = true;
    /// <summary><see cref="FileAttribute"/>: the member holds a <c>keel.file</c> id; null for every other member.</summary>
    public FileMemberDescriptor? File { get; init; }
    /// <summary><see cref="AutoNumberAttribute"/>: the server assigns the value (the member is <see cref="ReadOnly"/> and owned by the
    /// numbering); null for every other member.</summary>
    public AutoNumberDescriptor? AutoNumber { get; init; }
    /// <summary>References: the declared relation (<c>[Reference&lt;T&gt;(Relation = ..)]</c>); null = the default relation.</summary>
    public RelationDeclaration? Relation { get; init; }
    /// <summary><see cref="TimeZoneAttribute"/>: the member holds an IANA zone id (validated and normalized on write).</summary>
    public bool TimeZone { get; init; }
    /// <summary><see cref="WorkCalendarAttribute"/>: the member holds a work calendar name.</summary>
    public bool WorkCalendar { get; init; }
    /// <summary>Fully-qualified CLR type for tooling (e.g. TS emit); informational only.</summary>
    public string? ClrType { get; init; }

    public override string ToString() => Id;
}

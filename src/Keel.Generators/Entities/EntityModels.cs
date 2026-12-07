using Keel.Generators.Common;

namespace Keel.Generators.Entities;

/// <summary>CLR shape of a member, decides the value-sink/source calls.</summary>
internal enum ClrKind : byte
{
    String,
    Int32,
    Int64,
    Decimal,
    Double,
    Boolean,
    Guid,
    DateTimeOffset,
    DateTime,
    DateOnly,
    Enum,
    Json,
}

internal sealed record EnumValueModel(string Name, long Value, string Caption)
{
    /// <summary>[Semantic] on the enum field (see <see cref="SemanticParser"/>).</summary>
    public SemanticModel? Semantic { get; init; }
}

/// <summary>Symbol-free, equatable description of one mapped property.</summary>
internal sealed record MemberModel
{
    public string Name { get; init; } = "";
    /// <summary>The setter is <c>init</c>: the generated single-member Assign cannot set it.</summary>
    public bool IsInitOnly { get; init; }
    public string Column { get; init; } = "";
    public int Index { get; init; }
    public ClrKind Kind { get; init; }
    /// <summary>global::-qualified, non-nullable CLR type (used for enum casts).</summary>
    public string TypeName { get; init; } = "";
    /// <summary>Informational CLR type as written (e.g. <c>System.Guid?</c>).</summary>
    public string ClrTypeDisplay { get; init; } = "";
    public bool IsNullable { get; init; }
    public bool IsRequired { get; init; }
    public bool IsKey { get; init; }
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
    /// <summary>[Member(Unit = "..")]: validated by <see cref="TrendChartParser"/> (KEEL038).</summary>
    public string? Unit { get; init; }
    /// <summary>[Member(Format = "..")]: validated by <see cref="MemberFormatParser"/> (KEEL040).</summary>
    public string? Format { get; init; }
    /// <summary>[Currency(nameof(X))]: validated by <see cref="MemberCurrencyParser"/> (KEEL078/KEEL079); "" = the attribute without a name.</summary>
    public string? CurrencyMember { get; init; }
    /// <summary>[Member(ConvertUnits = true)]: validated by <see cref="MemberCurrencyParser"/> (KEEL080).</summary>
    public bool ConvertUnits { get; init; }
    public string Caption { get; init; } = "";
    public bool IsReference { get; init; }
    /// <summary>Module of the reference target; null = same module as the declaring entity.</summary>
    public string? ReferenceModule { get; init; }
    public string? ReferenceClass { get; init; }
    /// <summary>[Reference(OnDelete = ..)]: 0 Restrict, 1 SetNull, 2 Cascade.</summary>
    public int OnDelete { get; init; }
    /// <summary>[Reference(DataSourceCriteria = "..")]: validated by <see cref="DataSourceParser"/> (KEEL043).</summary>
    public string? DataSourceCriteria { get; init; }
    /// <summary>The <c>this.</c> parameters of <see cref="DataSourceCriteria"/> (members of the declaring entity, distinct).</summary>
    public EquatableArray<string> DataSourceParameters { get; init; } = EquatableArray<string>.Empty;
    public EquatableArray<EnumValueModel> EnumValues { get; init; } = EquatableArray<EnumValueModel>.Empty;
    public EquatableArray<string> RenamedFrom { get; init; } = EquatableArray<string>.Empty;
    /// <summary>[Unique]: null = not unique; "" = the member alone; otherwise the composite key's group name.</summary>
    public string? UniqueGroup { get; init; }
    public string? UniqueMessage { get; init; }
    /// <summary>Audit: 0 Values, 1 ChangeOnly ([Sensitive]), 2 None ([Member(Audit = false)]).</summary>
    public int Audit { get; init; }
    public bool Sensitive { get; init; }
    /// <summary>[File]: the member holds a keel.file id.</summary>
    public bool IsFile { get; init; }
    public long FileMaxBytes { get; init; }
    public EquatableArray<string> FileAccept { get; init; } = EquatableArray<string>.Empty;
    public bool FileImage { get; init; }
    /// <summary>[AutoNumber]: the member is numbered by the server (pattern null for integer members).</summary>
    public bool IsAutoNumber { get; init; }
    public string? AutoNumberPattern { get; init; }
    public string? AutoNumberScope { get; init; }
    /// <summary>0 OnCreate, 1 OnTransition.</summary>
    public int AutoNumberWhen { get; init; }
    public string? AutoNumberTransition { get; init; }
    /// <summary>False with [Importable(false)].</summary>
    public bool Importable { get; init; } = true;
    /// <summary>[Semantic] / unit semantics of [Member]: set by <see cref="SemanticParser"/> (KEEL050–KEEL053).</summary>
    public SemanticModel? Semantic { get; init; }
    public QuantityModel? Quantity { get; init; }
    /// <summary>[Reference(Relation = .., Inverse = ..)]: null when nothing was declared (see <see cref="RelationParser"/>).</summary>
    public RelationModel? Relation { get; init; }
    /// <summary>[TimeZone]: an IANA zone id member.</summary>
    public bool TimeZone { get; init; }
    /// <summary>[WorkCalendar]: a work calendar name member.</summary>
    public bool WorkCalendar { get; init; }
}

/// <summary>A get-only [Calculated] property (not stored).</summary>
internal sealed record CalculatedModel
{
    public string Name { get; init; } = "";
    public int Index { get; init; }
    public ClrKind Kind { get; init; }
    public string TypeName { get; init; } = "";
    public string ClrTypeDisplay { get; init; } = "";
    public bool IsNullable { get; init; }
    public string Caption { get; init; } = "";
    public int Order { get; init; }
    public int? Scale { get; init; }
    public EquatableArray<string> DependsOn { get; init; } = EquatableArray<string>.Empty;
    public EquatableArray<EnumValueModel> EnumValues { get; init; } = EquatableArray<EnumValueModel>.Empty;
}

/// <summary>A [Collection&lt;T&gt;] / [ManyToMany&lt;T&gt;] of an entity. Kind: 0 OneToMany, 1 Aggregated, 2 ManyToMany.</summary>
internal sealed record CollectionModel
{
    public string Name { get; init; } = "";
    public string Caption { get; init; } = "";
    public int Kind { get; init; }
    /// <summary>Module of the element; null = same module as the owner.</summary>
    public string? ElementModule { get; init; }
    public string ElementClass { get; init; } = "";
    /// <summary>global::-qualified element type.</summary>
    public string ElementType { get; init; } = "";
    public string? Inverse { get; init; }
    public string? LinkTable { get; init; }
    public string? OwnerColumn { get; init; }
    public string? TargetColumn { get; init; }
    public int Order { get; init; }
    /// <summary>[ManyToMany(Relation = .., Inverse = ..)]: null when nothing was declared.</summary>
    public RelationModel? Relation { get; init; }
}

/// <summary>A [TrendChart]: member indexes (-1 = none) and the scope entity (ScopeModule null = the declaring module; ScopeClass null =
/// none). Aggregate is the TrendAggregate value.</summary>
internal sealed record TrendChartModel(string Name, string Caption, EquatableArray<int> Members, int Aggregate, bool Envelope, int SplitBy,
    int Scope, string? ScopeModule, string? ScopeClass, string DefaultRange);

internal sealed record UniqueKeyModel(string Name, EquatableArray<string> Members, string? Message);

internal sealed record RuleModel(string Criteria, string Message, int Context, string? Member);

/// <summary>An [Appearance] rule; null effects are not set. Context: 1 ListView, 2 DetailView, 3 Any.</summary>
internal sealed record AppearanceModel
{
    public string Name { get; init; } = "";
    public string? Criteria { get; init; }
    public EquatableArray<string> Targets { get; init; } = EquatableArray<string>.Empty;
    public int Context { get; init; } = 3;
    public int Priority { get; init; }
    public bool? Visible { get; init; }
    public bool? Enabled { get; init; }
    public string? BackColor { get; init; }
    public string? FontColor { get; init; }
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
    public bool? Strikethrough { get; init; }
}

/// <summary>What a parsed class is.</summary>
internal enum ModelKind : byte { Entity, Telemetry, Parameters }

/// <summary>Symbol-free, equatable description of one [Entity]/[Telemetry]/[ParametersObject] class.</summary>
internal sealed record EntityModel
{
    /// <summary>Containing namespace; empty for the global namespace.</summary>
    public string Namespace { get; init; } = "";
    public string ClassName { get; init; } = "";
    /// <summary><c>Sample.Inventory.Product</c> (no global:: prefix).</summary>
    public string FullName { get; init; } = "";
    public bool IsTelemetry { get; init; }
    public bool IsParameters { get; init; }
    /// <summary>Module name; empty until resolved against the assembly's [KeelModule].</summary>
    public string Module { get; init; } = "";
    /// <summary>Explicit [Entity(Schema=...)]; null = snake_case(module).</summary>
    public string? SchemaOverride { get; init; }
    public string Schema { get; init; } = "";
    public string Table { get; init; } = "";
    public string Caption { get; init; } = "";
    public string? NavigationGroup { get; init; }
    public EquatableArray<MemberModel> Members { get; init; } = EquatableArray<MemberModel>.Empty;
    public int KeyIndex { get; init; } = -1;
    public int DisplayIndex { get; init; }
    public int TimeIndex { get; init; } = -1;
    public EquatableArray<int> OrderBy { get; init; } = EquatableArray<int>.Empty;
    public int TtlDays { get; init; }
    public EquatableArray<string> RenamedFrom { get; init; } = EquatableArray<string>.Empty;
    public EquatableArray<CalculatedModel> Calculated { get; init; } = EquatableArray<CalculatedModel>.Empty;
    public EquatableArray<UniqueKeyModel> UniqueKeys { get; init; } = EquatableArray<UniqueKeyModel>.Empty;
    public EquatableArray<RuleModel> Rules { get; init; } = EquatableArray<RuleModel>.Empty;
    public EquatableArray<CollectionModel> Collections { get; init; } = EquatableArray<CollectionModel>.Empty;
    public EquatableArray<AppearanceModel> Appearance { get; init; } = EquatableArray<AppearanceModel>.Empty;
    /// <summary>[Audited]: 0 Inherit, 1 On, 2 Off.</summary>
    public int Audit { get; init; }
    /// <summary>False with [Importable(false)] on the class.</summary>
    public bool Importable { get; init; } = true;
    /// <summary>[ImportKey]: member index; -1 = none.</summary>
    public int ImportKeyIndex { get; init; } = -1;
    /// <summary>[Hierarchy]: parent member index; -1 = not a tree.</summary>
    public int HierarchyParentIndex { get; init; } = -1;
    /// <summary>[Hierarchy(MaxDepth = n)].</summary>
    public int HierarchyMaxDepth { get; init; }
    /// <summary>[TrendChart] declarations (telemetry), in declaration order.</summary>
    public EquatableArray<TrendChartModel> TrendCharts { get; init; } = EquatableArray<TrendChartModel>.Empty;
    /// <summary>[Kanban] boards (entities), in declaration order.</summary>
    public EquatableArray<KanbanModel> Kanbans { get; init; } = EquatableArray<KanbanModel>.Empty;
    /// <summary>[Attachments] (entities), or null.</summary>
    public AttachmentsModel? Attachments { get; init; }
    /// <summary>[Alarm] rules, in declaration order.</summary>
    public EquatableArray<AlarmModel> Alarms { get; init; } = EquatableArray<AlarmModel>.Empty;
    /// <summary>[Semantic] on the class (see <see cref="SemanticParser"/>).</summary>
    public SemanticModel? Semantic { get; init; }
    /// <summary>[TimeSeries] then [TimeSeriesRollup] declarations (entities), see <see cref="TimeSeriesParser"/>.</summary>
    public EquatableArray<TimeSeriesModel> Series { get; init; } = EquatableArray<TimeSeriesModel>.Empty;
    /// <summary>The business-zone path (see <see cref="BusinessZoneParser"/>), or null.</summary>
    public BusinessZoneModel? BusinessZone { get; init; }

    public string Id => Module + "." + ClassName;
    public string GlobalName => "global::" + FullName;
}

/// <summary>Output of the syntax/semantic transform (before the module name is known).</summary>
internal sealed record ParsedEntity(EntityModel? Model, EquatableArray<DiagnosticInfo> Diagnostics, LocationInfo? Location)
{
    public static ParsedEntity Skip { get; } = new(null, EquatableArray<DiagnosticInfo>.Empty, null);
}

/// <summary>Final per-entity result: a model to emit (null on error) plus diagnostics to report.</summary>
internal sealed record EntityResult(EntityModel? Model, EquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>The assembly's [KeelModule] (null name when absent).</summary>
internal sealed record ModuleInfo(string? Name, EquatableArray<string> DependsOn, string RootNamespace, LocationInfo? Location)
{
    public string ManifestClassName => Name + "ModuleManifest";
}

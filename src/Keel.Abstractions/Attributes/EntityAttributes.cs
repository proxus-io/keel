namespace Keel;

/// <summary>
/// Marks a <c>partial</c> class as a persistent business entity stored in PostgreSQL.
/// The Keel source generator emits its <see cref="Metadata.EntityDescriptor"/>, typed field constants,
/// and the <see cref="Data.IKeelEntity{TSelf}"/> implementation. Conventions:
/// a <c>Guid Id</c> property is the key; <c>tenant_id</c> is an implicit column (never part of the model).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EntityAttribute : Attribute
{
    /// <summary>Table name. Default: snake_case of the class name.</summary>
    public string? Table { get; set; }
    /// <summary>Schema name. Default: snake_case of the module name.</summary>
    public string? Schema { get; set; }
    /// <summary>Human caption. Default: the class name split into words.</summary>
    public string? Caption { get; set; }
    /// <summary>Member shown for lookups/references. Default: first string member named Name/Title/Code, else the key.</summary>
    public string? DisplayMember { get; set; }
    /// <summary>Navigation group in the generated UI. Null hides the entity from navigation.</summary>
    public string? NavigationGroup { get; set; } = "Default";
}

/// <summary>
/// Marks a <c>partial</c> class as an append-only telemetry entity stored in ClickHouse (MergeTree).
/// <c>tenant_id</c> is implicit and always the first ORDER BY column.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class TelemetryAttribute(string timeMember) : Attribute
{
    /// <summary>The DateTimeOffset/DateTime member holding the event time. Mandatory range filter in queries.</summary>
    public string TimeMember { get; } = timeMember;
    /// <summary>Low-cardinality dimension members placed in ORDER BY before the time member.</summary>
    public string[]? OrderBy { get; set; }
    /// <summary>Rows older than this are deleted by ClickHouse TTL. 0 = keep forever.</summary>
    public int TtlDays { get; set; }
    public string? Table { get; set; }
    public string? Caption { get; set; }
    public string? NavigationGroup { get; set; } = "Telemetry";
}

/// <summary>
/// Marks a (typically <c>abstract</c>) base class whose public get/set properties are mapped columns of every
/// <see cref="EntityAttribute"/>/<see cref="TelemetryAttribute"/> class deriving from it (a "mapped superclass").
/// The base has no table, descriptor or id of its own: each derived entity owns the columns, base members come first in
/// declaration order, and member ids stay <c>{Module}.{Entity}.{Member}</c>. A model class may only derive from
/// <see cref="object"/> or from an [EntityBase] class (whose own bases follow the same rule); anything else is the
/// generator error KEEL024, so inherited properties are never silently dropped.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EntityBaseAttribute : Attribute;

/// <summary>Optional per-member presentation and query options.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MemberAttribute : Attribute
{
    public string? Caption { get; set; }
    public string? Column { get; set; }
    public bool Filterable { get; set; } = true;
    public bool Sortable { get; set; } = true;
    public bool Groupable { get; set; } = true;
    /// <summary>Not editable from the generic UI/API (still writable from server code).</summary>
    public bool ReadOnly { get; set; }
    /// <summary>Not shown in default views (still subject to security, still queryable if readable).</summary>
    public bool Hidden { get; set; }
    /// <summary>Display order in default views. Default: declaration order.</summary>
    public int Order { get; set; } = int.MaxValue;
    /// <summary>Overrides the UI editor chosen from the data type (component registry key).</summary>
    public string? EditorAlias { get; set; }
    /// <summary>Unit symbol shown next to numeric values in the UI (e.g. <c>°C</c>, <c>bar</c>, <c>mm/s</c>; at most 16 characters).</summary>
    public string? Unit { get; set; }
    /// <summary>
    /// Display format of a numeric member: <c>percent</c> (the value is a percentage, 25 = 25 %), <c>currency:EUR</c> (ISO 4217 code) or
    /// <c>currency</c> (the row's currency, <see cref="CurrencyAttribute"/>, else the organization's <c>money.currency</c> setting).
    /// Not combined with <see cref="Unit"/>. Validated by the generator (KEEL040).
    /// </summary>
    public string? Format { get; set; }
    /// <summary>Unit semantics: QUDT quantity kind IRI or CURIE (e.g. <c>quantitykind:Temperature</c>); numeric members only (KEEL053).</summary>
    public string? QuantityKind { get; set; }
    /// <summary>Unit semantics: unit IRI or CURIE, normally QUDT (e.g. <c>unit:DEG_C</c>); numeric members only (KEEL053).</summary>
    public string? UnitIri { get; set; }
    /// <summary>Unit semantics: UCUM code, case sensitive (e.g. <c>Cel</c>, <c>bar</c>, <c>mm/s</c>); numeric members only (KEEL053).</summary>
    public string? Ucum { get; set; }
    /// <summary>Display only: users who chose imperial units (<c>ui.unitSystem</c>) see the value converted (°C → °F, bar → psi, kg → lb…);
    /// needs a convertible <see cref="Ucum"/> code (KEEL080). Stored values, filters and editors keep the declared unit.</summary>
    public bool ConvertUnits { get; set; }
    /// <summary>ClickHouse: store as LowCardinality(String). Ignored for PostgreSQL.</summary>
    public bool LowCardinality { get; set; }
    /// <summary>False: the member is left out of audit entries entirely (computed caches, timestamps). Default true.</summary>
    public bool Audit { get; set; } = true;
}

/// <summary>
/// Declares that a <c>Guid</c>/<c>Guid?</c> member references another entity's key (FK + lookup editor). <see cref="OnDelete"/> decides
/// what deleting the target does to the referencing objects; Cascade and SetNull run through the <c>KeelSession</c> (entity logic and
/// the caller's permissions apply to every affected object), never silently in the database.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class ReferenceAttribute<TTarget> : Attribute where TTarget : class
{
    /// <summary>What deleting the referenced object does to this object. Default: <see cref="DeleteBehavior.Restrict"/>.</summary>
    public DeleteBehavior OnDelete { get; set; } = DeleteBehavior.Restrict;
    /// <summary>
    /// Data source criteria (XAF <c>DataSourceCriteria</c>): criteria JSON (wire format) over the <b>target</b> entity's members that limits
    /// the objects this member may reference. Operands may use <c>{"var":"this.Member"}</c> — the current value of a persistent member of
    /// the object holding the reference — for dependent (cascading) lookups, e.g. a city of the selected country:
    /// <code>[Reference&lt;City&gt;(DataSourceCriteria = """{"field":"CountryId","op":"eq","var":"this.CountryId"}""")]</code>
    /// Enforced by the server: lookup candidates are computed with it (<c>POST /api/data/{entity}/candidates/{member}</c>) and every save
    /// (create, update, bulk edit, import, server code) rejects a value outside it. A <c>this.</c> parameter that is null makes its
    /// condition FALSE (no candidates). Checked at build time (KEEL043).
    /// </summary>
    public string? DataSourceCriteria { get; set; }
    /// <summary>
    /// Knowledge-graph relation name of this reference (forward end, e.g. <c>partOf</c>; letters, digits, underscore; KEEL046). Default:
    /// the member name without <c>Id</c> in camelCase (<c>LineId</c> ⇒ <c>line</c>). <c>""</c> excludes the reference from the graph
    /// (e.g. audit or bookkeeping references).
    /// </summary>
    public string? Relation { get; set; }
    /// <summary>Name of the inverse end on the target (e.g. <c>hasPart</c>). Default: the one-to-many collection over this member, else
    /// the plural of the declaring class (KEEL046/KEEL047).</summary>
    public string? Inverse { get; set; }
    /// <summary>Caption of the forward end (default: the member caption). Translation key <c>relation:{Module}.{Entity}.{Relation}</c>.</summary>
    public string? RelationCaption { get; set; }
    /// <summary>Caption of the inverse end. Translation key <c>relation:{Module}.{Entity}.{Relation}.inverse</c>.</summary>
    public string? InverseCaption { get; set; }
    /// <summary>Semantic id of the forward end (IRI, CURIE, IRDI or OPC UA NodeId, like <see cref="SemanticAttribute"/>; KEEL050/KEEL051),
    /// e.g. <c>"schema:isPartOf"</c>: the relation's IRI in Turtle / JSON-LD exports (<c>owl:ObjectProperty</c>).</summary>
    public string? RelationSemantic { get; set; }
    /// <summary>Semantic id of the inverse end, e.g. <c>"schema:hasPart"</c> (<c>owl:inverseOf</c> the forward end).</summary>
    public string? InverseSemantic { get; set; }
    /// <summary>The relation may be followed repeatedly (self references only, KEEL048), e.g. <c>feeds</c>.</summary>
    public bool Transitive { get; set; }
    /// <summary>The declaring object is a part of the target (partOf-like containment).</summary>
    public bool Containment { get; set; }
}

/// <summary>Records a previous member/entity name so schema diffs emit RENAME instead of DROP+ADD.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class RenamedFromAttribute(string oldName) : Attribute
{
    public string OldName { get; } = oldName;
}

/// <summary>Enum value caption for the UI.</summary>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class CaptionAttribute(string caption) : Attribute
{
    public string Caption { get; } = caption;
}

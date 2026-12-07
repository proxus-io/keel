using Microsoft.CodeAnalysis;

namespace Keel.Generators.Common;

/// <summary>All Keel generator diagnostics. Every rule is an error: a broken model must never compile.</summary>
internal static class KeelDiagnostics
{
    private const string Category = "Keel";

    public static readonly DiagnosticDescriptor NotPartial = Create("KEEL001",
        "Entity class must be partial",
        "Class '{0}' is marked [{1}] but is not declared 'partial'");

    public static readonly DiagnosticDescriptor UnsupportedType = Create("KEEL002",
        "Unsupported member type",
        "Member '{0}.{1}' has unsupported type '{2}'. Supported: string, int, long, decimal, double, bool, Guid, DateTimeOffset, DateTime, DateOnly, int-backed enums, JsonElement and their nullable forms.");

    public static readonly DiagnosticDescriptor MissingKey = Create("KEEL003",
        "Entity has no Guid key",
        "Entity '{0}' must declare a public non-nullable 'Guid Id' property (or a Guid property marked [Key])");

    public static readonly DiagnosticDescriptor ReferenceNotGuid = Create("KEEL004",
        "Reference on a non-Guid member",
        "[Reference] member '{0}.{1}' must be of type Guid or Guid?");

    public static readonly DiagnosticDescriptor InvalidTimeMember = Create("KEEL005",
        "Invalid telemetry time member",
        "Telemetry entity '{0}': time member '{1}' must be an existing non-nullable DateTimeOffset or DateTime property");

    public static readonly DiagnosticDescriptor InvalidIdentifier = Create("KEEL006",
        "Invalid identifier",
        "{0} '{1}' is not a valid identifier (expected ^[a-z_][a-z0-9_]{{0,62}}$ for SQL names, a C# identifier for module names)");

    public static readonly DiagnosticDescriptor MissingModule = Create("KEEL007",
        "Assembly has no KeelModule attribute",
        "Entity '{0}' is declared in an assembly without [assembly: Keel.KeelModule(\"Name\")]");

    public static readonly DiagnosticDescriptor DuplicateColumn = Create("KEEL008",
        "Duplicate column",
        "Entity '{0}': member '{1}' maps to column '{2}' which is already used{3}");

    public static readonly DiagnosticDescriptor InvalidReferenceTarget = Create("KEEL009",
        "Invalid reference target",
        "Member '{0}.{1}' references '{2}', which {3}");

    public static readonly DiagnosticDescriptor InvalidRolesMethod = Create("KEEL010",
        "Invalid KeelRoles method",
        "[KeelRoles] method '{0}' must be a non-generic, parameterless, static, non-private method of a non-generic type returning IEnumerable<Keel.Security.RoleDefinition>");

    public static readonly DiagnosticDescriptor UnknownMember = Create("KEEL011",
        "Unknown member name",
        "Entity '{0}': {1} refers to unknown member '{2}'");

    public static readonly DiagnosticDescriptor ModuleCycle = Create("KEEL012",
        "Module dependency cycle",
        "Keel modules have a dependency cycle involving: {0}");

    public static readonly DiagnosticDescriptor MissingDependency = Create("KEEL013",
        "Missing module dependency",
        "Keel module '{0}' depends on '{1}', which is not referenced by the host");

    public static readonly DiagnosticDescriptor InvalidEntityDeclaration = Create("KEEL014",
        "Invalid entity declaration",
        "Class '{0}' cannot be an entity: {1}");

    public static readonly DiagnosticDescriptor DuplicateModule = Create("KEEL015",
        "Duplicate module name",
        "Keel module name '{0}' is declared by more than one referenced assembly");

    public static readonly DiagnosticDescriptor InvalidLogic = Create("KEEL016",
        "Invalid entity logic class",
        "Entity logic class '{0}' is invalid: {1}");

    public static readonly DiagnosticDescriptor InvalidAction = Create("KEEL017",
        "Invalid action",
        "Action '{0}' is invalid: {1}");

    public static readonly DiagnosticDescriptor InvalidParametersObject = Create("KEEL018",
        "Invalid parameters object",
        "Parameters object '{0}' is invalid: {1}");

    public static readonly DiagnosticDescriptor InvalidCalculated = Create("KEEL019",
        "Invalid calculated member",
        "Calculated member '{0}.{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor InvalidUnique = Create("KEEL020",
        "Invalid unique member",
        "[Unique] on '{0}.{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor InvalidCriteria = Create("KEEL021",
        "Invalid criteria",
        "{0} of '{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor InvalidCollection = Create("KEEL022",
        "Invalid collection",
        "Collection '{0}.{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor InvalidDeleteBehavior = Create("KEEL023",
        "Invalid delete behavior",
        "Reference '{0}.{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor UnsupportedBaseClass = Create("KEEL024",
        "Unsupported model base class",
        "Class '{0}' derives from '{1}', which {2}");

    public static readonly DiagnosticDescriptor InvalidAppearance = Create("KEEL025",
        "Invalid appearance rule",
        "[Appearance] '{0}' of '{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor InvalidEntityViews = Create("KEEL026",
        "Invalid views class",
        "Views class '{0}' (EntityViews<T> or Dashboard) is invalid: {1}");

    public static readonly DiagnosticDescriptor InvalidAudit = Create("KEEL027",
        "Invalid audit declaration",
        "Audit declaration of '{0}' is invalid: {1}");

    public static readonly DiagnosticDescriptor InvalidTranslationFile = Create("KEEL028",
        "Invalid translation file",
        "Translation file '{0}' is invalid: {1}");

    public static readonly DiagnosticDescriptor InvalidFileMember = Create("KEEL030",
        "Invalid file member",
        "[File] member '{0}.{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor InvalidStateMachine = Create("KEEL031",
        "Invalid state machine class",
        "State machine class '{0}' is invalid: {1}");

    public static readonly DiagnosticDescriptor InvalidAutoNumberPattern = Create("KEEL032",
        "Invalid auto-number pattern",
        "[AutoNumber] pattern of '{0}.{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor InvalidAutoNumberMember = Create("KEEL033",
        "Invalid auto-number member",
        "[AutoNumber] member '{0}.{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor InvalidImport = Create("KEEL034",
        "Invalid import declaration",
        "Invalid import declaration on '{0}': {1}");

    public static readonly DiagnosticDescriptor InvalidHierarchy = Create("KEEL035",
        "Invalid hierarchy",
        "Invalid [Hierarchy] on '{0}': {1}");

    public static readonly DiagnosticDescriptor InvalidTrendChart = Create("KEEL038",
        "Invalid trend chart",
        "Invalid trend chart declaration on '{0}': {1}");
    public static readonly DiagnosticDescriptor InvalidUserReference = Create("KEEL039",
        "Invalid user reference",
        "[UserReference] member '{0}.{1}' is invalid: {2}");
    public static readonly DiagnosticDescriptor InvalidMemberFormat = Create("KEEL040",
        "Invalid member format",
        "[Member(Format)] of '{0}.{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor InvalidKanban = Create("KEEL042",
        "Invalid kanban board",
        "Invalid [Kanban] declaration on '{0}': {1}");
    public static readonly DiagnosticDescriptor InvalidDataSource = Create("KEEL043",
        "Invalid reference data source",
        "[Reference(DataSourceCriteria)] of '{0}.{1}' is invalid: {2}");

    public static readonly DiagnosticDescriptor InvalidAttachments = Create("KEEL044",
        "Invalid attachments declaration",
        "Invalid [Attachments] declaration on '{0}': {1}");
    public static readonly DiagnosticDescriptor InvalidAlarm = Create("KEEL045",
        "Invalid alarm rule",
        "Invalid [Alarm] declaration on '{0}': {1}");

    public static readonly DiagnosticDescriptor InvalidRelationName = Create("KEEL046",
        "Invalid relation name",
        "Relation name '{2}' on '{0}.{1}' is invalid: use 1-64 letters, digits or underscores, starting with a letter");
    public static readonly DiagnosticDescriptor DuplicateRelationName = Create("KEEL047",
        "Duplicate relation name",
        "Relation name '{1}' is used twice on '{0}' ({2})");
    public static readonly DiagnosticDescriptor InvalidTransitiveRelation = Create("KEEL048",
        "Transitive relation is not a self relation",
        "Relation '{0}.{1}' is Transitive but connects '{0}' to '{2}': only relations of an entity to itself can be transitive");
    public static readonly DiagnosticDescriptor InvalidRelation = Create("KEEL049",
        "Invalid relation declaration",
        "Invalid relation declaration on '{0}.{1}': {2}");
    public static readonly DiagnosticDescriptor InvalidSemanticId = Create("KEEL050",
        "Invalid semantic id",
        "Semantic id '{0}' on '{1}' is invalid: {2}");
    public static readonly DiagnosticDescriptor UnknownVocabularyPrefix = Create("KEEL051",
        "Unknown vocabulary prefix",
        "Semantic id '{0}' on '{1}' uses the undeclared prefix '{2}': declare it with [assembly: KeelVocabulary(\"{2}\", \"https://...\")] or write the full IRI");
    public static readonly DiagnosticDescriptor DuplicateSemanticId = Create("KEEL052",
        "Duplicate semantic id",
        "Semantic id '{0}' is used more than once on '{1}' ({2})");
    public static readonly DiagnosticDescriptor InvalidSemanticDeclaration = Create("KEEL053",
        "Invalid semantic declaration",
        "Invalid semantic declaration on '{0}': {1}");

    public static readonly DiagnosticDescriptor NoImplementingEntity = Create("KEEL064",
        "No entity implements the interface target",
        "'{0}' targets '{1}', which no [Entity] of this module implements or derives from: nothing would run");
    public static readonly DiagnosticDescriptor InvalidInterfaceTarget = Create("KEEL065",
        "Invalid interface logic or actions target",
        "'{0}' targets '{1}': {2}");
    public static readonly DiagnosticDescriptor AmbiguousExpandedAction = Create("KEEL066",
        "Ambiguous expanded action",
        "Action id '{0}' (from '{1}') is declared more than once for that entity ({2}): rename one of the methods");
    public static readonly DiagnosticDescriptor InvalidAppAction = Create("KEEL067",
        "Invalid app action",
        "App action '{0}' is invalid: {1}");

    public static readonly DiagnosticDescriptor InvalidTimeSeries = Create("KEEL057",
        "Invalid time series",
        "Invalid time series '{0}.{1}': {2}");
    public static readonly DiagnosticDescriptor InvalidTimeSeriesRollup = Create("KEEL058",
        "Invalid time series rollup",
        "Invalid time series rollup '{0}.{1}': {2}");
    public static readonly DiagnosticDescriptor DuplicateTimeSeriesName = Create("KEEL059",
        "Invalid time series name",
        "Time series name '{1}' on '{0}' {2}");

    public static readonly DiagnosticDescriptor InvalidBusinessZonePath = Create("KEEL071",
        "Invalid business zone path",
        "Invalid business zone of '{0}': {1}");
    public static readonly DiagnosticDescriptor NotATimeZone = Create("KEEL072",
        "Business zone target is not a time zone",
        "Business zone of '{0}': {1}");
    public static readonly DiagnosticDescriptor BusinessZoneCycle = Create("KEEL073",
        "Business zone path has a cycle",
        "Business zone of '{0}' has a cycle: {1}");
    public static readonly DiagnosticDescriptor AmbiguousBusinessZone = Create("KEEL074",
        "Ambiguous business zone",
        "Business zone of '{0}' is ambiguous: {1}; declare it with [BusinessZone(\"..\")]");

    public static readonly DiagnosticDescriptor InvalidCurrencyMember = Create("KEEL078",
        "Invalid currency member",
        "[Currency] of '{0}.{1}' is invalid: {2}");
    public static readonly DiagnosticDescriptor InvalidCurrencyTarget = Create("KEEL079",
        "Invalid money member",
        "[Currency] on '{0}.{1}' is invalid: {2}");
    public static readonly DiagnosticDescriptor InvalidUnitConversion = Create("KEEL080",
        "Invalid unit conversion",
        "[Member(ConvertUnits)] of '{0}.{1}' is invalid: {2}");

    private static readonly DiagnosticDescriptor[] All =
    [
        NotPartial, UnsupportedType, MissingKey, ReferenceNotGuid, InvalidTimeMember, InvalidIdentifier, MissingModule,
        DuplicateColumn, InvalidReferenceTarget, InvalidRolesMethod, UnknownMember, ModuleCycle, MissingDependency,
        InvalidEntityDeclaration, DuplicateModule, InvalidLogic, InvalidAction, InvalidParametersObject, InvalidCalculated,
        InvalidUnique, InvalidCriteria, InvalidCollection, InvalidDeleteBehavior, UnsupportedBaseClass,
        InvalidAppearance, InvalidEntityViews, InvalidAudit, InvalidTranslationFile, InvalidFileMember,
        InvalidStateMachine, InvalidAutoNumberPattern, InvalidAutoNumberMember, InvalidImport,
        InvalidHierarchy,
        InvalidTrendChart,
        InvalidUserReference,
        InvalidMemberFormat,
        InvalidKanban,
        InvalidDataSource,
        InvalidAttachments,
        InvalidAlarm,
        InvalidRelationName,
        DuplicateRelationName,
        InvalidTransitiveRelation,
        InvalidRelation,
        InvalidSemanticId, UnknownVocabularyPrefix, DuplicateSemanticId, InvalidSemanticDeclaration,
        InvalidTimeSeries, InvalidTimeSeriesRollup, DuplicateTimeSeriesName,
        NoImplementingEntity, InvalidInterfaceTarget, AmbiguousExpandedAction, InvalidAppAction,
        InvalidBusinessZonePath, NotATimeZone, BusinessZoneCycle, AmbiguousBusinessZone,
        InvalidCurrencyMember, InvalidCurrencyTarget, InvalidUnitConversion,
    ];

    public static DiagnosticDescriptor Get(string id)
    {
        foreach (var d in All)
            if (d.Id == id) return d;
        throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown Keel diagnostic id.");
    }

    private static DiagnosticDescriptor Create(string id, string title, string message) =>
        new(id, title, message, Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}

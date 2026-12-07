using Keel.Generators.Common;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Keel.Generators.Entities;

/// <summary>Transform of the [Entity]/[Telemetry] pipelines: class symbol → <see cref="ParsedEntity"/>. Never returns symbols.</summary>
internal static class EntityParser
{
    private static readonly string[] DisplayCandidates = ["Name", "Title", "Code"];

    public static ParsedEntity Parse(GeneratorAttributeSyntaxContext ctx, bool telemetry, CancellationToken ct) =>
        Parse(ctx, telemetry ? ModelKind.Telemetry : ModelKind.Entity, ct);

    public static ParsedEntity Parse(GeneratorAttributeSyntaxContext ctx, ModelKind kind, CancellationToken ct)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol type || ctx.TargetNode is not ClassDeclarationSyntax syntax)
            return ParsedEntity.Skip;
        var telemetry = kind == ModelKind.Telemetry;
        var parameters = kind == ModelKind.Parameters;
        // A class carrying both attributes is reported once, by the [Entity] pipeline.
        if (telemetry && type.HasAttribute(KnownNames.EntityAttribute))
            return ParsedEntity.Skip;
        if (parameters && (type.HasAttribute(KnownNames.EntityAttribute) || type.HasAttribute(KnownNames.TelemetryAttribute)))
        {
            return Fail([DiagnosticInfo.Create(KeelDiagnostics.InvalidParametersObject, LocationInfo.From(syntax.Identifier.GetLocation()),
                type.Name, "it cannot also be an [Entity] or [Telemetry] class")], null);
        }

        var location = LocationInfo.From(syntax.Identifier.GetLocation());
        var diagnostics = new List<DiagnosticInfo>();
        ValidateDeclaration(type, syntax, kind, location, diagnostics);
        if (diagnostics.Count > 0) return Fail(diagnostics, location);

        var attribute = ctx.Attributes[0];
        var members = ParseMembers(type, kind, diagnostics, out var explicitKey, ct);
        foreach (var p in type.GetMembers().OfType<IPropertySymbol>())
            if (!MemberParser.IsMapped(p) && p.HasAttribute(KnownNames.AutoNumberAttribute))
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAutoNumberMember, LocationInfo.From(p) ?? location, type.Name, p.Name,
                    "only stored public get/set properties can be auto-numbered (not calculated, get-only or non-public ones)"));
        var calculated = LogicParser.ParseCalculated(type, kind, members, diagnostics);
        var rules = LogicParser.ParseRules(type, kind, members, diagnostics);
        var audited = type.FindAttribute(KnownNames.AuditedAttribute);
        if (audited is not null && kind != ModelKind.Entity)
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAudit, location, type.Name,
                "[Audited] applies to stored entities only (not telemetry or parameters objects)"));
        if (kind != ModelKind.Entity) ImportParser.RejectNonEntity(type, members, location, diagnostics);
        if (kind != ModelKind.Entity) HierarchyParser.RejectNonEntity(type, location, diagnostics);
        if (parameters) BusinessZoneParser.Parse(type, kind, members, location, diagnostics);
        if (parameters) TrendChartParser.Parse(type, kind, members, -1, location, diagnostics);
        MemberFormatParser.Validate(type, members, location, diagnostics);
        if (kind != ModelKind.Entity) KanbanParser.Parse(type, kind, members, location, diagnostics);
        if (parameters) AlarmParser.Parse(type, kind, members, -1, location, diagnostics);
        DataSourceParser.Parse(type, kind, members, location, diagnostics);
        var semantic = SemanticParser.Apply(type, kind, members, location, diagnostics);
        MemberCurrencyParser.Apply(type, members, location, diagnostics);
        if (kind != ModelKind.Entity) AttachmentsParser.Parse(type, kind, location, diagnostics);
        if (diagnostics.Count > 0) return Fail(diagnostics, location);
        if (parameters)
            return Parameters(type, attribute, members, location, diagnostics);

        var keyIndex = -1;
        if (!telemetry)
        {
            keyIndex = explicitKey >= 0 ? explicitKey : members.FindIndex(m => m.Name == "Id");
            if (keyIndex < 0 || members[keyIndex].Kind != ClrKind.Guid || members[keyIndex].IsNullable)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.MissingKey, location, type.Name));
                return Fail(diagnostics, location);
            }
            // The key is server-assigned (uuidv7) and never edited from the generic UI/API.
            members[keyIndex] = members[keyIndex] with { IsKey = true, ReadOnly = true, IsRequired = false };
        }

        var timeIndex = -1;
        var orderBy = new List<int>();
        if (telemetry)
        {
            var timeMember = attribute.GetConstructorString(0) ?? "";
            timeIndex = members.FindIndex(m => m.Name == timeMember);
            if (timeIndex < 0 || members[timeIndex].IsNullable
                || members[timeIndex].Kind is not (ClrKind.DateTimeOffset or ClrKind.DateTime))
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidTimeMember, location, type.Name, timeMember));
                return Fail(diagnostics, location);
            }
            foreach (var name in attribute.GetNamedStringArray("OrderBy"))
            {
                var i = members.FindIndex(m => m.Name == name);
                if (i < 0) diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.UnknownMember, location, type.Name, "OrderBy", name));
                else if (!orderBy.Contains(i)) orderBy.Add(i);
            }
            orderBy.Remove(timeIndex);
            orderBy.Add(timeIndex);
        }

        var displayIndex = ResolveDisplay(attribute.GetNamedString("DisplayMember"), members, keyIndex, timeIndex,
            type.Name, location, diagnostics);

        var table = attribute.GetNamedString("Table") ?? Naming.ToSnakeCase(type.Name);
        if (!Naming.IsValidSqlIdentifier(table))
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidIdentifier, location, "Table name", table));
        var schema = telemetry ? null : attribute.GetNamedString("Schema");
        if (schema is not null && !Naming.IsValidSqlIdentifier(schema))
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidIdentifier, location, "Schema name", schema));
        if (!telemetry)
        {
            foreach (var m in members)
            {
                if (m.IsFile && (m.IsKey || m.Index == displayIndex))
                    diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidFileMember, location, type.Name, m.Name,
                        m.IsKey ? "the key cannot be a file" : "the display member cannot be a file"));
                if (!m.Sensitive) continue;
                var why = m.IsKey ? "the key" : m.Index == displayIndex ? "the display member" : m.IsReference ? "a reference" : null;
                if (why is not null)
                    diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidAudit, location, type.Name,
                        $"[Sensitive] cannot mark '{m.Name}', {why} (shown in lookups, captions and references)"));
            }
        }
        var (importable, importKey) = telemetry ? (true, -1) : ImportParser.Parse(type, members, calculated, location, diagnostics);
        var (hierarchyParent, hierarchyDepth) = telemetry ? (-1, 0) : HierarchyParser.Parse(type, members, location, diagnostics);
        var collections = CollectionParser.Parse(type, kind, members, table, calculated, diagnostics);
        RelationParser.Validate(type, members, collections, hierarchyParent, location, diagnostics);
        var appearance = AppearanceParser.Parse(type, kind, members, calculated, collections, diagnostics);
        var trendCharts = TrendChartParser.Parse(type, kind, members, timeIndex, location, diagnostics);
        var kanbans = telemetry ? EquatableArray<KanbanModel>.Empty : KanbanParser.Parse(type, kind, members, location, diagnostics);
        var attachments = AttachmentsParser.Parse(type, telemetry ? ModelKind.Telemetry : kind, location, diagnostics);
        var alarms = AlarmParser.Parse(type, kind, members, timeIndex, location, diagnostics);
        var series = TimeSeriesParser.Parse(type, kind, members, calculated, collections, location, diagnostics);
        var businessZone = BusinessZoneParser.Parse(type, kind, members, location, diagnostics);
        if (diagnostics.Count > 0) return Fail(diagnostics, location);

        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() : "";
        var model = new EntityModel
        {
            Namespace = ns,
            ClassName = type.Name,
            FullName = ns.Length == 0 ? type.Name : ns + "." + type.Name,
            IsTelemetry = telemetry,
            SchemaOverride = schema,
            Table = table,
            Caption = attribute.GetNamedString("Caption") ?? Naming.ToWords(type.Name),
            NavigationGroup = attribute.TryGetNamedArgument("NavigationGroup", out var nav)
                ? nav.Value as string
                : telemetry ? "Telemetry" : "Default",
            Members = members.ToEquatableArray(),
            KeyIndex = keyIndex,
            DisplayIndex = displayIndex,
            TimeIndex = timeIndex,
            OrderBy = orderBy.ToEquatableArray(),
            TtlDays = telemetry ? Math.Max(0, attribute.GetNamedInt("TtlDays", 0)) : 0,
            RenamedFrom = type.FindAttributes(KnownNames.RenamedFromAttribute)
                .Select(a => a.GetConstructorString(0)).Where(s => s is not null).Select(s => s!).ToEquatableArray(),
            Calculated = calculated.ToEquatableArray(),
            UniqueKeys = LogicParser.UniqueKeys(members).ToEquatableArray(),
            Rules = rules.ToEquatableArray(),
            Collections = collections.ToEquatableArray(),
            Appearance = appearance.ToEquatableArray(),
            Audit = audited is null ? 0 : (audited.ConstructorArguments.Length == 1 && audited.ConstructorArguments[0].Value is false) ? 2 : 1,
            Importable = importable,
            ImportKeyIndex = importKey,
            HierarchyParentIndex = hierarchyParent,
            HierarchyMaxDepth = hierarchyDepth,
            TrendCharts = trendCharts,
            Kanbans = kanbans,
            Attachments = attachments,
            Alarms = alarms,
            Semantic = semantic,
            Series = series,
            BusinessZone = businessZone,
        };
        return new ParsedEntity(model, EquatableArray<DiagnosticInfo>.Empty, location);
    }

    /// <summary>A [ParametersObject]: plain typed members, no key, no table.</summary>
    private static ParsedEntity Parameters(INamedTypeSymbol type, AttributeData attribute, List<MemberModel> members, LocationInfo? location,
        List<DiagnosticInfo> diagnostics)
    {
        if (members.Count == 0)
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidParametersObject, location, type.Name, "it declares no public get/set properties"));
        foreach (var m in members)
        {
            if (m.IsReference || m.UniqueGroup is not null)
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidParametersObject, location, type.Name,
                    $"member '{m.Name}' uses [Reference] or [Unique], which apply to stored entities only"));
        }
        if (diagnostics.Count > 0) return Fail(diagnostics, location);
        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() : "";
        var model = new EntityModel
        {
            Namespace = ns,
            ClassName = type.Name,
            FullName = ns.Length == 0 ? type.Name : ns + "." + type.Name,
            IsParameters = true,
            Table = Naming.ToSnakeCase(type.Name),
            Caption = attribute.GetNamedString("Caption") ?? Naming.ToWords(type.Name),
            NavigationGroup = null,
            Members = members.Select(m => m with { IsKey = false }).ToEquatableArray(),
            KeyIndex = -1,
            DisplayIndex = 0,
        };
        return new ParsedEntity(model, EquatableArray<DiagnosticInfo>.Empty, location);
    }

    private static void ValidateDeclaration(INamedTypeSymbol type, ClassDeclarationSyntax syntax, ModelKind kind,
        LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        if (kind == ModelKind.Entity && type.HasAttribute(KnownNames.TelemetryAttribute))
            Invalid("it cannot be both [Entity] and [Telemetry]");
        if (type.ContainingType is not null) Invalid("it must be a top-level (non-nested) class");
        if (type.IsGenericType) Invalid("it must not be generic");
        if (type.IsStatic || type.IsAbstract) Invalid("it must not be static or abstract (use [EntityBase] for an abstract base class with shared members)");
        if (type.HasAttribute(KnownNames.EntityBaseAttribute)) Invalid("it cannot also be an [EntityBase] class");
        if (TypeHierarchy.UnsupportedBase(type) is { } unsupported)
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.UnsupportedBaseClass, location, type.Name,
                unsupported.Base.ToDisplayString(), unsupported.Reason));
        if (!syntax.Modifiers.Any(SyntaxKind.PartialKeyword))
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.NotPartial, location, type.Name,
                kind switch { ModelKind.Telemetry => "Telemetry", ModelKind.Parameters => "ParametersObject", _ => "Entity" }));

        void Invalid(string reason) =>
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidEntityDeclaration, location, type.Name, reason));
    }

    private static List<MemberModel> ParseMembers(INamedTypeSymbol type, ModelKind kind, List<DiagnosticInfo> diagnostics, out int explicitKey,
        CancellationToken ct)
    {
        explicitKey = -1;
        var members = new List<MemberModel>();
        var columns = new Dictionary<string, string?>(StringComparer.Ordinal) { [KnownNames.TenantColumn] = null };
        // Base ([EntityBase]) members first, then the class's own, so inherited columns get the same descriptors/DDL/IO.
        foreach (var property in TypeHierarchy.Mapped(type))
        {
            ct.ThrowIfCancellationRequested();
            if (!SymbolEqualityComparer.Default.Equals(property.ContainingType, type)
                && property.SetMethod!.DeclaredAccessibility == Accessibility.Private)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.UnsupportedBaseClass, LocationInfo.From(property) ?? LocationInfo.From(type),
                    type.Name, property.ContainingType.ToDisplayString(),
                    $"declares mapped member '{property.Name}' with a private setter; the derived entity cannot materialize it (use a public, protected or init setter)"));
                continue;
            }

            var member = MemberParser.Parse(property, members.Count, type, kind, diagnostics, out var isKey);
            if (member is null) continue;
            if (columns.TryGetValue(member.Column, out var owner))
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.DuplicateColumn, LocationInfo.From(property), type.Name,
                    member.Name, member.Column, owner is null ? " by the implicit tenant column" : $" by member '{owner}'"));
                continue;
            }
            columns[member.Column] = member.Name;
            if (isKey && explicitKey < 0) explicitKey = members.Count;
            members.Add(member);
        }
        return members;
    }

    private static int ResolveDisplay(string? displayMember, List<MemberModel> members, int keyIndex, int timeIndex,
        string className, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        if (displayMember is not null)
        {
            var i = members.FindIndex(m => m.Name == displayMember);
            if (i < 0) diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.UnknownMember, location, className, "DisplayMember", displayMember));
            return Math.Max(i, 0);
        }
        foreach (var candidate in DisplayCandidates)
        {
            var i = members.FindIndex(m => m.Name == candidate && m.Kind == ClrKind.String);
            if (i >= 0) return i;
        }
        if (keyIndex >= 0) return keyIndex;
        return timeIndex >= 0 ? timeIndex : 0;
    }

    private static ParsedEntity Fail(List<DiagnosticInfo> diagnostics, LocationInfo? location) =>
        new(null, diagnostics.ToEquatableArray(), location);
}

using Keel.Generators.Common;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Entities;

/// <summary>Emits the partial class: constants, <c>Fields</c>, the descriptor and (via <see cref="AccessorEmitter"/>) Read/Write.</summary>
internal static class EntityEmitter
{
    private const string Md = "global::Keel.Metadata.";

    public static string Emit(EntityModel model)
    {
        var w = new SourceBuilder().Header();
        if (model.Namespace.Length > 0) w.Line($"namespace {model.Namespace};").Line();

        w.Line($"partial class {model.ClassName} : global::Keel.Data.IKeelEntity<{model.GlobalName}>");
        w.Open();
        w.Line("/// <summary>Stable entity id (<c>{Module}.{Entity}</c>).</summary>");
        w.Line($"public const string EntityId = {Literal(model.Id)};");
        w.Line();
        EmitFields(w, model);
        w.Line();
        if (!model.IsParameters && !model.Members.Any(m => m.Name == "Views") && !model.Calculated.Any(c => c.Name == "Views"))
        {
            EmitViewIds(w, model);
            w.Line();
        }
        if (!model.Collections.IsEmpty)
        {
            EmitCollectionHandles(w, model);
            w.Line();
        }
        EmitDescriptor(w, model);
        w.Line();
        AccessorEmitter.Emit(w, model);
        w.Close();
        return w.ToString();
    }

    private static void EmitFields(SourceBuilder w, EntityModel model)
    {
        w.Line("/// <summary>Member names for criteria, permissions and queries.</summary>");
        w.Line("public static class Fields");
        w.Open();
        foreach (var m in model.Members)
            w.Line($"public const string {m.Name} = {Literal(m.Name)};");
        w.Close();
    }

    private static void EmitViewIds(SourceBuilder w, EntityModel model)
    {
        w.Line("/// <summary>Ids of the default views (<c>{Module}.{Entity}.{Kind}</c>) for view diffs, saved views and UI overrides.</summary>");
        w.Line("public static class Views");
        w.Open();
        w.Line($"public const string ListView = {Literal(model.Id + ".ListView")};");
        w.Line($"public const string DetailView = {Literal(model.Id + ".DetailView")};");
        w.Line($"public const string LookupListView = {Literal(model.Id + ".LookupListView")};");
        w.Close();
    }

    private static string KindName(int kind) => kind switch { 1 => "Aggregated", 2 => "ManyToMany", _ => "OneToMany" };

    private static string ElementId(EntityModel model, CollectionModel c) => (c.ElementModule ?? model.Module) + "." + c.ElementClass;

    private static void EmitCollectionHandles(SourceBuilder w, EntityModel model)
    {
        w.Line("/// <summary>Typed handles of the collections ([Collection] / [ManyToMany]) for sessions, criteria and roles.</summary>");
        w.Line("public static class Collections");
        w.Open();
        foreach (var c in model.Collections)
        {
            w.Line($"public static readonly {Md}CollectionHandle<{model.GlobalName}, {c.ElementType}> {c.Name} =");
            w.Line($"    new(EntityId, {Literal(c.Name)}, {Literal(ElementId(model, c))}, {Md}CollectionKind.{KindName(c.Kind)}, {Literal(c.Inverse)});");
        }
        w.Close();
    }

    private static void EmitDescriptor(SourceBuilder w, EntityModel model)
    {
        w.Line("/// <summary>Compile-time generated metadata.</summary>");
        w.Line($"public static {Md}EntityDescriptor Descriptor {{ get; }} = new {Md}EntityDescriptor");
        w.Open();
        w.Line("Id = EntityId,");
        w.Line($"Name = {Literal(model.ClassName)},");
        w.Line($"Module = {Literal(model.Module)},");
        w.Line($"Schema = {Literal(model.Schema)},");
        w.Line($"Table = {Literal(model.Table)},");
        w.Line($"Caption = {Literal(model.Caption)},");
        w.Line($"Kind = {Md}EntityKind.{(model.IsTelemetry ? "Telemetry" : model.IsParameters ? "Parameters" : "Entity")},");
        w.Line($"KeyIndex = {Literal(model.KeyIndex)},");
        w.Line($"DisplayIndex = {Literal(model.DisplayIndex)},");
        w.Line($"NavigationGroup = {Literal(model.NavigationGroup)},");
        if (model.IsTelemetry)
        {
            w.Line($"TimeIndex = {Literal(model.TimeIndex)},");
            w.Line($"OrderBy = [{string.Join(", ", model.OrderBy.Select(Literal))}],");
            w.Line($"TtlDays = {Literal(model.TtlDays)},");
        }
        if (model.Audit != 0) w.Line($"Audit = {Md}AuditMode.{(model.Audit == 1 ? "On" : "Off")},");
        if (!model.Importable) w.Line("Importable = false,");
        if (model.ImportKeyIndex >= 0) w.Line($"ImportKeyIndex = {Literal(model.ImportKeyIndex)},");
        if (model.HierarchyParentIndex >= 0)
            w.Line($"Hierarchy = new {Md}HierarchyDescriptor {{ ParentIndex = {Literal(model.HierarchyParentIndex)}, MaxDepth = {Literal(model.HierarchyMaxDepth)} }},");
        if (!model.TrendCharts.IsEmpty) TrendChartParser.Emit(w, model);
        if (!model.Kanbans.IsEmpty) KanbanParser.Emit(w, model);
        if (model.Attachments is { } attachments) AttachmentsParser.Emit(w, attachments);
        if (!model.Alarms.IsEmpty) AlarmParser.Emit(w, model);
        if (!model.Series.IsEmpty) TimeSeriesParser.Emit(w, model);
        if (model.BusinessZone is { } zone) BusinessZoneParser.Emit(w, model, zone);
        if (!model.RenamedFrom.IsEmpty) w.Line($"RenamedFrom = [{string.Join(", ", model.RenamedFrom.Select(s => Literal(s)))}],");
        if (model.Semantic is { } semantic) w.Line($"Semantic = {SemanticEmitter.Descriptor(semantic)},");
        w.Line($"ClrType = {Literal(model.FullName)},");
        w.Line($"Type = new global::Keel.Data.EntityType<{model.GlobalName}>(),");
        w.Line("Members =");
        w.Open("[");
        foreach (var m in model.Members) EmitMember(w, model, m);
        w.Close("],");
        if (!model.Calculated.IsEmpty)
        {
            w.Line("Calculated =");
            w.Open("[");
            foreach (var c in model.Calculated) EmitCalculated(w, model, c);
            w.Close("],");
        }
        if (!model.UniqueKeys.IsEmpty)
        {
            w.Line("UniqueKeys =");
            w.Open("[");
            foreach (var u in model.UniqueKeys)
                w.Line($"new {Md}UniqueKeyDescriptor {{ Name = {Literal(u.Name)}, Members = [{string.Join(", ", u.Members.Select(x => Literal(x)))}], Message = {Literal(u.Message)} }},");
            w.Close("],");
        }
        if (!model.Rules.IsEmpty)
        {
            w.Line("Rules =");
            w.Open("[");
            for (var i = 0; i < model.Rules.Count; i++)
            {
                var r = model.Rules[i];
                w.Line($"new {Md}RuleDescriptor {{ Id = {Literal(model.Id + ".Rule" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))}, " +
                    $"Criteria = {Literal(r.Criteria)}, Message = {Literal(r.Message)}, Context = (global::Keel.RuleContext){Literal(r.Context)}, Member = {Literal(r.Member)} }},");
            }
            w.Close("],");
        }
        if (!model.Collections.IsEmpty)
        {
            w.Line("Collections =");
            w.Open("[");
            foreach (var c in model.Collections)
            {
                w.Line($"new {Md}CollectionDescriptor");
                w.Open();
                w.Line($"Id = {Literal(model.Id + "." + c.Name)},");
                w.Line($"Name = {Literal(c.Name)},");
                w.Line($"Caption = {Literal(c.Caption)},");
                w.Line($"Kind = {Md}CollectionKind.{KindName(c.Kind)},");
                w.Line($"ElementEntityId = {Literal(ElementId(model, c))},");
                if (c.Inverse is not null) w.Line($"InverseMember = {Literal(c.Inverse)},");
                if (c.LinkTable is not null)
                    w.Line($"Link = new {Md}LinkTableDescriptor {{ Schema = {Literal(model.Schema)}, Table = {Literal(c.LinkTable)}, " +
                        $"OwnerColumn = {Literal(c.OwnerColumn)}, TargetColumn = {Literal(c.TargetColumn)} }},");
                w.Line($"Order = {Literal(c.Order)},");
                RelationParser.Emit(w, c.Relation);
                w.Close("},");
            }
            w.Close("],");
        }
        if (!model.Appearance.IsEmpty)
        {
            w.Line("Appearance =");
            w.Open("[");
            foreach (var a in model.Appearance) EmitAppearance(w, model, a);
            w.Close("],");
        }
        w.Close("};");
    }

    private static void EmitAppearance(SourceBuilder w, EntityModel entity, AppearanceModel a)
    {
        w.Line($"new {Md}AppearanceRuleDescriptor");
        w.Open();
        w.Line($"Id = {Literal(entity.Id + ".Appearance." + a.Name)},");
        w.Line($"Name = {Literal(a.Name)},");
        if (a.Criteria is not null) w.Line($"Criteria = {Literal(a.Criteria)},");
        w.Line($"Targets = [{string.Join(", ", a.Targets.Select(t => Literal(t)))}],");
        if (a.Context != 3) w.Line($"Context = (global::Keel.AppearanceContext){Literal(a.Context)},");
        if (a.Priority != 0) w.Line($"Priority = {Literal(a.Priority)},");
        if (a.Visible is { } visible) w.Line($"Visible = {Literal(visible)},");
        if (a.Enabled is { } enabled) w.Line($"Enabled = {Literal(enabled)},");
        if (a.BackColor is not null) w.Line($"BackColor = {Literal(a.BackColor)},");
        if (a.FontColor is not null) w.Line($"FontColor = {Literal(a.FontColor)},");
        if (a.Bold is { } bold) w.Line($"Bold = {Literal(bold)},");
        if (a.Italic is { } italic) w.Line($"Italic = {Literal(italic)},");
        if (a.Strikethrough is { } strike) w.Line($"Strikethrough = {Literal(strike)},");
        w.Close("},");
    }

    private static void EmitCalculated(SourceBuilder w, EntityModel entity, CalculatedModel c)
    {
        w.Line($"new {Md}CalculatedMemberDescriptor");
        w.Open();
        w.Line($"Id = {Literal(entity.Id + "." + c.Name)},");
        w.Line($"Name = {Literal(c.Name)},");
        w.Line($"Index = {Literal(c.Index)},");
        w.Line($"DataType = {Md}DataType.{DataTypeOf(c.Kind)},");
        w.Line($"Caption = {Literal(c.Caption)},");
        if (c.IsNullable) w.Line("IsNullable = true,");
        w.Line($"DependsOn = [{string.Join(", ", c.DependsOn.Select(d => Literal(d)))}],");
        w.Line($"Order = {Literal(c.Order)},");
        if (c.Scale is { } scale) w.Line($"Scale = {Literal(scale)},");
        if (!c.EnumValues.IsEmpty)
        {
            w.Line("EnumValues =");
            w.Open("[");
            foreach (var e in c.EnumValues)
                w.Line($"new {Md}EnumValue({Literal(e.Name)}, {Literal(e.Value)}, {Literal(e.Caption)}),");
            w.Close("],");
        }
        w.Line($"ClrType = {Literal(c.ClrTypeDisplay)},");
        w.Close("},");
    }

    private static void EmitMember(SourceBuilder w, EntityModel entity, MemberModel m)
    {
        w.Line($"new {Md}MemberDescriptor");
        w.Open();
        w.Line($"Id = {Literal(entity.Id + "." + m.Name)},");
        w.Line($"Name = {Literal(m.Name)},");
        w.Line($"Column = {Literal(m.Column)},");
        w.Line($"Index = {Literal(m.Index)},");
        w.Line($"DataType = {Md}DataType.{DataTypeOf(m.Kind)},");
        w.Line($"Caption = {Literal(m.Caption)},");
        if (m.IsKey) w.Line("IsKey = true,");
        if (m.IsNullable) w.Line("IsNullable = true,");
        if (m.IsRequired) w.Line("IsRequired = true,");
        if (m.MaxLength is { } max) w.Line($"MaxLength = {Literal(max)},");
        if (m.Precision is { } precision) w.Line($"Precision = {Literal(precision)},");
        if (m.Scale is { } scale) w.Line($"Scale = {Literal(scale)},");
        if (m.RangeMin is { } min) w.Line($"RangeMin = {Literal(min)},");
        if (m.RangeMax is { } rmax) w.Line($"RangeMax = {Literal(rmax)},");
        if (!m.Filterable) w.Line("Filterable = false,");
        if (!m.Sortable) w.Line("Sortable = false,");
        if (!m.Groupable) w.Line("Groupable = false,");
        if (m.ReadOnly) w.Line("ReadOnly = true,");
        if (m.Hidden) w.Line("Hidden = true,");
        if (m.LowCardinality) w.Line("LowCardinality = true,");
        w.Line($"Order = {Literal(m.Order)},");
        if (m.EditorAlias is not null) w.Line($"EditorAlias = {Literal(m.EditorAlias)},");
        if (m.TimeZone) w.Line("TimeZone = true,");
        if (m.WorkCalendar) w.Line("WorkCalendar = true,");
        if (m.Unit is not null) w.Line($"Unit = {Literal(m.Unit)},");
        if (m.Format is not null) w.Line($"Format = {Literal(m.Format)},");
        if (m.CurrencyMember is not null) w.Line($"CurrencyMember = {Literal(m.CurrencyMember)},");
        if (m.ConvertUnits) w.Line("ConvertUnits = true,");
        if (m.IsReference) w.Line($"ReferenceEntityId = {Literal((m.ReferenceModule ?? entity.Module) + "." + m.ReferenceClass)},");
        if (m.Audit != 0) w.Line($"Audit = {Md}MemberAudit.{(m.Audit == 1 ? "ChangeOnly" : "None")},");
        if (m.Sensitive) w.Line("Sensitive = true,");
        if (!m.Importable) w.Line("Importable = false,");
        if (m.IsFile)
        {
            var accept = m.FileAccept.IsEmpty ? "" : $"Accept = [{string.Join(", ", m.FileAccept.Select(s => Literal(s)))}], ";
            w.Line($"File = new {Md}FileMemberDescriptor {{ MaxBytes = {m.FileMaxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)}L, {accept}Image = {(m.FileImage ? "true" : "false")} }},");
        }
        if (m.DataSourceCriteria is not null)
        {
            w.Line($"DataSourceCriteria = {Literal(m.DataSourceCriteria)},");
            if (!m.DataSourceParameters.IsEmpty) w.Line($"DataSourceParameters = [{string.Join(", ", m.DataSourceParameters.Select(s => Literal(s)))}],");
        }
        if (m.OnDelete != 0) w.Line($"OnDelete = global::Keel.DeleteBehavior.{(m.OnDelete == 1 ? "SetNull" : "Cascade")},");
        if (m.IsAutoNumber) EmitAutoNumber(w, entity, m);
        SemanticEmitter.EmitMember(w, m);
        if (!m.EnumValues.IsEmpty)
        {
            w.Line("EnumValues =");
            w.Open("[");
            foreach (var e in m.EnumValues)
                w.Line($"new {Md}EnumValue({Literal(e.Name)}, {Literal(e.Value)}, {Literal(e.Caption)}){SemanticEmitter.EnumValueInit(e)},");
            w.Close("],");
        }
        if (!m.RenamedFrom.IsEmpty) w.Line($"RenamedFrom = [{string.Join(", ", m.RenamedFrom.Select(s => Literal(s)))}],");
        RelationParser.Emit(w, m.Relation);
        w.Line($"ClrType = {Literal(m.ClrTypeDisplay)},");
        w.Close("},");
    }

    /// <summary>The [AutoNumber] descriptor with a typed assignment (no reflection): string members get the formatted text, integer
    /// members the counter (checked into int).</summary>
    private static void EmitAutoNumber(SourceBuilder w, EntityModel entity, MemberModel m)
    {
        var value = m.Kind switch
        {
            ClrKind.String => "(string)v",
            ClrKind.Int32 => "checked((int)(long)v)",
            _ => "(long)v",
        };
        w.Line($"AutoNumber = new {Md}AutoNumberDescriptor");
        w.Open();
        if (m.AutoNumberPattern is not null) w.Line($"Pattern = {Literal(m.AutoNumberPattern)},");
        if (m.AutoNumberScope is not null) w.Line($"Scope = {Literal(m.AutoNumberScope)},");
        if (m.AutoNumberWhen == 1) w.Line($"When = global::Keel.AutoNumberWhen.OnTransition, Transition = {Literal(m.AutoNumberTransition)},");
        w.Line($"Assign = static (o, v) => (({entity.GlobalName})o).{m.Name} = {value},");
        w.Close("},");
    }

    internal static string DataTypeOf(ClrKind kind) => kind switch
    {
        ClrKind.String => "String",
        ClrKind.Int32 => "Int32",
        ClrKind.Int64 => "Int64",
        ClrKind.Decimal => "Decimal",
        ClrKind.Double => "Double",
        ClrKind.Boolean => "Boolean",
        ClrKind.Guid => "Guid",
        ClrKind.DateTimeOffset or ClrKind.DateTime => "DateTime",
        ClrKind.DateOnly => "Date",
        ClrKind.Enum => "Enum",
        ClrKind.Json => "Json",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}

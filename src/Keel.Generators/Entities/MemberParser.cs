using System.Globalization;
using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>Turns one property symbol into a <see cref="MemberModel"/> (or diagnostics).</summary>
internal static class MemberParser
{
    /// <summary>Mapped members: public instance non-indexer properties with a getter and a setter/init (any setter accessibility).</summary>
    public static bool IsMapped(IPropertySymbol p) =>
        !p.IsStatic && !p.IsIndexer && !p.IsImplicitlyDeclared
        && p.DeclaredAccessibility == Accessibility.Public
        && p.GetMethod is not null && p.SetMethod is not null;

    public static MemberModel? Parse(IPropertySymbol p, int index, INamedTypeSymbol owner, ModelKind modelKind, List<DiagnosticInfo> diagnostics,
        out bool explicitKey)
    {
        var className = owner.Name;
        var telemetry = modelKind == ModelKind.Telemetry;
        explicitKey = p.HasAttribute(KnownNames.KeyAttribute);
        var location = LocationInfo.From(p);
        var declared = p.Type;
        var isNullableValue = declared is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        var type = isNullableValue ? ((INamedTypeSymbol)declared).TypeArguments[0] : declared;

        if (!TryGetKind(type, out var kind))
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.UnsupportedType, location, className, p.Name, declared.ToDisplayString()));
            return null;
        }

        // NRT: only an explicitly non-annotated reference type is non-nullable (oblivious contexts count as nullable).
        var isNullable = isNullableValue || (type.IsReferenceType && p.NullableAnnotation != NullableAnnotation.NotAnnotated);

        var member = p.FindAttribute(KnownNames.MemberAttribute);
        var (isReference, refModule, refClass, refOk) = ParseReference(p, owner.ContainingAssembly, kind, className, telemetry, location, diagnostics);
        if (!refOk) return null;
        var onDelete = isReference ? OnDelete(p) : 0;
        if (onDelete == 1 && !isNullableValue)
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidDeleteBehavior, location, className, p.Name,
                "OnDelete = DeleteBehavior.SetNull requires a nullable member (Guid?)"));
            return null;
        }

        var file = ParseFile(p, kind, isReference, className, modelKind, location, diagnostics, out var fileOk);
        if (!fileOk) return null;
        var userReference = p.HasAttribute(KnownNames.UserReferenceAttribute);
        if (userReference)
        {
            var why = kind != ClrKind.Guid ? "the member must be a Guid or Guid?"
                : isReference ? "it cannot also be a [Reference<T>] (users are not entities)"
                : file is not null ? "it cannot also be a [File]"
                : explicitKey || p.Name == "Id" ? "the key cannot be a user reference"
                : null;
            if (why is not null)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidUserReference, location, className, p.Name, why));
                return null;
            }
        }
        var timeZone = p.HasAttribute(KnownNames.TimeZoneAttribute);
        var workCalendar = p.HasAttribute(KnownNames.WorkCalendarAttribute);
        if (timeZone || workCalendar)
        {
            var label = timeZone ? "[TimeZone]" : "[WorkCalendar]";
            var why = kind != ClrKind.String ? $"{label} member '{p.Name}' must be a string"
                : timeZone && workCalendar ? $"member '{p.Name}' cannot be both [TimeZone] and [WorkCalendar]"
                : modelKind != ModelKind.Entity ? $"{label} applies to stored entity members (not telemetry or parameters objects)"
                : null;
            if (why is not null)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.NotATimeZone, location, className, why));
                return null;
            }
        }
        var maxLength = ParseMaxLength(p);
        var auto = AutoNumberParser.Parse(p, kind, isNullable, isReference, file is not null,
            explicitKey || (p.Name == "Id" && kind == ClrKind.Guid), className, modelKind, maxLength, location, diagnostics, out var autoOk);
        if (!autoOk) return null;

        var column = member?.GetNamedString("Column") ?? Naming.ToSnakeCase(p.Name);
        if (!Naming.IsValidSqlIdentifier(column))
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidIdentifier, location, "Column name", column));
            return null;
        }

        var (uniqueGroup, uniqueMessage) = ParseUnique(p, kind, className, modelKind, location, diagnostics);

        var captionSource = (isReference || userReference) && p.Name.Length > 2 && p.Name.EndsWith("Id", StringComparison.Ordinal)
            ? p.Name.Substring(0, p.Name.Length - 2)
            : p.Name;
        var explicitOrder = member?.GetNamedInt("Order", int.MaxValue) ?? int.MaxValue;
        var (rangeMin, rangeMax) = ParseRange(p);
        var sensitive = p.HasAttribute(KnownNames.SensitiveAttribute);
        var audit = !(member?.GetNamedBool("Audit", true) ?? true) ? 2 : sensitive ? 1 : 0;

        return new MemberModel
        {
            Name = p.Name,
            IsInitOnly = p.SetMethod?.IsInitOnly == true,
            Column = column,
            Index = index,
            Kind = kind,
            TypeName = type.GlobalName(),
            ClrTypeDisplay = declared.WithNullableAnnotation(isNullable && !isNullableValue ? NullableAnnotation.Annotated : NullableAnnotation.NotAnnotated)
                .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat
                    .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted)
                    .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier)),
            IsNullable = isNullable,
            IsRequired = p.HasAttribute(KnownNames.RequiredAttribute)
                || (!isNullable && (kind == ClrKind.String || isReference)),
            MaxLength = maxLength,
            Precision = kind == ClrKind.Decimal ? KnownNames.DefaultDecimalPrecision : null,
            Scale = kind == ClrKind.Decimal ? KnownNames.DefaultDecimalScale : null,
            RangeMin = rangeMin,
            RangeMax = rangeMax,
            Filterable = member?.GetNamedBool("Filterable", true) ?? true,
            Sortable = member?.GetNamedBool("Sortable", true) ?? true,
            Groupable = member?.GetNamedBool("Groupable", true) ?? true,
            // An auto-numbered member is assigned by the server: read-only for clients (and owned by the numbering at runtime).
            ReadOnly = auto is not null || (member?.GetNamedBool("ReadOnly", false) ?? false),
            Hidden = member?.GetNamedBool("Hidden", false) ?? false,
            LowCardinality = member?.GetNamedBool("LowCardinality", false) ?? false,
            Order = explicitOrder == int.MaxValue ? index : explicitOrder,
            EditorAlias = member?.GetNamedString("EditorAlias")
                ?? (userReference ? "user" : timeZone ? "timeZone" : workCalendar ? "workCalendar"
                    : file is null ? null : file.Value.Image ? "image" : "file"),
            TimeZone = timeZone,
            WorkCalendar = workCalendar,
            Unit = member?.GetNamedString("Unit"),
            Format = member?.GetNamedString("Format"),
            CurrencyMember = p.FindAttribute(KnownNames.CurrencyAttribute) is { } currency ? currency.GetConstructorString(0) ?? "" : null,
            ConvertUnits = member?.GetNamedBool("ConvertUnits", false) ?? false,
            Caption = member?.GetNamedString("Caption") ?? Naming.ToWords(captionSource),
            IsReference = isReference,
            ReferenceModule = refModule,
            ReferenceClass = refClass,
            OnDelete = onDelete,
            DataSourceCriteria = isReference ? ReferenceNamedString(p, "DataSourceCriteria") : null,
            EnumValues = kind == ClrKind.Enum ? ParseEnumValues((INamedTypeSymbol)type) : EquatableArray<EnumValueModel>.Empty,
            RenamedFrom = p.FindAttributes(KnownNames.RenamedFromAttribute)
                .Select(a => a.GetConstructorString(0)).Where(s => s is not null).Select(s => s!).ToEquatableArray(),
            UniqueGroup = uniqueGroup,
            UniqueMessage = uniqueMessage,
            Audit = audit,
            Sensitive = sensitive,
            IsFile = file is not null,
            FileMaxBytes = file?.MaxBytes ?? 0,
            FileAccept = file?.Accept ?? EquatableArray<string>.Empty,
            FileImage = file?.Image ?? false,
            IsAutoNumber = auto is not null,
            AutoNumberPattern = auto?.Pattern,
            AutoNumberScope = auto?.Scope,
            AutoNumberWhen = auto?.When ?? 0,
            AutoNumberTransition = auto?.Transition,
            Importable = ImportParser.MemberImportable(p),
            Relation = isReference ? RelationParser.ForReference(p) : null,
        };
    }

    /// <summary>
    /// [File]: a <c>Guid</c>/<c>Guid?</c> stored-entity member that is not a reference; MaxBytes ≥ 0; Accept entries are
    /// <c>type/subtype</c> or <c>.ext</c> (never SVG or HTML, which are script-capable). Key / display member checks are in the entity parser.
    /// </summary>
    private static (long MaxBytes, EquatableArray<string> Accept, bool Image)? ParseFile(IPropertySymbol p, ClrKind kind, bool isReference,
        string className, ModelKind modelKind, LocationInfo? location, List<DiagnosticInfo> diagnostics, out bool ok)
    {
        ok = true;
        var a = p.FindAttribute(KnownNames.FileAttribute);
        if (a is null) return null;
        string? why = null;
        if (modelKind != ModelKind.Entity) why = "[File] applies to stored [Entity] members only";
        else if (kind != ClrKind.Guid) why = "the member must be Guid or Guid?";
        else if (isReference) why = "a member cannot be both [Reference] and [File]";
        var maxBytes = a.TryGetNamedArgument("MaxBytes", out var mb) && mb.Value is { } v ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : 0L;
        if (why is null && maxBytes < 0) why = "MaxBytes must not be negative";
        var accept = new List<string>();
        foreach (var raw in (a.GetNamedString("Accept") ?? "").Split(';'))
        {
            var entry = raw.Trim().ToLowerInvariant();
            if (entry.Length == 0) continue;
            if (!IsAcceptEntry(entry)) { why ??= $"Accept entry '{entry}' is not a content type (type/subtype) or an extension (.ext)"; continue; }
            if (entry is "image/svg+xml" or ".svg" or "text/html" or ".html" or ".htm") { why ??= $"Accept entry '{entry}' is script-capable and not allowed"; continue; }
            if (!accept.Contains(entry)) accept.Add(entry);
        }
        if (why is not null)
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidFileMember, location, className, p.Name, why));
            ok = false;
            return null;
        }
        return (maxBytes, accept.ToEquatableArray(), a.GetNamedBool("Image", false));
    }

    internal static bool IsAcceptEntry(string entry)
    {
        static bool Token(string s) => s.Length > 0 && s.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '+' or '.' or '_');
        if (entry[0] == '.') return entry.Length > 1 && entry.Length <= 16 && Token(entry.Substring(1));
        var slash = entry.IndexOf('/');
        return slash > 0 && entry.Length <= 100 && Token(entry.Substring(0, slash)) && Token(entry.Substring(slash + 1));
    }

    private static (string? Group, string? Message) ParseUnique(IPropertySymbol p, ClrKind kind, string className, ModelKind modelKind,
        LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        var unique = p.FindAttribute(KnownNames.UniqueAttribute);
        if (unique is null) return (null, null);
        string? reason = modelKind switch
        {
            ModelKind.Telemetry => "telemetry (ClickHouse) has no unique keys",
            ModelKind.Parameters => null, // reported by the parameters object check
            _ => kind == ClrKind.Json ? "jsonb members cannot be unique" : null,
        };
        if (reason is not null)
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidUnique, location, className, p.Name, reason));
            return (null, null);
        }
        var group = unique.GetNamedString("Group");
        if (group is not null && !Naming.IsValidCSharpIdentifier(group))
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidUnique, location, className, p.Name, $"group '{group}' is not an identifier"));
            return (null, null);
        }
        return (group ?? "", unique.GetNamedString("Message"));
    }

    internal static bool TryGetKind(ITypeSymbol type, out ClrKind kind)
    {
        kind = type.SpecialType switch
        {
            SpecialType.System_String => ClrKind.String,
            SpecialType.System_Int32 => ClrKind.Int32,
            SpecialType.System_Int64 => ClrKind.Int64,
            SpecialType.System_Decimal => ClrKind.Decimal,
            SpecialType.System_Double => ClrKind.Double,
            SpecialType.System_Boolean => ClrKind.Boolean,
            SpecialType.System_DateTime => ClrKind.DateTime,
            _ => (ClrKind)255,
        };
        if ((byte)kind != 255) return true;

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum } e)
        {
            kind = ClrKind.Enum;
            return e.EnumUnderlyingType?.SpecialType == SpecialType.System_Int32;
        }

        switch (type.ToDisplayString())
        {
            case KnownNames.Guid: kind = ClrKind.Guid; return true;
            case KnownNames.DateTimeOffset: kind = ClrKind.DateTimeOffset; return true;
            case KnownNames.DateOnly: kind = ClrKind.DateOnly; return true;
            case KnownNames.JsonElement: kind = ClrKind.Json; return true;
            default: return false;
        }
    }

    private static (bool IsReference, string? Module, string? Class, bool Ok) ParseReference(
        IPropertySymbol p, IAssemblySymbol ownerAssembly, ClrKind kind, string className, bool telemetry, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        AttributeData? reference = null;
        foreach (var a in p.GetAttributes())
        {
            if (a.AttributeClass is { IsGenericType: true } c && c.OriginalDefinition.ToDisplayString() == KnownNames.ReferenceAttributeDefinition)
                reference = a;
        }
        if (reference is null) return (false, null, null, true);

        if (kind != ClrKind.Guid)
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.ReferenceNotGuid, location, className, p.Name));
            return (true, null, null, false);
        }

        if (reference.AttributeClass!.TypeArguments[0] is not INamedTypeSymbol target || target.TypeKind == TypeKind.Error)
            return (true, null, null, false); // the compiler already reports the bad type argument

        // Telemetry is stored in ClickHouse, which has no copy of the PostgreSQL tables a reference would join.
        if (telemetry)
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidReferenceTarget, location, className, p.Name,
                target.FullName(), "cannot be referenced from a [Telemetry] class (telemetry is stored in ClickHouse and cannot join entity tables); use a plain Guid member"));
            return (true, null, null, false);
        }

        if (!target.HasAttribute(KnownNames.EntityAttribute))
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidReferenceTarget, location, className, p.Name,
                target.FullName(), "is not an [Entity] class"));
            return (true, null, null, false);
        }

        if (SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, ownerAssembly))
            return (true, null, target.Name, true);

        var module = target.ContainingAssembly.GetModuleName();
        if (module is null)
        {
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidReferenceTarget, location, className, p.Name,
                target.FullName(), "is declared in an assembly without [assembly: KeelModule]"));
            return (true, null, null, false);
        }
        return (true, module, target.Name, true);
    }

    /// <summary>The OnDelete named argument of the member's [Reference&lt;T&gt;] (0 Restrict, 1 SetNull, 2 Cascade).</summary>
    internal static int OnDelete(IPropertySymbol p)
    {
        foreach (var a in p.GetAttributes())
        {
            if (a.AttributeClass is not { IsGenericType: true } c || c.OriginalDefinition.ToDisplayString() != KnownNames.ReferenceAttributeDefinition) continue;
            return a.TryGetNamedArgument("OnDelete", out var v) && v.Value is { } value ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : 0;
        }
        return 0;
    }

    /// <summary>A string named argument of the member's [Reference&lt;T&gt;], or null.</summary>
    internal static string? ReferenceNamedString(IPropertySymbol p, string name)
    {
        foreach (var a in p.GetAttributes())
            if (a.AttributeClass is { IsGenericType: true } c && c.OriginalDefinition.ToDisplayString() == KnownNames.ReferenceAttributeDefinition)
                return a.GetNamedString(name);
        return null;
    }

    /// <summary>The target type of the member's [Reference&lt;T&gt;], or null.</summary>
    internal static INamedTypeSymbol? ReferenceTarget(IPropertySymbol p)
    {
        foreach (var a in p.GetAttributes())
            if (a.AttributeClass is { IsGenericType: true } c && c.OriginalDefinition.ToDisplayString() == KnownNames.ReferenceAttributeDefinition)
                return c.TypeArguments[0] as INamedTypeSymbol;
        return null;
    }

    private static int? ParseMaxLength(IPropertySymbol p)
    {
        foreach (var name in new[] { KnownNames.MaxLengthAttribute, KnownNames.StringLengthAttribute })
        {
            var a = p.FindAttribute(name);
            if (a is { ConstructorArguments.Length: > 0 } && a.ConstructorArguments[0].Value is int length && length > 0)
                return length;
        }
        return null;
    }

    private static (double? Min, double? Max) ParseRange(IPropertySymbol p)
    {
        var a = p.FindAttribute(KnownNames.RangeAttribute);
        if (a is null) return (null, null);
        var args = a.ConstructorArguments;
        return args.Length switch
        {
            2 => (ToDouble(args[0].Value), ToDouble(args[1].Value)),
            3 => (ToDouble(args[1].Value), ToDouble(args[2].Value)),
            _ => (null, null),
        };
    }

    private static double? ToDouble(object? value) => value switch
    {
        int i => i,
        double d => d,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null,
    };

    internal static EquatableArray<EnumValueModel> ParseEnumValues(INamedTypeSymbol enumType)
    {
        var values = new List<EnumValueModel>();
        foreach (var field in enumType.GetMembers().OfType<IFieldSymbol>())
        {
            if (!field.HasConstantValue || field.ConstantValue is null) continue;
            var caption = field.FindAttribute(KnownNames.CaptionAttribute)?.GetConstructorString(0) ?? Naming.ToWords(field.Name);
            values.Add(new EnumValueModel(field.Name, Convert.ToInt64(field.ConstantValue, CultureInfo.InvariantCulture), caption));
        }
        return values.ToEquatableArray();
    }
}

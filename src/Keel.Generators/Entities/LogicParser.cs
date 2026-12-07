using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>Class-level logic metadata of an entity: [Calculated] members, [Unique] keys and [RuleCriteria] rules.</summary>
internal static class LogicParser
{
    public static List<CalculatedModel> ParseCalculated(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members,
        List<DiagnosticInfo> diagnostics)
    {
        var result = new List<CalculatedModel>();
        foreach (var p in TypeHierarchy.Properties(type, static _ => true))
        {
            if (p.FindAttribute(KnownNames.CalculatedAttribute) is not { } attribute) continue;
            var location = LocationInfo.From(p);
            void Fail(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidCalculated, location, type.Name, p.Name, reason));
            if (kind != ModelKind.Entity) { Fail("calculated members are supported on [Entity] classes only"); continue; }
            if (p.IsStatic || p.IsIndexer || p.DeclaredAccessibility != Accessibility.Public || p.GetMethod is null)
            {
                Fail("it must be a public instance property with a getter");
                continue;
            }
            if (p.SetMethod is not null) { Fail("it must be get-only (a setter would make it a stored member)"); continue; }
            var declared = p.Type;
            var isNullableValue = declared is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            var clr = isNullableValue ? ((INamedTypeSymbol)declared).TypeArguments[0] : declared;
            if (!MemberParser.TryGetKind(clr, out var clrKind) || clrKind == ClrKind.Json)
            {
                Fail($"type '{declared.ToDisplayString()}' is not supported");
                continue;
            }
            var dependsOn = attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Kind == TypedConstantKind.Array
                ? attribute.ConstructorArguments[0].Values.Select(v => v.Value as string).ToList()
                : [];
            if (dependsOn.Count == 0) { Fail("DependsOn must name at least one persistent member"); continue; }
            var unknown = dependsOn.FirstOrDefault(d => d is null || !members.Any(m => m.Name == d));
            if (dependsOn.Any(d => d is null || !members.Any(m => m.Name == d)))
            {
                Fail($"DependsOn refers to unknown persistent member '{unknown}'");
                continue;
            }
            var isNullable = isNullableValue || (clr.IsReferenceType && p.NullableAnnotation != NullableAnnotation.NotAnnotated);
            var order = attribute.GetNamedInt("Order", int.MaxValue);
            result.Add(new CalculatedModel
            {
                Name = p.Name,
                Index = result.Count,
                Kind = clrKind,
                TypeName = clr.GlobalName(),
                ClrTypeDisplay = declared.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat
                    .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted)),
                IsNullable = isNullable,
                Caption = attribute.GetNamedString("Caption") ?? Naming.ToWords(p.Name),
                Order = order == int.MaxValue ? members.Count + result.Count : order,
                Scale = clrKind == ClrKind.Decimal ? KnownNames.DefaultDecimalScale : null,
                DependsOn = dependsOn.Select(d => d!).ToEquatableArray(),
                EnumValues = clrKind == ClrKind.Enum ? MemberParser.ParseEnumValues((INamedTypeSymbol)clr) : EquatableArray<EnumValueModel>.Empty,
            });
        }
        return result;
    }

    public static List<RuleModel> ParseRules(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members, List<DiagnosticInfo> diagnostics)
    {
        var result = new List<RuleModel>();
        var fields = FieldsOf(type);
        foreach (var a in type.FindAttributes(KnownNames.RuleCriteriaAttribute))
        {
            var location = LocationInfo.From(a) ?? LocationInfo.From(type);
            var criteria = a.GetConstructorString(0) ?? "";
            if (kind != ModelKind.Entity)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidCriteria, location, "[RuleCriteria]", type.Name,
                    "rules are supported on [Entity] classes only"));
                continue;
            }
            if (CriteriaCheck.Validate(criteria, fields) is { } error)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidCriteria, location, "[RuleCriteria]", type.Name, error));
                continue;
            }
            var member = a.GetNamedString("Member");
            if (member is not null && !members.Any(m => m.Name == member))
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidCriteria, location, "[RuleCriteria]", type.Name,
                    $"Member '{member}' is not a persistent member"));
                continue;
            }
            var context = a.TryGetNamedArgument("Context", out var c) && c.Value is byte b ? b : 0;
            var message = a.GetNamedString("Message") ?? $"The rule {criteria} is not satisfied.";
            result.Add(new RuleModel(criteria, message, context, member));
        }
        return result;
    }

    /// <summary>Single-member keys first (declaration order), then composite groups in order of their first member.</summary>
    public static List<UniqueKeyModel> UniqueKeys(List<MemberModel> members)
    {
        var keys = new List<UniqueKeyModel>();
        var groups = new List<string>();
        foreach (var m in members)
        {
            if (m.UniqueGroup is null) continue;
            if (m.UniqueGroup.Length == 0)
                keys.Add(new UniqueKeyModel(m.Name, new EquatableArray<string>([m.Name]), m.UniqueMessage));
            else if (!groups.Contains(m.UniqueGroup))
                groups.Add(m.UniqueGroup);
        }
        foreach (var g in groups)
        {
            var groupMembers = members.Where(m => m.UniqueGroup == g).ToList();
            keys.Add(new UniqueKeyModel(g, groupMembers.Select(m => m.Name).ToEquatableArray(),
                groupMembers.Select(m => m.UniqueMessage).FirstOrDefault(x => x is not null)));
        }
        return keys;
    }

    /// <summary>Resolves criteria field paths of <paramref name="type"/>: a mapped member or one reference hop ("Category.Code").</summary>
    public static Func<string, bool> FieldsOf(INamedTypeSymbol type)
    {
        var mapped = TypeHierarchy.Mapped(type);
        return path =>
        {
            var dot = path.IndexOf('.');
            if (dot < 0) return mapped.Any(p => p.Name == path);
            var root = path.Substring(0, dot);
            var leaf = path.Substring(dot + 1);
            if (leaf.IndexOf('.') >= 0) return false;
            foreach (var p in mapped)
            {
                var referenceName = p.Name.Length > 2 && p.Name.EndsWith("Id", StringComparison.Ordinal) ? p.Name.Substring(0, p.Name.Length - 2) : p.Name;
                if (referenceName != root) continue;
                foreach (var a in p.GetAttributes())
                {
                    if (a.AttributeClass is { IsGenericType: true } c && c.OriginalDefinition.ToDisplayString() == KnownNames.ReferenceAttributeDefinition
                        && c.TypeArguments[0] is INamedTypeSymbol target)
                        return TypeHierarchy.FindMapped(target, leaf) is not null;
                }
            }
            return false;
        };
    }
}

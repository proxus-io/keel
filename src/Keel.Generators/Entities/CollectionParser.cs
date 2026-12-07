using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>
/// Class-level [Collection&lt;T&gt;] and [ManyToMany&lt;T&gt;] of an entity → <see cref="CollectionModel"/>s (KEEL022 on error). The inverse
/// reference of a one-to-many collection is validated against the element's symbols (also across module assemblies): it must exist, be a
/// [Reference] to this entity, be used by one collection only and, for aggregated collections, cascade deletes.
/// </summary>
internal static class CollectionParser
{
    public static List<CollectionModel> Parse(INamedTypeSymbol type, ModelKind kind, List<MemberModel> members, string table,
        List<CalculatedModel> calculated, List<DiagnosticInfo> diagnostics)
    {
        var result = new List<CollectionModel>();
        foreach (var a in type.GetAttributes())
        {
            if (a.AttributeClass is not { IsGenericType: true } c) continue;
            var definition = c.OriginalDefinition.ToDisplayString();
            var manyToMany = definition == KnownNames.ManyToManyAttributeDefinition;
            if (!manyToMany && definition != KnownNames.CollectionAttributeDefinition) continue;
            if (c.TypeArguments[0] is not INamedTypeSymbol element || element.TypeKind == TypeKind.Error) continue;

            var location = LocationInfo.From(a) ?? LocationInfo.From(type);
            var name = a.GetNamedString("Name") ?? Plural(element.Name);
            void Fail(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidCollection, location, type.Name, name, reason));

            if (kind != ModelKind.Entity) { Fail("collections are supported on [Entity] classes only"); continue; }
            if (!Naming.IsValidCSharpIdentifier(name)) { Fail($"the name '{name}' is not an identifier"); continue; }
            if (result.Exists(r => r.Name == name) || members.Exists(m => m.Name == name) || calculated.Exists(m => m.Name == name))
            {
                Fail($"the name '{name}' is already used by another member or collection of '{type.Name}'");
                continue;
            }
            if (element.HasAttribute(KnownNames.TelemetryAttribute))
            {
                Fail($"'{element.Name}' is [Telemetry]: telemetry is stored in ClickHouse and cannot take part in PostgreSQL associations");
                continue;
            }
            if (!element.HasAttribute(KnownNames.EntityAttribute)) { Fail($"'{element.Name}' is not an [Entity] class"); continue; }

            string? elementModule = null;
            if (!SymbolEqualityComparer.Default.Equals(element.ContainingAssembly, type.ContainingAssembly))
            {
                elementModule = element.ContainingAssembly.GetModuleName();
                if (elementModule is null) { Fail($"'{element.Name}' is declared in an assembly without [assembly: KeelModule]"); continue; }
            }

            var caption = a.GetNamedString("Caption") ?? Naming.ToWords(name);
            var order = a.GetNamedInt("Order", int.MaxValue);
            var model = new CollectionModel
            {
                Name = name,
                Caption = caption,
                ElementModule = elementModule,
                ElementClass = element.Name,
                ElementType = element.GlobalName(),
                Order = order == int.MaxValue ? result.Count : order,
            };

            if (manyToMany)
            {
                var elementTable = element.FindAttribute(KnownNames.EntityAttribute)?.GetNamedString("Table") ?? Naming.ToSnakeCase(element.Name);
                var link = a.GetNamedString("Table") ?? table + "_" + elementTable;
                if (!Naming.IsValidSqlIdentifier(link)) { Fail($"link table name '{link}' is not a valid SQL identifier"); continue; }
                var ownerColumn = table + "_id";
                var targetColumn = SymbolEqualityComparer.Default.Equals(element, type) ? Naming.ToSnakeCase(name) + "_id" : elementTable + "_id";
                if (!Naming.IsValidSqlIdentifier(ownerColumn) || !Naming.IsValidSqlIdentifier(targetColumn) || ownerColumn == targetColumn)
                {
                    Fail($"cannot derive distinct link columns ('{ownerColumn}', '{targetColumn}')");
                    continue;
                }
                result.Add(model with { Kind = 2, LinkTable = link, OwnerColumn = ownerColumn, TargetColumn = targetColumn, Relation = RelationParser.Read(a) });
                continue;
            }

            var inverse = a.GetConstructorString(0) ?? "";
            var aggregated = a.GetNamedBool("Aggregated", false);
            var property = TypeHierarchy.FindMapped(element, inverse);
            if (property is null)
            {
                Fail($"the inverse member '{inverse}' does not exist on '{element.Name}' (declare [Reference<{type.Name}>] public Guid {type.Name}Id {{ get; set; }} there)");
                continue;
            }
            var target = MemberParser.ReferenceTarget(property);
            if (target is null) { Fail($"the inverse member '{element.Name}.{inverse}' is not a [Reference<{type.Name}>]"); continue; }
            if (!SymbolEqualityComparer.Default.Equals(target, type))
            {
                Fail($"the inverse member '{element.Name}.{inverse}' references '{target.Name}', not '{type.Name}'");
                continue;
            }
            if (result.Exists(r => r.Kind != 2 && r.ElementType == model.ElementType && r.Inverse == inverse))
            {
                Fail($"the inverse member '{element.Name}.{inverse}' is already used by another collection (ambiguous association)");
                continue;
            }
            if (aggregated && MemberParser.OnDelete(property) != 2)
            {
                Fail($"aggregated parts are deleted with their owner: declare [Reference<{type.Name}>(OnDelete = DeleteBehavior.Cascade)] on '{element.Name}.{inverse}'");
                continue;
            }
            result.Add(model with { Kind = aggregated ? 1 : 0, Inverse = inverse });
        }
        return result;
    }

    /// <summary>Simple English plural of a class name (StockMovement → StockMovements, Category → Categories, Box → Boxes).</summary>
    public static string Plural(string name)
    {
        if (name.Length > 1 && name.EndsWith("y", StringComparison.Ordinal) && "aeiou".IndexOf(name[name.Length - 2]) < 0)
            return name.Substring(0, name.Length - 1) + "ies";
        if (name.EndsWith("s", StringComparison.Ordinal) || name.EndsWith("x", StringComparison.Ordinal)
            || name.EndsWith("ch", StringComparison.Ordinal) || name.EndsWith("sh", StringComparison.Ordinal))
            return name + "es";
        return name + "s";
    }
}

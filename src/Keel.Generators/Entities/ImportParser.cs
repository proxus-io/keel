using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>
/// <c>[Importable]</c> / <c>[ImportKey]</c> (CSV/XLSX import). Problems are KEEL034 "Invalid import declaration":
/// <list type="number">
/// <item>either attribute on a telemetry class or a [ParametersObject];</item>
/// <item><c>[ImportKey("X")]</c> where X is not a stored member (calculated members are named as such);</item>
/// <item>X is a [File], [Sensitive], or not of type string, int, long or Guid;</item>
/// <item>X is neither the key nor a member with a single-member [Unique] (no Group): a row must match at most one object;</item>
/// <item><c>[Importable(false)]</c> on the class together with <c>[ImportKey]</c>;</item>
/// <item><c>[Importable(false)]</c> on the <c>[ImportKey]</c> member.</item>
/// </list>
/// </summary>
internal static class ImportParser
{
    /// <summary>False when the property carries <c>[Importable(false)]</c>.</summary>
    public static bool MemberImportable(IPropertySymbol property) =>
        property.FindAttribute(KnownNames.ImportableAttribute) is not { } a || !IsFalse(a);

    /// <summary>Case 1: telemetry classes and parameters objects have no import.</summary>
    public static void RejectNonEntity(INamedTypeSymbol type, List<MemberModel> members, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        var declared = type.HasAttribute(KnownNames.ImportableAttribute) || type.HasAttribute(KnownNames.ImportKeyAttribute)
            || members.Exists(m => !m.Importable);
        if (declared)
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidImport, location, type.Name,
                "[Importable] and [ImportKey] apply to stored entities only (not telemetry or parameters objects)"));
    }

    /// <summary>The entity's import flag and import key member index (-1 = none); reports cases 2–6.</summary>
    public static (bool Importable, int KeyIndex) Parse(INamedTypeSymbol type, List<MemberModel> members, List<CalculatedModel> calculated,
        LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        var importable = type.FindAttribute(KnownNames.ImportableAttribute) is not { } a || !IsFalse(a);
        if (type.FindAttribute(KnownNames.ImportKeyAttribute) is not { } keyAttribute) return (importable, -1);
        var name = keyAttribute.GetConstructorString(0) ?? "";
        void Report(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidImport, location, type.Name, reason));
        if (!importable)
        {
            Report("[Importable(false)] contradicts [ImportKey] (an entity without import has no import key)");
            return (importable, -1);
        }
        var index = members.FindIndex(m => m.Name == name);
        if (index < 0)
        {
            Report(calculated.Exists(c => c.Name == name)
                ? $"[ImportKey] member '{name}' is calculated (not stored)"
                : $"[ImportKey] names '{name}', which is not a stored member");
            return (importable, -1);
        }
        var m = members[index];
        if (m.IsFile || m.Sensitive)
        {
            Report($"[ImportKey] member '{name}' cannot be a {(m.IsFile ? "[File]" : "[Sensitive]")} member");
            return (importable, -1);
        }
        if (m.Kind is not (ClrKind.String or ClrKind.Int32 or ClrKind.Int64 or ClrKind.Guid))
        {
            Report($"[ImportKey] member '{name}' must be of type string, int, long or Guid");
            return (importable, -1);
        }
        if (!m.IsKey && m.UniqueGroup != "")
        {
            Report($"a row must match at most one object; add [Unique] to {name} (a single-member key without Group)");
            return (importable, -1);
        }
        if (!m.Importable)
        {
            Report($"[ImportKey] member '{name}' is marked [Importable(false)]");
            return (importable, -1);
        }
        return (importable, index);
    }

    private static bool IsFalse(AttributeData attribute) =>
        attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is false;
}

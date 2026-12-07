using Microsoft.CodeAnalysis;

namespace Keel.Generators.Common;

internal static class SymbolExtensions
{
    public static AttributeData? FindAttribute(this ISymbol symbol, string fullName)
    {
        foreach (var attribute in symbol.GetAttributes())
            if (attribute.AttributeClass?.ToDisplayString() == fullName) return attribute;
        return null;
    }

    public static bool HasAttribute(this ISymbol symbol, string fullName) => symbol.FindAttribute(fullName) is not null;

    public static IEnumerable<AttributeData> FindAttributes(this ISymbol symbol, string fullName) =>
        symbol.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == fullName);

    public static bool TryGetNamedArgument(this AttributeData attribute, string name, out TypedConstant value)
    {
        foreach (var pair in attribute.NamedArguments)
        {
            if (pair.Key == name)
            {
                value = pair.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    public static string? GetNamedString(this AttributeData attribute, string name) =>
        attribute.TryGetNamedArgument(name, out var v) ? v.Value as string : null;

    public static bool GetNamedBool(this AttributeData attribute, string name, bool defaultValue) =>
        attribute.TryGetNamedArgument(name, out var v) && v.Value is bool b ? b : defaultValue;

    public static int GetNamedInt(this AttributeData attribute, string name, int defaultValue) =>
        attribute.TryGetNamedArgument(name, out var v) && v.Value is int i ? i : defaultValue;

    public static string[] GetNamedStringArray(this AttributeData attribute, string name)
    {
        if (!attribute.TryGetNamedArgument(name, out var v) || v.Kind != TypedConstantKind.Array || v.IsNull) return [];
        return [.. v.Values.Select(x => x.Value as string).Where(x => x is not null).Select(x => x!)];
    }

    public static string? GetConstructorString(this AttributeData attribute, int index) =>
        attribute.ConstructorArguments.Length > index ? attribute.ConstructorArguments[index].Value as string : null;

    /// <summary>Reads <c>[assembly: Keel.KeelModule("Name")]</c> from an assembly symbol (source or metadata).</summary>
    public static AttributeData? FindModuleAttribute(this IAssemblySymbol assembly) =>
        assembly.FindAttribute(KnownNames.KeelModuleAttribute);

    public static string? GetModuleName(this IAssemblySymbol assembly) =>
        assembly.FindModuleAttribute()?.GetConstructorString(0);

    public static string FullName(this ITypeSymbol type) =>
        type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted));

    public static string GlobalName(this ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
}

using Keel.Generators.Common;
using Keel.Generators.Entities;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Modules;

internal static class ModuleParser
{
    /// <summary>Reads the assembly's [KeelModule] (symbol-free result).</summary>
    public static ModuleInfo Read(Compilation compilation)
    {
        var rootNamespace = Naming.ToNamespace(compilation.AssemblyName);
        var attribute = compilation.Assembly.FindModuleAttribute();
        if (attribute is null) return new ModuleInfo(null, EquatableArray<string>.Empty, rootNamespace, null);
        return new ModuleInfo(
            attribute.GetConstructorString(0) ?? "",
            attribute.GetNamedStringArray("DependsOn").ToEquatableArray(),
            rootNamespace,
            LocationInfo.From(attribute));
    }

    /// <summary>Validates a [KeelRoles] method. Never returns symbols.</summary>
    public static RoleSourceResult ParseRoles(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        if (ctx.TargetSymbol is not IMethodSymbol method) return new(null, null);
        var display = method.ContainingType.Name + "." + method.Name;
        var compilation = ctx.SemanticModel.Compilation;
        var roleType = compilation.GetTypeByMetadataName(KnownNames.RoleDefinition);
        var enumerable = compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);
        var expected = roleType is null ? null : enumerable.Construct(roleType);

        var ok = method.IsStatic && method.Parameters.Length == 0 && !method.IsGenericMethod
            && method.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal
            && IsReachable(method.ContainingType)
            && expected is not null
            && compilation.ClassifyCommonConversion(method.ReturnType, expected).IsImplicit;
        if (!ok)
        {
            return new(null, DiagnosticInfo.Create(KeelDiagnostics.InvalidRolesMethod, LocationInfo.From(method), display));
        }
        return new(new RoleSource(method.ContainingType.GlobalName(), method.Name), null);
    }

    private static bool IsReachable(INamedTypeSymbol? type)
    {
        for (; type is not null; type = type.ContainingType)
        {
            if (type.IsGenericType) return false;
            if (type.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
                return false;
        }
        return true;
    }
}

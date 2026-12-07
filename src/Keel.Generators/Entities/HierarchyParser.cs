using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Entities;

/// <summary>
/// <c>[Hierarchy(nameof(ParentId), MaxDepth = n)]</c> (tree entities). Problems are KEEL035 "Invalid hierarchy":
/// <list type="number">
/// <item>the attribute on a telemetry class or a [ParametersObject] (trees are stored entities);</item>
/// <item>the parent member is not a stored member of the class;</item>
/// <item>the parent member is not a nullable <c>Guid?</c> with <c>[Reference&lt;TheSameEntity&gt;]</c> (roots have no parent);</item>
/// <item>the parent member is the key;</item>
/// <item><c>MaxDepth</c> outside 1..64;</item>
/// <item>a member maps to the reserved column <c>tree_path</c> (the framework's materialized path).</item>
/// </list>
/// One hierarchy per entity is guaranteed by the attribute (AllowMultiple = false).
/// </summary>
internal static class HierarchyParser
{
    public const string PathColumn = "tree_path";
    private const int MaxAllowedDepth = 64;
    private const int DefaultMaxDepth = 16;

    /// <summary>Case 1 (telemetry / parameters objects).</summary>
    public static void RejectNonEntity(INamedTypeSymbol type, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        if (type.HasAttribute(KnownNames.HierarchyAttribute))
            diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidHierarchy, location, type.Name,
                "[Hierarchy] applies to stored entities only (not telemetry or parameters objects)"));
    }

    /// <summary>The parent member index (-1 = not a tree) and the depth limit; reports cases 2–6.</summary>
    public static (int ParentIndex, int MaxDepth) Parse(INamedTypeSymbol type, List<MemberModel> members, LocationInfo? location,
        List<DiagnosticInfo> diagnostics)
    {
        if (type.FindAttribute(KnownNames.HierarchyAttribute) is not { } attribute) return (-1, 0);
        void Report(string reason) => diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.InvalidHierarchy, location, type.Name, reason));
        var reserved = members.Find(m => m.Column == PathColumn);
        if (reserved is not null)
            Report($"member '{reserved.Name}' maps to column '{PathColumn}', which is reserved for the tree path");
        var maxDepth = attribute.GetNamedInt("MaxDepth", DefaultMaxDepth);
        if (maxDepth is < 1 or > MaxAllowedDepth)
            Report($"MaxDepth must be between 1 and {MaxAllowedDepth} (was {maxDepth})");
        var name = attribute.GetConstructorString(0) ?? "";
        var index = members.FindIndex(m => m.Name == name);
        if (index < 0)
        {
            Report($"the parent member '{name}' is not a stored member (use nameof(ParentId))");
            return (-1, 0);
        }
        var parent = members[index];
        if (parent.IsKey)
            Report($"the parent member '{name}' cannot be the key");
        else if (!parent.IsReference || parent.ReferenceModule is not null || parent.ReferenceClass != type.Name)
            Report($"the parent member '{name}' must be a [Reference<{type.Name}>] to the same entity");
        else if (!parent.IsNullable)
            Report($"the parent member '{name}' must be nullable (Guid?): roots have no parent");
        return (index, maxDepth);
    }
}

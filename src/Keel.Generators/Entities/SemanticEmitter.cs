using Keel.Generators.Common;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Entities;

/// <summary>Emits <c>SemanticDescriptor</c> / <c>QuantityDescriptor</c> initializers (see <see cref="SemanticParser"/>).</summary>
internal static class SemanticEmitter
{
    private const string Md = "global::Keel.Metadata.";

    public static string Descriptor(SemanticModel semantic)
    {
        var also = semantic.Ids.Count > 1
            ? ", Also = [" + string.Join(", ", semantic.Ids.Skip(1).Select(Id)) + "]"
            : "";
        return $"new {Md}SemanticDescriptor {{ Primary = {Id(semantic.Ids[0])}{also} }}";
    }

    private static string Id(SemanticIdModel id) =>
        $"new {Md}SemanticIdDescriptor({Literal(id.Value)}, {Md}SemanticScheme.{SemanticSchemes.Name(id.Scheme)})";

    public static void EmitMember(SourceBuilder w, MemberModel m)
    {
        if (m.Semantic is { } semantic) w.Line($"Semantic = {Descriptor(semantic)},");
        if (m.Quantity is { } q)
        {
            var parts = new List<string>(3);
            if (q.QuantityKind is not null) parts.Add($"QuantityKind = {Literal(q.QuantityKind)}");
            if (q.UnitIri is not null) parts.Add($"UnitIri = {Literal(q.UnitIri)}");
            if (q.Ucum is not null) parts.Add($"Ucum = {Literal(q.Ucum)}");
            w.Line($"Quantity = new {Md}QuantityDescriptor {{ {string.Join(", ", parts)} }},");
        }
    }

    /// <summary><c> { Semantic = ... }</c> after an <c>EnumValue</c> constructor, or empty.</summary>
    public static string EnumValueInit(EnumValueModel value) =>
        value.Semantic is { } semantic ? $" {{ Semantic = {Descriptor(semantic)} }}" : "";
}

using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Ai;

/// <summary>How a filter field is edited (the advanced filter builder's value editors).</summary>
public enum AiFieldKind : byte { Text, Number, Date, DateTime, Enum, Boolean, Reference }

/// <summary>A field a natural-language filter may use, with the operators the advanced filter builder offers for it.</summary>
public sealed record AiFilterField(MemberDescriptor Member, AiFieldKind Kind, IReadOnlyList<string> Operators, EntityDescriptor? Target);

/// <summary>
/// The fields offered to the model for one entity and caller: exactly what the web UI's advanced filter builder offers
/// (<c>filterFields</c> / <c>operatorsFor</c> in keel-react): stored members the caller can read that are filterable, not JSON, and not a
/// plain (non-reference) id; references only when the caller can read the target. Anything else is neither described to the model nor
/// accepted back from it, so a suggestion is always editable in the builder.
/// </summary>
public static class AiFilterFields
{
    /// <summary>Operator names of the structured output (CriteriaJson operators plus the builder's <c>notContains</c> / <c>notIn</c>).</summary>
    public static readonly IReadOnlyList<string> AllOperators =
        ["eq", "ne", "lt", "le", "gt", "ge", "contains", "notContains", "startsWith", "endsWith", "between", "in", "notIn", "isNull", "isNotNull",
            "inPeriod"];

    public static IReadOnlyList<AiFilterField> For(ModelRegistry registry, EntityDescriptor entity, EffectivePermissions permissions)
    {
        var p = permissions.For(entity);
        var list = new List<AiFilterField>();
        if (!p.CanRead) return list;
        foreach (var m in entity.Members)
        {
            if (!p.CanReadMember(m.Index) || !m.Filterable || m.DataType == DataType.Json) continue;
            EntityDescriptor? target = null;
            if (m.ReferenceEntityId is { } targetId)
            {
                target = registry.Find(targetId);
                if (target is null || !permissions.For(target).CanRead) continue;
            }
            else if (m.DataType == DataType.Guid) continue;
            var kind = target is not null ? AiFieldKind.Reference : m.DataType switch
            {
                DataType.String => AiFieldKind.Text,
                DataType.Date => AiFieldKind.Date,
                DataType.DateTime => AiFieldKind.DateTime,
                DataType.Enum => AiFieldKind.Enum,
                DataType.Boolean => AiFieldKind.Boolean,
                _ => AiFieldKind.Number,
            };
            list.Add(new AiFilterField(m, kind, Operators(kind, m.IsNullable), target));
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Member.Name, b.Member.Name));
        return list;
    }

    /// <summary>The builder's operators of a field kind (null tests only for nullable members).</summary>
    public static IReadOnlyList<string> Operators(AiFieldKind kind, bool nullable)
    {
        string[] ops = kind switch
        {
            AiFieldKind.Reference => ["eq", "ne"],
            AiFieldKind.Text => ["contains", "notContains", "startsWith", "endsWith", "eq", "ne"],
            AiFieldKind.Date or AiFieldKind.DateTime => ["eq", "lt", "le", "gt", "ge", "between", "inPeriod"],
            AiFieldKind.Enum => ["in", "notIn"],
            AiFieldKind.Boolean => ["eq"],
            _ => ["eq", "ne", "lt", "le", "gt", "ge", "between"],
        };
        return nullable ? [.. ops, "isNull", "isNotNull"] : ops;
    }

    public static string KindName(AiFieldKind kind) => kind switch
    {
        AiFieldKind.Text => "text",
        AiFieldKind.Number => "number",
        AiFieldKind.Date => "date",
        AiFieldKind.DateTime => "dateTime",
        AiFieldKind.Enum => "enum",
        AiFieldKind.Boolean => "boolean",
        _ => "reference",
    };
}

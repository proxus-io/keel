using System.Globalization;
using System.Text;
using System.Text.Json;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Ai;

/// <summary>A suggested filter: criteria (canonical CriteriaJson, validated for the caller), explanation and warnings.</summary>
public sealed record AiFilterResult(string CriteriaJson, string Explanation, IReadOnlyList<string> Warnings);

/// <summary>
/// Turns the model's structured answer (<see cref="AiFilterSchema"/>) into criteria the caller could have built in the advanced filter
/// builder, then validates it exactly like a client query: the canonical JSON is re-parsed by <see cref="Json.CriteriaJson"/> (format,
/// depth and size limits) and checked by <see cref="CriteriaWalker"/> with the caller's permissions (readable, filterable, operator and
/// operand per type). Nothing else of the answer is used or executed: explanation and warnings are length-capped plain text.
/// A field outside <see cref="AiFilterFields"/>, a value that does not fit its field, or limits exceeded ⇒ 422 <see cref="AiMessageCodes.Invalid"/>;
/// no conditions ⇒ 422 <see cref="AiMessageCodes.NoFilter"/>. Error messages never quote the answer. Relation conditions are accepted only
/// along the offered ends (<see cref="AiFilterRelations"/>) and re-validated like any client relation criteria (traversal, depth, nesting).
/// </summary>
public static class AiFilterOutput
{
    public const int MaxConditions = 50;
    public const int MaxGroups = 10;
    public const int MaxValues = 200;
    public const int MaxExplanationLength = 400;
    public const int MaxWarnings = 8;
    public const int MaxWarningLength = 300;
    /// <summary>The value of a reference condition meaning "the signed-in user" (criteria variable <c>currentUserId</c>).</summary>
    public const string Me = "@me";
    /// <summary>The date operand meaning today in the caller's zone (the <c>today</c> variable: never frozen into a date).</summary>
    public const string Today = "@today";

    public static AiFilterResult Convert(string answer, EntityDescriptor entity, IReadOnlyList<AiFilterField> fields, TextSource text,
        FieldResolver resolver, EffectivePermissions permissions, CriteriaContext context, IReadOnlyList<AiFilterRelation>? relations = null,
        IReadOnlyList<AiFilterSet>? sets = null)
    {
        relations ??= [];
        sets ??= [];
        CriteriaNode criteria;
        string explanation;
        List<string> warnings;
        try
        {
            using var document = JsonDocument.Parse(answer, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw KeelAiException.Invalid();
            var count = 0;
            var parts = Conditions(Property(root, "conditions"), fields, text, ref count);
            parts.AddRange(Relations(Property(root, "relations"), relations, text, ref count, inner: false));
            parts.AddRange(AiFilterSets.Read(Property(root, "sets"), sets, ref count, MaxConditions));
            var groups = Property(root, "groups");
            if (groups.ValueKind == JsonValueKind.Array)
            {
                if (groups.GetArrayLength() > MaxGroups) throw KeelAiException.TooComplex();
                foreach (var g in groups.EnumerateArray())
                {
                    if (g.ValueKind != JsonValueKind.Object) throw KeelAiException.Invalid();
                    var children = Conditions(Property(g, "conditions"), fields, text, ref count);
                    children.AddRange(Relations(Property(g, "relations"), relations, text, ref count, inner: false));
                    if (children.Count == 0) continue;
                    CriteriaNode group = new GroupNode(Match(Property(g, "match")), children);
                    if (Property(g, "negate").ValueKind == JsonValueKind.True) group = new NotNode(group);
                    parts.Add(group);
                }
            }
            else if (groups.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)) throw KeelAiException.Invalid();
            explanation = Clean(Property(root, "explanation"), MaxExplanationLength);
            warnings = [];
            if (Property(root, "warnings") is { ValueKind: JsonValueKind.Array } list)
                foreach (var w in list.EnumerateArray())
                    if (warnings.Count < MaxWarnings && Clean(w, MaxWarningLength) is { Length: > 0 } s) warnings.Add(s);
            if (parts.Count == 0) throw KeelAiException.NoFilter();
            criteria = new GroupNode(Match(Property(root, "match")), parts);
        }
        catch (JsonException)
        {
            throw KeelAiException.Invalid();
        }

        // Same checks as a client-supplied filter: wire format and limits, then fields / operators / operands for the caller.
        try
        {
            var json = Json.CriteriaJson.ToJson(criteria);
            var parsed = Json.CriteriaJson.Parse(json);
            CriteriaWalker.Validate(resolver, entity, parsed, permissions.For(entity), context);
            return new AiFilterResult(json, explanation, warnings);
        }
        catch (KeelQueryException)
        {
            throw KeelAiException.Invalid();
        }
    }

    private static JsonElement Property(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) ? v : default;

    private static GroupOperator Match(JsonElement e) => e.ValueKind == JsonValueKind.String && e.ValueEquals("any") ? GroupOperator.Or : GroupOperator.And;

    private static List<CriteriaNode> Conditions(JsonElement array, IReadOnlyList<AiFilterField> fields, TextSource text, ref int count)
    {
        var list = new List<CriteriaNode>();
        if (array.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return list;
        if (array.ValueKind != JsonValueKind.Array) throw KeelAiException.Invalid();
        foreach (var c in array.EnumerateArray())
        {
            if (++count > MaxConditions) throw KeelAiException.TooComplex();
            list.Add(Condition(c, fields, text));
        }
        return list;
    }

    /// <summary>
    /// Relation conditions: the end must be one of the offered ends (<see cref="AiFilterRelations"/>), its conditions use the related
    /// entity's offered fields; <paramref name="inner"/> = the second level (no further relations). Each relation counts as a condition.
    /// </summary>
    private static List<CriteriaNode> Relations(JsonElement array, IReadOnlyList<AiFilterRelation> offered, TextSource text, ref int count, bool inner)
    {
        var list = new List<CriteriaNode>();
        if (array.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return list;
        if (array.ValueKind != JsonValueKind.Array) throw KeelAiException.Invalid();
        foreach (var r in array.EnumerateArray())
        {
            if (++count > MaxConditions) throw KeelAiException.TooComplex();
            if (r.ValueKind != JsonValueKind.Object || Property(r, "relation") is not { ValueKind: JsonValueKind.String } name
                || AiFilterRelations.Find(offered, name.GetString()!) is not { } relation)
                throw KeelAiException.Invalid();
            var op = Property(r, "op");
            var quantifier = op.ValueKind == JsonValueKind.String && op.ValueEquals("none") ? RelationOperator.None
                : op.ValueKind == JsonValueKind.String && op.ValueEquals("any") ? RelationOperator.Any : throw KeelAiException.Invalid();
            var depth = Property(r, "depth") switch
            {
                { ValueKind: JsonValueKind.Undefined or JsonValueKind.Null } => 1,
                { ValueKind: JsonValueKind.Number } d when d.TryGetInt32(out var n) && n is 1 or 2 => n,
                _ => throw KeelAiException.Invalid(),
            };
            var parts = Conditions(Property(r, "conditions"), relation.Fields, text, ref count);
            var nested = Property(r, "relations");
            if (inner && nested.ValueKind == JsonValueKind.Array && nested.GetArrayLength() > 0) throw KeelAiException.Invalid();
            if (!inner) parts.AddRange(Relations(nested, relation.Relations, text, ref count, inner: true));
            CriteriaNode? where = parts.Count switch { 0 => null, 1 => parts[0], _ => new GroupNode(Match(Property(r, "match")), parts) };
            list.Add(new RelationNode(relation.End.Name, quantifier, where, depth));
        }
        return list;
    }

    private static CriteriaNode Condition(JsonElement c, IReadOnlyList<AiFilterField> fields, TextSource text)
    {
        if (c.ValueKind != JsonValueKind.Object
            || Property(c, "field") is not { ValueKind: JsonValueKind.String } fieldName
            || Property(c, "op") is not { ValueKind: JsonValueKind.String } opName)
            throw KeelAiException.Invalid();
        var name = fieldName.GetString()!;
        var field = fields.FirstOrDefault(f => string.Equals(f.Member.Name, name, StringComparison.Ordinal)) ?? throw KeelAiException.Invalid();
        var m = field.Member;
        var op = opName.GetString()!;
        // Lenient aliases the builder represents differently: enum eq / ne are in / notIn of one value, boolean ne is eq of the opposite.
        if (field.Kind == AiFieldKind.Enum && op is "eq" or "ne") return EnumSet(m, op == "ne", [Property(c, "value")], text);
        if (field.Kind == AiFieldKind.Boolean && op == "ne") return new CompareNode(m.Name, CompareOperator.Eq, Operand.Of(!Bool(Property(c, "value"))));
        if (!field.Operators.Contains(op)) throw KeelAiException.Invalid();
        switch (op)
        {
            case "isNull" or "isNotNull":
                return new NullCheckNode(m.Name, op == "isNull");
            case "in" or "notIn":
                var values = Property(c, "values");
                if (values.ValueKind != JsonValueKind.Array) throw KeelAiException.Invalid();
                return EnumSet(m, op == "notIn", [.. values.EnumerateArray()], text);
            case "between":
                return new BetweenNode(m.Name, Value(field, Property(c, "value")), Value(field, Property(c, "valueTo")));
            case "notContains":
                return new NotNode(new CompareNode(m.Name, CompareOperator.Contains, Value(field, Property(c, "value"))));
            case "inPeriod":
                return Period(m, Property(c, "value"), Property(c, "valueTo"));
        }
        var compare = op switch
        {
            "eq" => CompareOperator.Eq, "ne" => CompareOperator.Ne, "lt" => CompareOperator.Lt, "le" => CompareOperator.Le,
            "gt" => CompareOperator.Gt, "ge" => CompareOperator.Ge, "contains" => CompareOperator.Contains,
            "startsWith" => CompareOperator.StartsWith, "endsWith" => CompareOperator.EndsWith,
            _ => throw KeelAiException.Invalid(),
        };
        return new CompareNode(m.Name, compare, Value(field, Property(c, "value")));
    }

    /// <summary><c>inPeriod</c>: "value" = period token, "valueTo" = days for lastNDays / nextNDays (ignored otherwise).</summary>
    private static PeriodNode Period(MemberDescriptor m, JsonElement value, JsonElement valueTo)
    {
        if (value.ValueKind != JsonValueKind.String || PeriodNode.Parse(value.GetString()!.Trim()) is not { } period) throw KeelAiException.Invalid();
        var days = 0;
        if (PeriodNode.TakesDays(period))
            days = valueTo.ValueKind switch
            {
                JsonValueKind.Number when valueTo.TryGetInt32(out var n) => n,
                JsonValueKind.String when int.TryParse(valueTo.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) => n,
                _ => throw KeelAiException.Invalid(),
            };
        var node = new PeriodNode(m.Name, period, days);
        return node.Problem() is null ? node : throw KeelAiException.Invalid();
    }

    private static CriteriaNode EnumSet(MemberDescriptor m, bool negate, IReadOnlyList<JsonElement> raw, TextSource text)
    {
        if (raw.Count == 0 || raw.Count > MaxValues) throw KeelAiException.Invalid();
        var values = new List<Operand>(raw.Count);
        foreach (var e in raw)
        {
            var v = FindEnumValue(m, e, text) ?? throw KeelAiException.Invalid();
            var operand = Operand.Of(v.Value);
            if (!values.Contains(operand)) values.Add(operand);
        }
        CriteriaNode node = new InNode(m.Name, values);
        return negate ? new NotNode(node) : node;
    }

    private static EnumValue? FindEnumValue(MemberDescriptor m, JsonElement e, TextSource text)
    {
        if (e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var n)) return m.EnumValues.FirstOrDefault(v => v.Value == n);
        if (e.ValueKind != JsonValueKind.String) return null;
        var s = e.GetString()!.Trim();
        return m.EnumValues.FirstOrDefault(v => string.Equals(v.Name, s, StringComparison.Ordinal))
            ?? m.EnumValues.FirstOrDefault(v => string.Equals(v.Name, s, StringComparison.OrdinalIgnoreCase))
            ?? m.EnumValues.FirstOrDefault(v => string.Equals(text.Enum(m.Id, v), s, StringComparison.OrdinalIgnoreCase))
            ?? m.EnumValues.FirstOrDefault(v => string.Equals(v.Caption, s, StringComparison.OrdinalIgnoreCase));
    }

    private static bool Bool(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String when bool.TryParse(e.GetString(), out var b) => b,
        _ => throw KeelAiException.Invalid(),
    };

    /// <summary>The operand of one value, normalized to the field's type (the validator then checks it like any client operand).</summary>
    private static Operand Value(AiFilterField field, JsonElement e)
    {
        switch (field.Kind)
        {
            case AiFieldKind.Reference:
                return e.ValueKind == JsonValueKind.String && e.GetString()!.Trim() == Me ? Operand.Var(CriteriaVariables.CurrentUserId) : throw KeelAiException.Invalid();
            case AiFieldKind.Boolean:
                return Operand.Of(Bool(e));
            case AiFieldKind.Text:
                var s = e.ValueKind switch
                {
                    JsonValueKind.String => e.GetString()!,
                    JsonValueKind.Number => e.GetRawText(),
                    _ => throw KeelAiException.Invalid(),
                };
                return s.Length is > 0 and <= JsonLimits.MaxStringLength ? Operand.Of(s) : throw KeelAiException.Invalid();
            case AiFieldKind.Date or AiFieldKind.DateTime:
                if (e.ValueKind == JsonValueKind.String && e.GetString()!.Trim() == Today) return Operand.Var(CriteriaVariables.Today);
                // Day granularity like the builder: "YYYY-MM-DD" (a date-time is cut to its date).
                if (e.ValueKind == JsonValueKind.String && e.GetString()!.Trim() is { Length: >= 10 } d
                    && DateOnly.TryParseExact(d[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    return Operand.Of(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                throw KeelAiException.Invalid();
            case AiFieldKind.Number:
                var raw = e.ValueKind switch
                {
                    JsonValueKind.Number => e.GetRawText(),
                    JsonValueKind.String => e.GetString()!.Trim(),
                    _ => throw KeelAiException.Invalid(),
                };
                if (raw.Length > JsonLimits.MaxNumberLength || !decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    throw KeelAiException.Invalid();
                var integral = field.Member.DataType is DataType.Int32 or DataType.Int64;
                if (integral && number != decimal.Truncate(number)) throw KeelAiException.Invalid();
                return Operand.Of(integral ? decimal.Truncate(number) : number);
            default:
                throw KeelAiException.Invalid();
        }
    }

    /// <summary>Plain single-line text: control characters dropped, whitespace collapsed, capped.</summary>
    private static string Clean(JsonElement e, int max)
    {
        if (e.ValueKind != JsonValueKind.String) return "";
        var builder = new StringBuilder();
        var space = false;
        foreach (var c in e.GetString()!)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { space = builder.Length > 0; continue; }
            if (space) builder.Append(' ');
            space = false;
            builder.Append(c);
            if (builder.Length >= max) break;
        }
        return builder.Length >= max ? builder.ToString(0, max - 1) + "…" : builder.ToString();
    }
}

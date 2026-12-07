using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Criteria;

namespace Keel.Runtime.Json;

/// <summary>
/// Handwritten (reflection-free) reader/writer for the criteria wire format documented on <see cref="CriteriaNode"/>.
/// Strict: unknown or duplicate properties, mixed node shapes, unknown operators/variables and limit violations
/// (<see cref="JsonLimits"/>) raise <see cref="CriteriaFormatException"/> with a JSONPath-like location.
/// Operands inside <c>values</c>, <c>low</c> and <c>high</c> may be variables written as <c>{"var":"now"}</c>. Relative periods:
/// <c>{"field":"DueOn","op":"inPeriod","period":"thisWeek"}</c>, <c>{"field":"At","op":"inPeriod","period":"lastNDays","days":7}</c>.
/// </summary>
public static partial class CriteriaJson
{
    private sealed class State { public int Nodes; public bool AllowThis; }

    public static CriteriaNode Parse(string json) => Parse(Encoding.UTF8.GetBytes(json));

    public static CriteriaNode Parse(ReadOnlySpan<byte> utf8Json) => Parse(utf8Json, allowThis: false);

    /// <summary>
    /// Parses model-declared data source criteria (<see cref="Keel.ReferenceAttribute{TTarget}.DataSourceCriteria"/>): like
    /// <see cref="Parse(string)"/>, but variables may also be <c>this.Member</c> (bound later by <see cref="Query.DataSourceCriteria"/>).
    /// Never used for client-supplied criteria.
    /// </summary>
    public static CriteriaNode ParseDataSource(string json) => Parse(Encoding.UTF8.GetBytes(json), allowThis: true);

    private static CriteriaNode Parse(ReadOnlySpan<byte> utf8Json, bool allowThis)
    {
        var reader = new Utf8JsonReader(utf8Json, JsonLimits.ReaderOptions);
        JsonReading.Start(ref reader);
        var node = ReadNode(ref reader, "$", 1, new State { AllowThis = allowThis });
        JsonReading.End(ref reader);
        return node;
    }

    /// <summary>Reads one criteria object. The reader may be positioned before the value or on its StartObject.</summary>
    public static CriteriaNode Read(ref Utf8JsonReader reader) => Read(ref reader, "$");

    internal static CriteriaNode Read(ref Utf8JsonReader reader, string path)
    {
        JsonReading.Start(ref reader);
        return ReadNode(ref reader, path, 1, new State());
    }

    private static CriteriaNode ReadNode(ref Utf8JsonReader reader, string path, int depth, State state)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, path, "a criteria object");
        if (depth > JsonLimits.MaxDepth)
            throw new CriteriaFormatException($"Criteria nesting exceeds {JsonLimits.MaxDepth} levels.", path);
        if (++state.Nodes > JsonLimits.MaxNodes)
            throw new CriteriaFormatException($"Criteria exceeds {JsonLimits.MaxNodes} nodes.", path);

        string? group = null, field = null, op = null, collection = null, compare = null, relation = null, inSet = null, period = null;
        Operand? hops = null, days = null;
        CriteriaNode? where = null;
        List<CriteriaNode>? children = null;
        CriteriaNode? notOperand = null;
        bool? constant = null, orSelf = null;
        Operand? value = null, low = null, high = null;
        List<Operand>? values = null;
        var seen = 0;

        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, path);
            var bit = name switch
            {
                "and" => 1, "or" => 2, "not" => 4, "const" => 8, "field" => 16, "op" => 32,
                "value" => 64, "var" => 128, "values" => 256, "low" => 512, "high" => 1024,
                "collection" => 2048, "where" => 4096, "compare" => 8192, "orSelf" => 16384,
                "relation" => 32768, "depth" => 65536, "inSet" => InSetBit, "period" => PeriodBit, "days" => DaysBit,
                _ => throw new CriteriaFormatException($"Unknown property '{Truncate(name)}'.", path),
            };
            if ((seen & bit) != 0)
                throw new CriteriaFormatException($"Duplicate property '{name}'.", path);
            seen |= bit;
            var childPath = path + "." + name;
            JsonReading.Next(ref reader, childPath);

            switch (name)
            {
                case "and" or "or":
                    group = name;
                    children = ReadChildren(ref reader, childPath, depth, state);
                    break;
                case "not":
                    group = name;
                    notOperand = ReadNode(ref reader, childPath, depth + 1, state);
                    break;
                case "const":
                    group = name;
                    constant = reader.TokenType switch
                    {
                        JsonTokenType.True => true,
                        JsonTokenType.False => false,
                        _ => throw new CriteriaFormatException("Expected true or false.", childPath),
                    };
                    break;
                case "field":
                    field = JsonReading.ReadString(ref reader, childPath);
                    break;
                case "op":
                    op = JsonReading.ReadString(ref reader, childPath);
                    break;
                case "value":
                    value = ReadOperand(ref reader, childPath, allowVariableObject: false, state);
                    break;
                case "var":
                    value = Variable(JsonReading.ReadString(ref reader, childPath), childPath, state);
                    break;
                case "values":
                    values = ReadValues(ref reader, childPath, state);
                    break;
                case "low":
                    low = ReadOperand(ref reader, childPath, allowVariableObject: true, state);
                    break;
                case "high":
                    high = ReadOperand(ref reader, childPath, allowVariableObject: true, state);
                    break;
                case "collection":
                    collection = JsonReading.ReadString(ref reader, childPath);
                    break;
                case "where":
                    where = ReadNode(ref reader, childPath, depth + 1, state);
                    break;
                case "compare":
                    compare = JsonReading.ReadString(ref reader, childPath);
                    break;
                case "relation":
                    relation = JsonReading.ReadString(ref reader, childPath);
                    break;
                case "depth":
                    hops = ReadOperand(ref reader, childPath, allowVariableObject: false, state);
                    break;
                case "inSet":
                    inSet = JsonReading.ReadString(ref reader, childPath);
                    break;
                case "period":
                    period = JsonReading.ReadString(ref reader, childPath);
                    break;
                case "days":
                    days = ReadOperand(ref reader, childPath, allowVariableObject: false, state);
                    break;
                case "orSelf":
                    orSelf = reader.TokenType switch
                    {
                        JsonTokenType.True => true,
                        JsonTokenType.False => false,
                        _ => throw new CriteriaFormatException("Expected true or false.", childPath),
                    };
                    break;
            }
        }

        if ((seen & InSetBit) != 0)
            return BuildInSet(path, seen, inSet!);
        if ((seen & (32768 | 65536)) != 0)
            return BuildRelation(path, seen, relation, op, where, hops);
        if (op is not null && HierarchyNode.ParseOperator(op) is { } tree)
            return BuildHierarchy(path, seen, field, tree, value, where, orSelf ?? false);
        if ((seen & 16384) != 0) throw new CriteriaFormatException("'orSelf' applies to tree operators only.", path);

        if ((seen & (2048 | 4096 | 8192)) != 0)
            return BuildCollection(path, seen, collection, op, where, compare, value);

        if (group is not null)
        {
            if (seen != (seen & 15) || (seen & (seen - 1)) != 0)
                throw new CriteriaFormatException("A group node must have exactly one of 'and', 'or', 'not', 'const'.", path);
            return group switch
            {
                "and" => new GroupNode(GroupOperator.And, children!),
                "or" => new GroupNode(GroupOperator.Or, children!),
                "not" => new NotNode(notOperand!),
                _ => constant!.Value ? ConstantNode.True : ConstantNode.False,
            };
        }
        if (op == "inPeriod" || (seen & (PeriodBit | DaysBit)) != 0)
            return BuildPeriod(path, seen, field, op, period, days);
        return BuildPredicate(path, seen, field, op, value, values, low, high);
    }

    private static CriteriaNode BuildPredicate(string path, int seen, string? field, string? op,
        Operand? value, List<Operand>? values, Operand? low, Operand? high)
    {
        if (field is null) throw new CriteriaFormatException("Missing 'field'.", path);
        if (op is null) throw new CriteriaFormatException("Missing 'op'.", path);
        const int fieldOp = 16 | 32;
        void Require(int operands, string shape)
        {
            if (seen != (fieldOp | operands) && !(operands == 64 && seen == (fieldOp | 128)))
                throw new CriteriaFormatException($"Operator '{op}' requires {shape}.", path);
        }

        CompareOperator? compare = op switch
        {
            "eq" => CompareOperator.Eq, "ne" => CompareOperator.Ne, "lt" => CompareOperator.Lt, "le" => CompareOperator.Le,
            "gt" => CompareOperator.Gt, "ge" => CompareOperator.Ge, "contains" => CompareOperator.Contains,
            "startsWith" => CompareOperator.StartsWith, "endsWith" => CompareOperator.EndsWith,
            _ => null,
        };
        if (compare is { } c)
        {
            Require(64, "exactly one of 'value' or 'var'");
            return new CompareNode(field, c, value!.Value);
        }
        switch (op)
        {
            case "in":
                Require(256, "'values'");
                if (values!.Count == 0) throw new CriteriaFormatException("'in' requires at least one value.", path + ".values");
                return new InNode(field, values);
            case "between":
                Require(512 | 1024, "'low' and 'high'");
                return new BetweenNode(field, low!.Value, high!.Value);
            case "isNull" or "isNotNull":
                Require(0, "no operands");
                return new NullCheckNode(field, op == "isNull");
            default:
                throw new CriteriaFormatException($"Unknown operator '{Truncate(op)}'.", path + ".op");
        }
    }

    /// <summary><c>{"collection":"Lines","op":"any|all|count","where":{..},"compare":"ge","value":2}</c>.</summary>
    private static CriteriaNode BuildCollection(string path, int seen, string? collection, string? op, CriteriaNode? where, string? compare,
        Operand? value)
    {
        if (collection is null) throw new CriteriaFormatException("Missing 'collection'.", path);
        if (op is null) throw new CriteriaFormatException("Missing 'op'.", path);
        var allowed = 2048 | 32 | 4096 | (op == "count" ? 8192 | 64 : 0);
        if ((seen & ~allowed) != 0)
            throw new CriteriaFormatException($"A collection node with op '{Truncate(op)}' allows only 'collection', 'op', 'where'" +
                (op == "count" ? ", 'compare' and 'value'." : "."), path);
        switch (op)
        {
            case "any":
                return new CollectionNode(collection, CollectionOperator.Any, where);
            case "all":
                if (where is null) throw new CriteriaFormatException("'all' requires 'where'.", path);
                return new CollectionNode(collection, CollectionOperator.All, where);
            case "count":
                if (compare is null || value is null) throw new CriteriaFormatException("'count' requires 'compare' and 'value'.", path);
                CompareOperator cmp = compare switch
                {
                    "eq" => CompareOperator.Eq, "ne" => CompareOperator.Ne, "lt" => CompareOperator.Lt, "le" => CompareOperator.Le,
                    "gt" => CompareOperator.Gt, "ge" => CompareOperator.Ge,
                    _ => throw new CriteriaFormatException($"Unknown count comparison '{Truncate(compare)}'.", path + ".compare"),
                };
                if (value.Value.Kind != OperandKind.Number
                    || !long.TryParse(value.Value.Text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var count))
                    throw new CriteriaFormatException("'value' of a count must be an integer.", path + ".value");
                return new CollectionNode(collection, CollectionOperator.Count, where, cmp, count);
            default:
                throw new CriteriaFormatException($"Unknown collection operator '{Truncate(op)}'.", path + ".op");
        }
    }

    /// <summary><c>{"relation":"partOf","op":"any|none","where":{..}?,"depth":1|2?}</c>.</summary>
    private static CriteriaNode BuildRelation(string path, int seen, string? relation, string? op, CriteriaNode? where, Operand? depth)
    {
        if (relation is null) throw new CriteriaFormatException("Missing 'relation'.", path);
        if (relation.Length == 0) throw new CriteriaFormatException("'relation' must not be empty.", path + ".relation");
        if (op is null) throw new CriteriaFormatException("Missing 'op'.", path);
        const int allowed = 32768 | 32 | 4096 | 65536;
        if ((seen & ~allowed) != 0)
            throw new CriteriaFormatException("A relation node allows only 'relation', 'op', 'where' and 'depth'.", path);
        var quantifier = op switch
        {
            "any" => RelationOperator.Any,
            "none" => RelationOperator.None,
            _ => throw new CriteriaFormatException($"Unknown relation operator '{Truncate(op)}'.", path + ".op"),
        };
        var hops = 1;
        if (depth is { } d && (d.Kind != OperandKind.Number || !int.TryParse(d.Text, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out hops) || hops < 1 || hops > RelationNode.MaxDepth))
            throw new CriteriaFormatException($"'depth' must be an integer from 1 to {RelationNode.MaxDepth}.", path + ".depth");
        return new RelationNode(relation, quantifier, where, hops);
    }

    /// <summary><c>{"field":"AssetId"?,"op":"isDescendantOf|isAncestorOf|isChildOf","value":"id" | "where":{..},"orSelf":bool?}</c>.</summary>
    private static CriteriaNode BuildHierarchy(string path, int seen, string? field, HierarchyOperator op, Operand? value, CriteriaNode? where,
        bool orSelf)
    {
        const int allowed = 16 | 32 | 64 | 4096 | 16384;
        var name = HierarchyNode.OperatorName(op);
        if ((seen & ~allowed) != 0)
            throw new CriteriaFormatException($"Operator '{name}' allows only 'field', 'op', 'value' or 'where', and 'orSelf'.", path);
        if (((seen & 64) != 0) == ((seen & 4096) != 0))
            throw new CriteriaFormatException($"Operator '{name}' requires exactly one of 'value' or 'where'.", path);
        if (value is { } v && v.Kind != OperandKind.String)
            throw new CriteriaFormatException($"'value' of '{name}' must be an object id string.", path + ".value");
        if (orSelf && op == HierarchyOperator.ChildOf)
            throw new CriteriaFormatException("'orSelf' is not supported by 'isChildOf'.", path + ".orSelf");
        if (field is { Length: 0 }) throw new CriteriaFormatException("'field' must not be empty.", path + ".field");
        return new HierarchyNode(field, op, value ?? default, where, orSelf);
    }

    private static List<CriteriaNode> ReadChildren(ref Utf8JsonReader reader, string path, int depth, State state)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, path, "an array of criteria");
        var list = new List<CriteriaNode>();
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndArray) return list;
            list.Add(ReadNode(ref reader, $"{path}[{list.Count}]", depth + 1, state));
        }
    }

    private static List<Operand> ReadValues(ref Utf8JsonReader reader, string path, State state)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, path, "an array of values");
        var list = new List<Operand>();
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndArray) return list;
            if (list.Count == JsonLimits.MaxInValues)
                throw new CriteriaFormatException($"'in' exceeds {JsonLimits.MaxInValues} values.", path);
            list.Add(ReadOperand(ref reader, $"{path}[{list.Count}]", allowVariableObject: true, state));
        }
    }

    private static Operand ReadOperand(ref Utf8JsonReader reader, string path, bool allowVariableObject, State state)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String: return Operand.Of(JsonReading.ReadString(ref reader, path));
            case JsonTokenType.Number: return new Operand(OperandKind.Number, JsonReading.ReadNumberText(ref reader, path));
            case JsonTokenType.True: return Operand.Of(true);
            case JsonTokenType.False: return Operand.Of(false);
            case JsonTokenType.Null: return Operand.Null;
            case JsonTokenType.StartObject when allowVariableObject:
                JsonReading.Next(ref reader, path);
                if (reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("var"u8))
                    throw new CriteriaFormatException("A variable operand must be {\"var\":\"name\"}.", path);
                JsonReading.Next(ref reader, path + ".var");
                var v = Variable(JsonReading.ReadString(ref reader, path + ".var"), path + ".var", state);
                JsonReading.Next(ref reader, path);
                JsonReading.Expect(ref reader, JsonTokenType.EndObject, path, "end of variable operand");
                return v;
            default:
                throw new CriteriaFormatException("Expected a string, number, boolean or null.", path);
        }
    }

    private static Operand Variable(string name, string path, State state) => name switch
    {
        CriteriaVariables.CurrentUserId or CriteriaVariables.CurrentTenantId or CriteriaVariables.Now or CriteriaVariables.Today
            => Operand.Var(name),
        _ when state.AllowThis && Query.DataSourceCriteria.ParameterName(name) is not null => Operand.Var(name),
        _ => throw new CriteriaFormatException($"Unknown variable '{Truncate(name)}'.", path),
    };

    private static string Truncate(string s) => s.Length <= 64 ? s : s[..64] + "...";

    // ----------------------------------------------------------------- writing

    public static string ToJson(CriteriaNode node)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            Write(writer, node);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static void Write(Utf8JsonWriter writer, CriteriaNode node)
    {
        writer.WriteStartObject();
        switch (node)
        {
            case GroupNode g:
                writer.WriteStartArray(g.Operator == GroupOperator.And ? "and" : "or");
                foreach (var child in g.Operands) Write(writer, child);
                writer.WriteEndArray();
                break;
            case NotNode n:
                writer.WritePropertyName("not");
                Write(writer, n.Operand);
                break;
            case ConstantNode c:
                writer.WriteBoolean("const", c.Value);
                break;
            case CompareNode c:
                writer.WriteString("field", c.Field);
                writer.WriteString("op", Query.FieldResolver.OperatorName(c.Operator));
                if (c.Value.Kind == OperandKind.Variable)
                    writer.WriteString("var", c.Value.Text);
                else
                {
                    writer.WritePropertyName("value");
                    WriteOperand(writer, c.Value);
                }
                break;
            case InNode i:
                writer.WriteString("field", i.Field);
                writer.WriteString("op", "in");
                writer.WriteStartArray("values");
                foreach (var v in i.Values) WriteOperand(writer, v);
                writer.WriteEndArray();
                break;
            case BetweenNode b:
                writer.WriteString("field", b.Field);
                writer.WriteString("op", "between");
                writer.WritePropertyName("low");
                WriteOperand(writer, b.Low);
                writer.WritePropertyName("high");
                WriteOperand(writer, b.High);
                break;
            case NullCheckNode n:
                writer.WriteString("field", n.Field);
                writer.WriteString("op", n.IsNull ? "isNull" : "isNotNull");
                break;
            case PeriodNode p:
                writer.WriteString("field", p.Field);
                writer.WriteString("op", "inPeriod");
                writer.WriteString("period", PeriodNode.Name(p.Period));
                if (PeriodNode.TakesDays(p.Period)) writer.WriteNumber("days", p.Days);
                break;
            case CollectionNode c:
                writer.WriteString("collection", c.Collection);
                writer.WriteString("op", c.Operator switch { CollectionOperator.Any => "any", CollectionOperator.All => "all", _ => "count" });
                if (c.Where is not null)
                {
                    writer.WritePropertyName("where");
                    Write(writer, c.Where);
                }
                if (c.Operator == CollectionOperator.Count)
                {
                    writer.WriteString("compare", Query.FieldResolver.OperatorName(c.CountOperator));
                    writer.WriteNumber("value", c.Count);
                }
                break;
            case InSetNode s:
                writer.WriteString("inSet", s.Set);
                break;
            case RelationNode r:
                writer.WriteString("relation", r.Relation);
                writer.WriteString("op", RelationNode.OperatorName(r.Operator));
                if (r.Where is not null)
                {
                    writer.WritePropertyName("where");
                    Write(writer, r.Where);
                }
                if (r.Depth != 1) writer.WriteNumber("depth", r.Depth);
                break;
            case HierarchyNode h:
                if (h.Field is not null) writer.WriteString("field", h.Field);
                writer.WriteString("op", HierarchyNode.OperatorName(h.Operator));
                if (h.Where is not null)
                {
                    writer.WritePropertyName("where");
                    Write(writer, h.Where);
                }
                else
                {
                    writer.WriteString("value", h.Node.Text);
                }
                if (h.OrSelf) writer.WriteBoolean("orSelf", true);
                break;
            default:
                throw new ArgumentException("Unsupported criteria node.", nameof(node));
        }
        writer.WriteEndObject();
    }

    private static void WriteOperand(Utf8JsonWriter writer, Operand operand)
    {
        switch (operand.Kind)
        {
            case OperandKind.Null: writer.WriteNullValue(); break;
            case OperandKind.String: writer.WriteStringValue(operand.Text); break;
            case OperandKind.Boolean: writer.WriteBooleanValue(operand.Boolean); break;
            case OperandKind.Number: writer.WriteRawValue(operand.Text ?? "0"); break;
            case OperandKind.Variable:
                writer.WriteStartObject();
                writer.WriteString("var", operand.Text);
                writer.WriteEndObject();
                break;
        }
    }
}

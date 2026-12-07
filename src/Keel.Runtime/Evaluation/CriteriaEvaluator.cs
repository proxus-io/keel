using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Text;

namespace Keel.Runtime.Evaluation;

/// <summary>
/// Returns the value of <paramref name="field"/>'s target member for the referenced object with key <paramref name="referenceKey"/>,
/// or null when the object does not exist or is not readable (the same as the SQL LEFT JOIN with the target read predicate).
/// </summary>
public delegate object? ReferenceValueResolver(ResolvedField field, Guid referenceKey);

/// <summary>
/// Returns the elements of <paramref name="collection"/> of the object whose key is <paramref name="ownerKey"/> that the caller may read
/// (rows indexed by member index of <paramref name="element"/>; the same set the SQL subquery sees: tenant, link and element read predicate).
/// </summary>
public delegate IEnumerable<IReadOnlyList<object?>> CollectionResolver(CollectionDescriptor collection, EntityDescriptor element, Guid ownerKey);

/// <summary>
/// In-memory criteria evaluation over a row (<c>object?[]</c> indexed by member index, row value convention of
/// <see cref="TypedValue"/>), with SQL semantics so it agrees with the compiled predicate:
/// <list type="bullet">
/// <item>Three-valued logic: comparisons with NULL are UNKNOWN; NOT UNKNOWN = UNKNOWN; AND/OR per SQL; UNKNOWN at top level ⇒ false.</item>
/// <item>IN: TRUE if any value equals, UNKNOWN if the field is NULL, else FALSE. BETWEEN ≡ (x &gt;= low AND x &lt;= high).</item>
/// <item>Strings (see <see cref="KeelText"/>): eq/lt/.. in code point order (PostgreSQL <c>COLLATE "C"</c>); contains/startsWith/endsWith
/// on <see cref="KeelText.Fold(string)"/>-lowercased text (PostgreSQL <c>lower(x COLLATE "pg_c_utf8") LIKE ..</c>).</item>
/// <item>Reference paths ("Category.Name") need a <see cref="ReferenceValueResolver"/>, otherwise they are rejected.</item>
/// <item>Collection nodes need a <see cref="CollectionResolver"/> (readable elements only): any = some element's <c>where</c> is TRUE,
/// all = every element's <c>where</c> is TRUE, count = number of elements whose <c>where</c> is TRUE compared with the value; never UNKNOWN.</item>
/// </list>
/// Field paths and operands are validated with the same <see cref="FieldResolver"/>/<see cref="OperandConverter"/> rules as SQL.
/// </summary>
public sealed class CriteriaEvaluator(ModelRegistry registry, CriteriaContext context, ReferenceValueResolver? references = null,
    CollectionResolver? collections = null)
{
    private readonly FieldResolver _resolver = new(registry);

    public CriteriaContext Context { get; } = context;

    /// <summary>Top-level evaluation: TRUE ⇒ true; FALSE or UNKNOWN ⇒ false.</summary>
    public bool Matches(EntityDescriptor entity, CriteriaNode node, IReadOnlyList<object?> row, EntityPermissions? permissions = null) =>
        Evaluate(entity, node, row, permissions) == true;

    /// <summary>Three-valued evaluation (null = UNKNOWN). With <paramref name="permissions"/>, fields must be readable (user mode).</summary>
    public bool? Evaluate(EntityDescriptor entity, CriteriaNode node, IReadOnlyList<object?> row, EntityPermissions? permissions = null)
    {
        if (row.Count != entity.Members.Count)
            throw new ArgumentException($"Expected {entity.Members.Count} values for '{entity.Id}'.", nameof(row));
        return Eval(entity, node, row, permissions);
    }

    private bool? Eval(EntityDescriptor entity, CriteriaNode node, IReadOnlyList<object?> row, EntityPermissions? permissions)
    {
        switch (node)
        {
            case ConstantNode c:
                return c.Value;
            case GroupNode g:
            {
                var and = g.Operator == GroupOperator.And;
                bool? result = and;
                var dominated = false;
                // No short-circuit: every operand is validated, exactly like the SQL compiler does.
                foreach (var child in g.Operands)
                {
                    var v = Eval(entity, child, row, permissions);
                    if (v == !and) dominated = true;  // FALSE dominates AND, TRUE dominates OR
                    else if (v is null) result = null;
                }
                return dominated ? !and : result;
            }
            case NotNode n:
                return !Eval(entity, n.Operand, row, permissions);
            case CompareNode c:
            {
                var f = _resolver.Resolve(entity, c.Field, permissions, FieldUsage.Filter);
                FieldResolver.CheckOperator(f, c.Operator);
                var operand = OperandConverter.Convert(c.Value, f, Context);
                var value = Value(f, row);
                if (value is null) return null;
                if (CriteriaWalker.IsPattern(c.Operator))
                {
                    var s = (string)value;
                    var p = operand.AsString;
                    return c.Operator switch
                    {
                        CompareOperator.Contains => KeelText.Contains(s, p),
                        CompareOperator.StartsWith => KeelText.StartsWith(s, p),
                        _ => KeelText.EndsWith(s, p),
                    };
                }
                var cmp = Compare(f.DataType, value, operand);
                return c.Operator switch
                {
                    CompareOperator.Eq => cmp == 0,
                    CompareOperator.Ne => cmp != 0,
                    CompareOperator.Lt => cmp < 0,
                    CompareOperator.Le => cmp <= 0,
                    CompareOperator.Gt => cmp > 0,
                    _ => cmp >= 0,
                };
            }
            case InNode i:
            {
                var f = _resolver.Resolve(entity, i.Field, permissions, FieldUsage.Filter);
                FieldResolver.CheckSetOperator(f, between: false);
                var operands = i.Values.Select(v => OperandConverter.Convert(v, f, Context)).ToArray();
                var value = Value(f, row);
                if (value is null) return null;
                foreach (var o in operands)
                    if (Compare(f.DataType, value, o) == 0) return true;
                return false;
            }
            case BetweenNode b:
            {
                var f = _resolver.Resolve(entity, b.Field, permissions, FieldUsage.Filter);
                FieldResolver.CheckSetOperator(f, between: true);
                var low = OperandConverter.Convert(b.Low, f, Context);
                var high = OperandConverter.Convert(b.High, f, Context);
                var value = Value(f, row);
                if (value is null) return null;
                return Compare(f.DataType, value, low) >= 0 && Compare(f.DataType, value, high) <= 0;
            }
            case PeriodNode p:
            {
                var f = _resolver.Resolve(entity, p.Field, permissions, FieldUsage.Filter);
                var (low, high) = PeriodRange.Resolve(p, f, Context);
                var value = Value(f, row);
                if (value is null) return null;
                return Compare(f.DataType, value, low) >= 0 && Compare(f.DataType, value, high) < 0;
            }
            case NullCheckNode n:
            {
                var f = _resolver.Resolve(entity, n.Field, permissions, FieldUsage.Filter);
                return (Value(f, row) is null) == n.IsNull;
            }
            case CollectionNode c:
            {
                var (collection, element) = _resolver.ResolveCollection(entity, c.Collection, permissions);
                CriteriaWalker.CheckCount(c);
                var elementPermissions = permissions?.Owner.For(element);
                // Validated even when there are no elements, exactly like the SQL compiler.
                if (c.Where is not null) CriteriaWalker.Validate(_resolver, element, c.Where, elementPermissions, Context);
                if (collections is null)
                    throw new KeelQueryException($"Collection '{c.Collection}' cannot be evaluated here.");
                var key = entity.Key is { } k && row[k.Index] is Guid g ? g : throw new KeelQueryException($"'{entity.Caption}' has no key.");
                long matching = 0, total = 0;
                foreach (var e in collections(collection, element, key))
                {
                    total++;
                    if (c.Where is null || Eval(element, c.Where, e, elementPermissions) == true) matching++;
                }
                return c.Operator switch
                {
                    CollectionOperator.Any => matching > 0,
                    CollectionOperator.All => matching == total,
                    _ => Sql.SqlQueryBuilder.CompareCount(matching, c.CountOperator, c.Count),
                };
            }
            case HierarchyNode h:
                // Tree relations live in the materialized path (SQL only): validated like SQL, never evaluated in memory.
                TreeCriteria.Validate(_resolver, entity, h, permissions, Context);
                throw new KeelQueryException($"'{HierarchyNode.OperatorName(h.Operator)}' cannot be evaluated here.");
            case RelationNode r:
                // Relations are followed in SQL only (per-hop read predicates): validated like SQL, never evaluated in memory.
                RelationCriteria.Validate(_resolver, entity, r, permissions, Context);
                throw new KeelQueryException($"Relation criteria ('{r.Relation}') cannot be evaluated here.");
            case InSetNode s:
                // Object sets are resolved per request and compiled to SQL only.
                CriteriaWalker.InSet(s, entity, Context);
                throw new KeelQueryException($"Object set criteria ('{s.Set}') cannot be evaluated here.");
            default:
                throw new KeelQueryException("Unsupported criteria node.");
        }
    }

    private object? Value(ResolvedField f, IReadOnlyList<object?> row)
    {
        var root = row[f.Root.Index];
        if (!f.IsReference) return root;
        if (references is null)
            throw new KeelQueryException($"Reference path '{f.Path}' cannot be evaluated here.");
        return root is Guid key ? references(f, key) : null;
    }

    /// <summary>Total order per data type, consistent with PostgreSQL/ClickHouse comparison of the same values.</summary>
    public static int Compare(DataType type, object value, TypedValue operand) => type switch
    {
        DataType.String or DataType.Json => KeelText.Compare((string)value, operand.AsString),
        DataType.Int32 or DataType.Enum => ((int)value).CompareTo(operand.AsInt32),
        DataType.Int64 => ((long)value).CompareTo(operand.AsInt64),
        DataType.Decimal => ((decimal)value).CompareTo(operand.AsDecimal),
        DataType.Double => ((double)value).CompareTo(operand.AsDouble),
        DataType.Boolean => ((bool)value).CompareTo(operand.AsBoolean),
        DataType.Guid => ((Guid)value).CompareTo(operand.AsGuid),
        DataType.DateTime => ((DateTimeOffset)value).UtcTicks.CompareTo(operand.AsDateTime.UtcTicks),
        DataType.Date => ((DateOnly)value).CompareTo(operand.AsDate),
        _ => throw new InvalidOperationException($"Unsupported data type {type}."),
    };
}

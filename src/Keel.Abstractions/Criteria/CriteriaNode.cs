namespace Keel.Criteria;

/// <summary>
/// Storage-neutral criteria AST shared by UI filters, permission criteria and server code.
/// Compiled to parameterized SQL (PostgreSQL/ClickHouse) and evaluated in memory by Keel.Runtime.
/// Field paths are member names ("Name") or one reference hop ("Category.Name").
/// <para>JSON wire format (see Keel.Runtime CriteriaJson):
/// <c>{"and":[..]}</c>, <c>{"or":[..]}</c>, <c>{"not":{..}}</c>, <c>{"const":true}</c>,
/// <c>{"field":"Name","op":"contains","value":"x"}</c>, <c>{"field":"OwnerId","op":"eq","var":"currentUserId"}</c>,
/// <c>{"field":"Status","op":"in","values":["Open",1]}</c>, <c>{"field":"Price","op":"between","low":1,"high":9}</c>,
/// <c>{"field":"Note","op":"isNull"}</c>, <c>{"field":"Note","op":"isNotNull"}</c>.</para>
/// <para>Collection criteria (XAF <c>[Movements][Quantity &gt; 10]</c>): <c>{"collection":"Movements","op":"any","where":{..}}</c>
/// (<c>where</c> optional), <c>{"collection":"Lines","op":"all","where":{..}}</c> and
/// <c>{"collection":"Lines","op":"count","where":{..},"compare":"ge","value":2}</c>. <c>where</c> is evaluated on the element entity;
/// only elements the caller may read count.</para>
/// <para>Relation criteria (<see cref="RelationNode"/>): <c>{"relation":"partOf","op":"any|none","where":{..},"depth":2}</c>; <c>where</c> is
/// evaluated on the related entity; only related objects the caller may read count.</para>
/// </summary>
public abstract record CriteriaNode;

public enum GroupOperator : byte { And, Or }

public enum CompareOperator : byte
{
    Eq, Ne, Lt, Le, Gt, Ge,
    /// <summary>Case-insensitive substring (strings only).</summary>
    Contains,
    /// <summary>Case-insensitive prefix (strings only).</summary>
    StartsWith,
    /// <summary>Case-insensitive suffix (strings only).</summary>
    EndsWith,
}

public sealed record GroupNode(GroupOperator Operator, IReadOnlyList<CriteriaNode> Operands) : CriteriaNode;

public sealed record NotNode(CriteriaNode Operand) : CriteriaNode;

/// <summary>Constant TRUE/FALSE (used by the security engine; also valid on the wire).</summary>
public sealed record ConstantNode(bool Value) : CriteriaNode
{
    public static readonly ConstantNode True = new(true);
    public static readonly ConstantNode False = new(false);
}

public sealed record CompareNode(string Field, CompareOperator Operator, Operand Value) : CriteriaNode;

public sealed record InNode(string Field, IReadOnlyList<Operand> Values) : CriteriaNode;

public sealed record BetweenNode(string Field, Operand Low, Operand High) : CriteriaNode;

public sealed record NullCheckNode(string Field, bool IsNull) : CriteriaNode;

public enum CollectionOperator : byte
{
    /// <summary>Some readable element satisfies <see cref="CollectionNode.Where"/> (any element when it is null). SQL: EXISTS.</summary>
    Any,
    /// <summary>Every readable element satisfies <see cref="CollectionNode.Where"/> (TRUE for an empty collection). SQL: NOT EXISTS .. IS NOT TRUE.</summary>
    All,
    /// <summary>The number of readable elements satisfying <see cref="CollectionNode.Where"/> compared with <see cref="CollectionNode.Count"/>.</summary>
    Count,
}

/// <summary>
/// A criteria over a collection of the entity (<see cref="Metadata.CollectionDescriptor"/>): <see cref="Where"/> is a criteria of the
/// element entity. Never UNKNOWN: <c>any</c>/<c>all</c> are TRUE or FALSE and <c>count</c> compares an integer with a non-null number.
/// Elements the caller may not read (element read predicate, tenant) never count, so the node cannot reveal hidden objects.
/// </summary>
public sealed record CollectionNode(string Collection, CollectionOperator Operator, CriteriaNode? Where = null,
    CompareOperator CountOperator = CompareOperator.Eq, long Count = 0) : CriteriaNode;

public enum OperandKind : byte { Null, String, Number, Boolean, Variable }

/// <summary>
/// A literal or variable. Numbers keep their invariant text so they convert losslessly to the member's data type
/// (Int32/Int64/Decimal/Double/Enum). Strings convert to Guid/DateTime/Date/Enum-by-name when the member requires it.
/// </summary>
public readonly record struct Operand(OperandKind Kind, string? Text = null, bool Boolean = false)
{
    public static Operand Null => new(OperandKind.Null);
    public static Operand Of(string value) => new(OperandKind.String, value);
    public static Operand Of(bool value) => new(OperandKind.Boolean, Boolean: value);
    public static Operand Of(long value) => new(OperandKind.Number, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    public static Operand Of(decimal value) => new(OperandKind.Number, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    public static Operand Of(double value) => new(OperandKind.Number, value.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
    public static Operand Of(Guid value) => new(OperandKind.String, value.ToString("D"));
    public static Operand Of(DateTimeOffset value) => new(OperandKind.String, value.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    public static Operand Var(string name) => new(OperandKind.Variable, name);
}

/// <summary>Well-known variables resolved by the criteria compiler/evaluator from the current request context.</summary>
public static class CriteriaVariables
{
    public const string CurrentUserId = "currentUserId";
    public const string CurrentTenantId = "currentTenantId";
    /// <summary>Request start time (UTC). Stable within one request.</summary>
    public const string Now = "now";
    public const string Today = "today";
    /// <summary>Prefix of a data source parameter (<c>this.CountryId</c>): the value of a member of the object holding the reference.
    /// Accepted only in <see cref="ReferenceAttribute{TTarget}.DataSourceCriteria"/>, never in client criteria.</summary>
    public const string ThisPrefix = "this.";
}

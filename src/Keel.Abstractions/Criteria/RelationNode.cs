namespace Keel.Criteria;

/// <summary>Quantifier of a <see cref="RelationNode"/>.</summary>
public enum RelationOperator : byte
{
    /// <summary>Some related object the caller may read satisfies <see cref="RelationNode.Where"/> (any related object when it is null). SQL: EXISTS.</summary>
    Any,
    /// <summary>No related object the caller may read satisfies <see cref="RelationNode.Where"/>: exactly <c>NOT any</c>. SQL: NOT EXISTS.</summary>
    None,
}

/// <summary>
/// A criteria across a relation of the knowledge graph (<see cref="Keel.Metadata.RelationDescriptor"/>): the row is linked, along the
/// relation end named <see cref="Relation"/> on the row's entity (e.g. <c>partOf</c>, <c>hasPart</c>, <c>documentedBy</c>), to some
/// (<see cref="RelationOperator.Any"/>) or no (<see cref="RelationOperator.None"/>) related object matching <see cref="Where"/> (a
/// criteria of the related entity). <see cref="Depth"/> 2 (transitive self relations only) also accepts objects two hops away, through a
/// readable intermediate object.
/// <para>Client criteria see only what the caller may read: the end must be traversable (graph rules), every hop carries the tenant and
/// the related entity's read predicate, so a hidden object never satisfies <c>any</c>, is never traversed through, and is ignored by
/// <c>none</c> (like hidden elements of collection criteria). Never UNKNOWN. SQL only (not evaluated in memory). Wire format:
/// <c>{"relation":"partOf","op":"any","where":{..},"depth":2}</c>; at most <see cref="MaxNesting"/> relation nodes nested in each other.</para>
/// </summary>
public sealed record RelationNode(string Relation, RelationOperator Operator, CriteriaNode? Where = null, int Depth = 1) : CriteriaNode
{
    /// <summary>Relation nodes nested in each other (a relation inside the <c>where</c> of a relation counts 2).</summary>
    public const int MaxNesting = 2;
    /// <summary>Largest <see cref="Depth"/> (hops along a transitive self relation).</summary>
    public const int MaxDepth = 2;

    /// <summary>Wire name of <paramref name="op"/>.</summary>
    public static string OperatorName(RelationOperator op) => op == RelationOperator.Any ? "any" : "none";
}

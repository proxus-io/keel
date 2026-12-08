namespace Keel.Runtime.Dashboards.Expressions;

/// <summary>A node of a parsed dashboard expression (<c>ExprNode</c> of the browser); <see cref="At"/> is its 0-based character offset.</summary>
public abstract record ExprNode(int At);

public sealed record ExprNumber(double Value, int At) : ExprNode(At);

public sealed record ExprString(string Value, int At) : ExprNode(At);

public sealed record ExprBool(bool Value, int At) : ExprNode(At);

public sealed record ExprNull(int At) : ExprNode(At);

/// <summary>A query reference <c>$A</c>, optionally with a field selector (<c>$A.count</c>, <c>$B["Sum(Price)"]</c>).</summary>
public sealed record ExprRef(string Ref, string? Field, int At, int Length) : ExprNode(At);

/// <summary>A field of the frame: <c>Price</c> or <c>[Sum(Price)]</c>.</summary>
public sealed record ExprField(string Name, int At, int Length) : ExprNode(At);

/// <summary>A function call; <see cref="ExprNode.At"/> is the offset of the name, <see cref="Length"/> spans up to the closing parenthesis.</summary>
public sealed record ExprCall(string Name, IReadOnlyList<ExprNode> Args, int At, int Length) : ExprNode(At);

/// <summary><c>-</c> or <c>not</c> (also written <c>!</c>).</summary>
public sealed record ExprUnary(string Op, ExprNode Arg, int At) : ExprNode(At);

/// <summary>A binary operator (<c>and</c> / <c>or</c> also for <c>&amp;&amp;</c> / <c>||</c>); <see cref="ExprNode.At"/> is the operator's offset.</summary>
public sealed record ExprBinary(string Op, ExprNode Left, ExprNode Right, int At) : ExprNode(At);

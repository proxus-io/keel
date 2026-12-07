namespace Keel.Views;

/// <summary>
/// One operation of a view diff layer (JSON wire format: see Keel.Runtime <c>ViewDiffJson</c>). Ops address nodes by id and can
/// only rearrange or restyle a view: no op can create a member, and <see cref="SetPropOp"/> accepts a fixed whitelist of layout
/// props — never security or storage facts.
/// </summary>
public abstract record ViewOp
{
    /// <summary>The wire name: insertAfter, insertFirst, move, remove, replace, setProp.</summary>
    public abstract string Kind { get; }
}

/// <summary>Inserts <see cref="Node"/> (with its subtree) right after the node <see cref="Anchor"/>.</summary>
public sealed record InsertAfterOp(string Anchor, LayoutNode Node) : ViewOp
{
    public override string Kind => "insertAfter";
}

/// <summary>Inserts <see cref="Node"/> as the first child of the container <see cref="Parent"/>.</summary>
public sealed record InsertFirstOp(string Parent, LayoutNode Node) : ViewOp
{
    public override string Kind => "insertFirst";
}

/// <summary>Moves a node under <see cref="Parent"/> (null = its current parent) right after <see cref="After"/> (null = first).</summary>
public sealed record MoveOp(string Id, string? Parent, string? After) : ViewOp
{
    public override string Kind => "move";
}

public sealed record RemoveOp(string Id) : ViewOp
{
    public override string Kind => "remove";
}

/// <summary>Replaces a node (and its subtree) in place.</summary>
public sealed record ReplaceOp(string Id, LayoutNode Node) : ViewOp
{
    public override string Kind => "replace";
}

/// <summary>Sets one whitelisted prop of a node, or of the view itself (<see cref="ViewIds.View"/>: caption, sort, groupBy).</summary>
public sealed record SetPropOp(string Id, string Prop, ViewPropValue Value) : ViewOp
{
    public override string Kind => "setProp";
}

public enum ViewPropKind : byte { Null, String, Number, Boolean, Sort, Captions }

/// <summary>A parsed setProp value (no JSON DOM survives parsing).</summary>
public sealed record ViewPropValue(ViewPropKind Kind, string? String = null, long Number = 0, bool Boolean = false,
    IReadOnlyList<ViewSort>? Sort = null, IReadOnlyDictionary<string, string>? Captions = null)
{
    public static readonly ViewPropValue Null = new(ViewPropKind.Null);
    public static ViewPropValue Of(string value) => new(ViewPropKind.String, String: value);
    public static ViewPropValue Of(long value) => new(ViewPropKind.Number, Number: value);
    public static ViewPropValue Of(bool value) => new(ViewPropKind.Boolean, Boolean: value);
    public static ViewPropValue Of(IReadOnlyList<ViewSort> sort) => new(ViewPropKind.Sort, Sort: sort);
    /// <summary>Per-locale captions; <paramref name="fallback"/> (the <c>en</c> entry, else the first) is <see cref="String"/>.</summary>
    public static ViewPropValue Of(IReadOnlyDictionary<string, string> captions, string fallback) =>
        new(ViewPropKind.Captions, String: fallback, Captions: captions);
}

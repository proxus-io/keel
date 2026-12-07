using Keel.Runtime.Query;
using Keel.Runtime.Sql;

namespace Keel.Runtime.Graph;

/// <summary>Bounds of one graph request (also the defaults of the REST API; MCP uses smaller node limits).</summary>
public sealed record GraphLimits
{
    public const int HardMaxNodes = 500, HardMaxEdges = 2000, HardFanOut = 50, HardMaxDepth = 4, HardMaxPathLength = 6;

    public int MaxNodes { get; init; } = HardMaxNodes;
    public int MaxEdges { get; init; } = HardMaxEdges;
    /// <summary>Neighbors read per node and relation end (the rest is reported in <see cref="GraphResult.Truncated"/>).</summary>
    public int FanOut { get; init; } = HardFanOut;
    public int MaxDepth { get; init; } = HardMaxDepth;
    public int MaxPathLength { get; init; } = HardMaxPathLength;

    public static GraphLimits Default { get; } = new();
}

/// <summary>Which ends of a node's relations are followed.</summary>
public enum GraphDirection : byte
{
    Both,
    /// <summary>Forward ends only (the node is the relation's source).</summary>
    Out,
    /// <summary>Inverse ends only (the node is the relation's target).</summary>
    In,
}

/// <summary>Relation filter: end names or relation ids (null = every traversable relation) and the direction.</summary>
public sealed record GraphFilter(IReadOnlySet<string>? Relations = null, GraphDirection Direction = GraphDirection.Both)
{
    public static GraphFilter All { get; } = new();
}

/// <summary>A readable object of the graph; <see cref="Label"/> is null when its display member is unreadable.</summary>
public sealed record GraphNode(string Entity, Guid Id, string? Label, int Depth);

/// <summary>An edge in the relation's forward direction: <see cref="From"/> is the source object, <see cref="To"/> the target.</summary>
public sealed record GraphEdge(string Relation, Guid From, Guid To);

/// <summary><see cref="Omitted"/> readable neighbors of <see cref="Id"/> along end <see cref="Relation"/> were not returned (fan-out or limits).</summary>
public sealed record GraphTruncation(string Entity, Guid Id, string Relation, long Omitted);

/// <summary>The result of a graph operation (nodes in discovery order; for a path, the path's nodes and edges in order).</summary>
public sealed class GraphResult
{
    public List<GraphNode> Nodes { get; } = [];
    public List<GraphEdge> Edges { get; } = [];
    public List<GraphTruncation> Truncated { get; } = [];
    /// <summary>True when <see cref="GraphLimits.MaxNodes"/> / <see cref="GraphLimits.MaxEdges"/> stopped the traversal.</summary>
    public bool LimitReached { get; set; }
    /// <summary>Path operations: whether a path was found within the bounds (null for other operations).</summary>
    public bool? Found { get; set; }
}

/// <summary>Executes a compiled statement for the request context (the PostgreSQL executor in production).</summary>
public delegate Task<List<TypedValue[]>> GraphReader(SqlCommandSpec spec, CancellationToken cancellationToken);

using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;

namespace Keel.Runtime.Graph;

/// <summary>
/// Breadth-first traversal of the derived knowledge graph for one caller. Security is enforced per hop by the secured compiler
/// (<see cref="SqlCompiler.BuildNeighbors"/>): tenant, the neighbor's read predicate and the traversal rule of each end
/// (<see cref="GraphRules"/>). An object the caller cannot read is absent and never traversed through — nothing reachable only through it
/// is returned (Neo4j "deny traverse" semantics). Hierarchies are walked the same way, so descendants and ancestors are STRICT: the walk
/// stops at a hidden node, unlike the path-based <c>isDescendantOf</c> criteria, which also match descendants below a hidden node.
/// Every hop is one statement per (frontier entity, relation end) and chunk of at most 500 frontier ids; nothing is cached across callers.
/// </summary>
public sealed class GraphEngine(SqlCompiler compiler, EffectivePermissions permissions, CriteriaContext context, GraphReader read, GraphLimits limits)
{
    private const int Chunk = 500;

    private ModelRegistry Registry => compiler.Registry;

    /// <summary>The direct neighbors of one object.</summary>
    public Task<GraphResult> NeighborsAsync(string entity, Guid id, GraphFilter filter, CancellationToken cancellationToken) =>
        ExpandAsync(entity, id, 1, filter, cancellationToken);

    /// <summary>Objects reachable from the seed in at most <paramref name="depth"/> hops (1..<see cref="GraphLimits.MaxDepth"/>).</summary>
    public async Task<GraphResult> ExpandAsync(string entity, Guid id, int depth, GraphFilter filter, CancellationToken cancellationToken)
    {
        if (depth < 1 || depth > limits.MaxDepth) throw new KeelQueryException($"'depth' must be 1..{limits.MaxDepth}.");
        var seed = await SeedAsync(entity, id, cancellationToken);
        CheckFilter(filter);
        var result = new GraphResult();
        var nodes = new Dictionary<Guid, GraphNode> { [seed.Id] = seed };
        var edges = new HashSet<GraphEdge>();
        result.Nodes.Add(seed);
        var frontier = new List<GraphNode> { seed };
        for (var level = 1; level <= depth && frontier.Count > 0 && !result.LimitReached; level++)
        {
            var next = new List<GraphNode>();
            await HopAsync(frontier, filter, cancellationToken, (node, end, row) =>
            {
                var neighborId = row[SqlCompiler.NeighborId].AsGuid;
                if (!nodes.TryGetValue(neighborId, out var neighbor))
                {
                    if (nodes.Count >= limits.MaxNodes) return false;
                    neighbor = new GraphNode(end.ToEntityId, neighborId, Label(row), level);
                    nodes[neighborId] = neighbor;
                    result.Nodes.Add(neighbor);
                    next.Add(neighbor);
                }
                var edge = Edge(end, node.Id, neighborId);
                if (edges.Contains(edge)) return true;
                if (edges.Count >= limits.MaxEdges) return false;
                edges.Add(edge);
                result.Edges.Add(edge);
                return true;
            }, result);
            frontier = next;
        }
        return result;
    }

    /// <summary>
    /// A shortest path (bidirectional breadth-first search over both directions of every allowed relation) of at most
    /// <paramref name="maxLength"/> edges between two readable objects. <see cref="GraphResult.Found"/> is false when none exists within the
    /// bounds the caller can see; the result then holds only the two endpoints.
    /// </summary>
    public async Task<GraphResult> PathAsync(string fromEntity, Guid fromId, string toEntity, Guid toId, int maxLength, GraphFilter filter,
        CancellationToken cancellationToken)
    {
        if (maxLength < 1 || maxLength > limits.MaxPathLength) throw new KeelQueryException($"'maxLength' must be 1..{limits.MaxPathLength}.");
        if (filter.Direction != GraphDirection.Both) throw new KeelQueryException("A path search follows both directions.");
        var start = await SeedAsync(fromEntity, fromId, cancellationToken);
        var goal = await SeedAsync(toEntity, toId, cancellationToken);
        CheckFilter(filter);
        var result = new GraphResult { Found = false };
        if (start.Id == goal.Id)
        {
            result.Nodes.Add(start);
            result.Found = true;
            return result;
        }
        var sides = new[] { new Side(start), new Side(goal) };
        Guid? meet = null;
        var visited = 2;
        for (var length = 0; length < maxLength && meet is null && !result.LimitReached; length++)
        {
            // Grow the smaller frontier by one level.
            var side = sides[0].Frontier.Count <= sides[1].Frontier.Count ? sides[0] : sides[1];
            var other = ReferenceEquals(side, sides[0]) ? sides[1] : sides[0];
            if (side.Frontier.Count == 0) break;
            var next = new List<GraphNode>();
            await HopAsync(side.Frontier, filter, cancellationToken, (node, end, row) =>
            {
                if (meet is not null) return true;
                var neighborId = row[SqlCompiler.NeighborId].AsGuid;
                if (side.Parents.ContainsKey(neighborId)) return true;
                if (visited >= limits.MaxNodes) return false;
                visited++;
                var neighbor = new GraphNode(end.ToEntityId, neighborId, Label(row), side.Depth + 1);
                side.Parents[neighborId] = (node, neighbor, Edge(end, node.Id, neighborId));
                next.Add(neighbor);
                if (other.Parents.ContainsKey(neighborId)) meet = neighborId;
                return true;
            }, result);
            side.Frontier = next;
            side.Depth++;
        }
        result.Truncated.Clear(); // a path answer reports only whether bounds were hit, not per-node omissions
        if (meet is not { } m)
        {
            result.Nodes.Add(start);
            result.Nodes.Add(goal);
            return result;
        }
        var head = sides[0].Chain(m);
        head.Reverse();
        var tail = sides[1].Chain(m);
        foreach (var (node, edge) in head)
        {
            if (edge is not null) result.Edges.Add(edge);
            result.Nodes.Add(node);
        }
        // The meeting node closes the head; the tail continues from it towards the goal.
        for (var i = 0; i < tail.Count; i++)
        {
            if (tail[i].Edge is { } e) result.Edges.Add(e);
            if (i + 1 < tail.Count) result.Nodes.Add(tail[i + 1].Node);
        }
        for (var i = 0; i < result.Nodes.Count; i++) result.Nodes[i] = result.Nodes[i] with { Depth = i };
        result.Found = true;
        return result;
    }

    /// <summary>One search direction of <see cref="PathAsync"/>: visited nodes with the node and edge they were reached through.</summary>
    private sealed class Side
    {
        public Side(GraphNode root)
        {
            Root = root;
            Parents[root.Id] = (null, root, null);
            Frontier = [root];
        }

        public GraphNode Root { get; }
        public Dictionary<Guid, (GraphNode? Previous, GraphNode Node, GraphEdge? Edge)> Parents { get; } = [];
        public List<GraphNode> Frontier { get; set; }
        public int Depth { get; set; }

        /// <summary>From <paramref name="id"/> back to the root: (node, edge to its predecessor).</summary>
        public List<(GraphNode Node, GraphEdge? Edge)> Chain(Guid id)
        {
            var chain = new List<(GraphNode, GraphEdge?)>();
            var current = Parents[id];
            while (true)
            {
                chain.Add((current.Node, current.Edge));
                if (current.Previous is not { } previous) break;
                current = Parents[previous.Id];
            }
            return chain;
        }
    }

    /// <summary>
    /// Reads one level: per frontier entity and allowed end, one batched statement per chunk. <paramref name="visit"/> returns false when a
    /// row could not be taken (limits); such rows and the fan-out remainder are reported as truncation.
    /// </summary>
    private async Task HopAsync(List<GraphNode> frontier, GraphFilter filter, CancellationToken cancellationToken,
        Func<GraphNode, RelationEnd, TypedValue[], bool> visit, GraphResult result)
    {
        foreach (var group in frontier.GroupBy(n => n.Entity, StringComparer.Ordinal))
        {
            var byId = group.ToDictionary(n => n.Id);
            foreach (var end in Ends(group.Key, filter))
            {
                foreach (var chunk in byId.Keys.Chunk(Chunk))
                {
                    var spec = compiler.BuildNeighbors(end, chunk, permissions, context, limits.FanOut);
                    var rows = await read(spec, cancellationToken);
                    var kept = new Dictionary<Guid, (long Total, int Kept)>();
                    foreach (var row in rows)
                    {
                        var source = row[SqlCompiler.NeighborSource].AsGuid;
                        if (!byId.TryGetValue(source, out var node)) continue;
                        var total = row[SqlCompiler.NeighborTotal].AsInt64;
                        kept.TryGetValue(source, out var k);
                        var taken = visit(node, end, row);
                        if (!taken) result.LimitReached = true;
                        kept[source] = (total, k.Kept + (taken ? 1 : 0));
                    }
                    foreach (var (source, (total, count)) in kept)
                        if (total > count)
                            result.Truncated.Add(new GraphTruncation(group.Key, source, end.Name, total - count));
                }
            }
        }
    }

    /// <summary>The traversable ends of <paramref name="entity"/> allowed by the filter.</summary>
    private IEnumerable<RelationEnd> Ends(string entity, GraphFilter filter) =>
        GraphRules.Traversable(Registry, permissions, entity).Where(e =>
            (filter.Direction == GraphDirection.Both || e.IsForward == (filter.Direction == GraphDirection.Out))
            && (filter.Relations is null || filter.Relations.Contains(e.Name) || filter.Relations.Contains(e.Relation.Id)));

    /// <summary>Every filter name must be the end name or id of a relation the caller may traverse; anything else is the same 400.</summary>
    private void CheckFilter(GraphFilter filter)
    {
        if (filter.Relations is null) return;
        foreach (var name in filter.Relations)
            if (!Registry.Relations.Any(r => (r.Name == name || r.InverseName == name || r.Id == name)
                && GraphRules.CanTraverse(permissions, r.End(RelationDirection.Forward))))
                throw new KeelQueryException($"Unknown relation '{(name.Length > 64 ? name[..64] : name)}'.");
    }

    /// <summary>The seed object as the caller sees it; unknown entity, missing or unreadable object ⇒ the same 404 as <c>GET {id}</c>.</summary>
    private async Task<GraphNode> SeedAsync(string entityId, Guid id, CancellationToken cancellationToken)
    {
        if (Registry.Find(entityId) is not { Kind: EntityKind.Entity } entity) throw new KeelNotFoundException("Unknown entity.");
        var p = permissions.For(entity);
        if (!p.CanRead) throw new KeelNotFoundException("Unknown entity.");
        var rows = await read(compiler.BuildDisplays(entity, [id], p, context), cancellationToken);
        if (rows.Count == 0) throw new KeelNotFoundException();
        var row = rows[0];
        return new GraphNode(entity.Id, id, row.Length > 1 && !row[1].IsNull ? row[1].ToString() : null, 0);
    }

    private static string? Label(TypedValue[] row) => row[SqlCompiler.NeighborLabel] is { IsNull: false } v ? v.ToString() : null;

    private static GraphEdge Edge(RelationEnd end, Guid from, Guid to) =>
        end.IsForward ? new GraphEdge(end.Relation.Id, from, to) : new GraphEdge(end.Relation.Id, to, from);
}

using Keel.Metadata;
using Keel.Query;
using Keel.Runtime;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests.Differential;

/// <summary>
/// Differential tests of collection criteria (any / all / count over the one-to-many <c>Movements</c> and the many-to-many
/// <c>Tags</c> of products): random trees mixing collection nodes with ordinary product criteria are compiled to SQL
/// (EXISTS / NOT EXISTS / scalar count with the CHILD read predicate and tenant inside the subquery) and evaluated in memory by
/// <see cref="CriteriaEvaluator"/> with a collection resolver that returns the elements the caller can read. Result sets and 400
/// messages must be identical for every caller, including callers whose child read predicate is object-restricted or FALSE.
/// </summary>
public sealed class CollectionDifferentialTests(KeelStack stack, ITestOutputHelper output)
{
    public const int Trees = 250;
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly EntityDescriptor SM = StockMovement.Descriptor;
    private static readonly EntityDescriptor TG = Tag.Descriptor;

    private static readonly Caller[] Callers =
    [
        new("admin", DemoTenants.Admin, SampleRoles.Administrator),
        new("sales-alice", DemoTenants.Alice, SampleRoles.Sales),
        new("viewer", DemoTenants.Victor, SampleRoles.Viewer),
        new("own-alice", DemoTenants.Alice, TestRoles.OwnProducts),   // cannot read movements or tags: collections are inaccessible
        new("inbound", DemoTenants.Alice, TestRoles.InboundOnly),     // movements restricted to Quantity > 0, tags unreadable
        new("green", DemoTenants.Alice, TestRoles.GreenTags),         // tags restricted to Color = green, movements unreadable
    ];

    public static TheoryData<string> CallerNames => [.. Callers.Select(c => c.Name)];

    private HttpClient Admin => stack.Client(DemoTenants.Admin, DemoTenants.TenantA, SampleRoles.Administrator);

    [Theory]
    [MemberData(nameof(CallerNames))]
    public async Task CollectionCriteria_SqlEqualsEvaluator(string callerName)
    {
        var caller = Callers.Single(c => c.Name == callerName);
        var tenant = DemoTenants.TenantA;
        var products = (await Admin.AllRows(P.Id, """{"take":1000}""")).Select(r => RowMaterializer.Row(P, r)).ToList();
        var categories = (await Admin.AllRows(Category.EntityId, """{"take":1000}""")).Select(r => RowMaterializer.Row(Category.Descriptor, r))
            .ToDictionary(r => (Guid)r[Category.Descriptor.KeyIndex]!);
        var movements = (await Admin.AllRows(SM.Id, """{"take":1000}""")).Select(r => RowMaterializer.Row(SM, r)).ToList();
        var tags = (await Admin.AllRows(TG.Id, """{"take":1000}""")).Select(r => RowMaterializer.Row(TG, r)).ToDictionary(r => (Guid)r[TG.KeyIndex]!);
        var links = new Dictionary<Guid, List<Guid>>();
        foreach (var p in products)
        {
            var id = (Guid)p[P.KeyIndex]!;
            var page = await (await Admin.PostJson($"/api/data/{P.Id}/{id}/collections/Tags/query", """{"take":1000,"select":["Id"]}""")).Json();
            links[id] = [.. page.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Id").GetGuid())];
        }
        Assert.True(movements.Count >= 50 && links.Values.Sum(l => l.Count) >= 20, "seeded movements / tag links missing");

        var oracle = new Oracle(caller, tenant, products, categories);
        var permissions = KeelStack.Security.For([caller.Role]);
        var system = new CriteriaEvaluator(KeelStack.Registry, oracle.Context);
        bool Readable(EntityDescriptor e, object?[] row) => permissions.For(e) is { CanRead: true } p && system.Matches(e, p.ReadPredicate, row);
        var inverse = SM.FindMember("ProductId")!.Index;
        IEnumerable<IReadOnlyList<object?>> Elements(CollectionDescriptor c, EntityDescriptor element, Guid owner) => c.Name switch
        {
            "Movements" => movements.Where(m => (Guid)m[inverse]! == owner && Readable(SM, m)),
            "Tags" => links.TryGetValue(owner, out var ids) ? ids.Select(i => tags[i]).Where(t => Readable(TG, t)) : [],
            _ => throw new InvalidOperationException(c.Name),
        };
        var evaluator = new CriteriaEvaluator(KeelStack.Registry, oracle.Context, oracle.References, Elements);

        var generator = new CriteriaGenerator(callerName.Aggregate(7, (h, c) => unchecked(h * 31 + c)), products, categories, invalid: false);
        var random = new Random(callerName.Length * 7919);
        var client = stack.Client(caller.User, tenant, caller.Role);
        int total = 0, errors = 0, partial = 0, failed = 0;
        var failures = new List<string>();
        for (var i = 0; i < Trees; i++)
        {
            var tree = Tree(random, generator, movements, tags.Values.ToList());
            var json = CriteriaJson.ToJson(tree);
            var node = CriteriaJson.Parse(json);
            string? error = null;
            HashSet<Guid>? expected = null;
            try
            {
                // Evaluate every product (validation never depends on the data), then keep the readable ones.
                var matches = products.Where(r => evaluator.Matches(P, node, r, oracle.Permissions)).Select(Oracle.Id).ToHashSet();
                expected = [.. oracle.Readable.Select(Oracle.Id).Where(matches.Contains)];
            }
            catch (KeelQueryException ex)
            {
                error = ex.Message;
            }
            var response = await client.PostJson(QueryUrl(P.Id), QueryRequestJson.ToJson(new QueryRequest { Filter = node, Select = ["Id"], Take = 1000 }));
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            total++;
            void Fail(string message)
            {
                failed++;
                if (failures.Count < 6) failures.Add($"#{i} {json}\n  {message}");
            }
            if (error is not null)
            {
                errors++;
                if (response.StatusCode != HttpStatusCode.BadRequest || body.GetProperty("detail").GetString() != error)
                    Fail($"expected 400 '{error}', got {(int)response.StatusCode}: {body}");
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK) { Fail($"expected 200, got {(int)response.StatusCode}: {body}"); continue; }
            var actual = body.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Id").GetGuid()).ToHashSet();
            if (expected!.Count > 0 && expected.Count < oracle.Readable.Count) partial++;
            if (!actual.SetEquals(expected))
                Fail($"only SQL: [{string.Join(", ", actual.Except(expected))}]\n  only evaluator: [{string.Join(", ", expected.Except(actual))}]");
        }
        output.WriteLine($"collections[{callerName}]: {total} trees, {errors} rejected (400), {partial} partial result sets, {failed} mismatches.");
        Assert.True(failed == 0, $"{failed} mismatches:\n" + string.Join("\n\n", failures));
        if (callerName is "admin" or "sales-alice" or "viewer") Assert.True(partial >= Trees / 5, $"too few partial result sets ({partial})");
    }

    /// <summary>A collection node (any / all / count over Movements or Tags with an optional element condition), sometimes negated
    /// or combined with an ordinary product tree; a few deliberately invalid shapes (unknown collection, unknown element field).</summary>
    private static CriteriaNode Tree(Random random, CriteriaGenerator generator, List<object?[]> movements, List<object?[]> tags)
    {
        CriteriaNode Collection()
        {
            var r = random.Next(100);
            if (r < 3) return new CollectionNode("Nope", CollectionOperator.Any);
            if (r < 5) return new CollectionNode("Movements", CollectionOperator.Any, new CompareNode("Bogus", CompareOperator.Eq, Operand.Of(1L)));
            var isTags = random.Next(3) == 0;
            CriteriaNode? where = random.Next(4) == 0 ? null : isTags ? TagWhere() : MovementWhere();
            var op = (CollectionOperator)random.Next(3);
            if (op == CollectionOperator.All && where is null) where = isTags ? TagWhere() : MovementWhere();
            return op == CollectionOperator.Count
                ? new CollectionNode(isTags ? "Tags" : "Movements", op, where, (CompareOperator)random.Next(6), random.Next(0, 5))
                : new CollectionNode(isTags ? "Tags" : "Movements", op, where);
        }
        CriteriaNode MovementWhere()
        {
            var m = movements[random.Next(movements.Count)];
            return random.Next(6) switch
            {
                0 => new CompareNode("Quantity", (CompareOperator)random.Next(6), Operand.Of((long)(int)m[SM.FindMember("Quantity")!.Index]!)),
                1 => new CompareNode("Quantity", random.Next(2) == 0 ? CompareOperator.Gt : CompareOperator.Lt, Operand.Of(0L)),
                2 => new NullCheckNode("Note", random.Next(2) == 0),
                3 => new CompareNode("WarehouseId", CompareOperator.Eq, Operand.Of((Guid)m[SM.FindMember("WarehouseId")!.Index]!)),
                4 => new CompareNode("MovedAt", random.Next(2) == 0 ? CompareOperator.Ge : CompareOperator.Lt,
                    Operand.Of((DateTimeOffset)m[SM.FindMember("MovedAt")!.Index]!)),
                _ => new GroupNode(GroupOperator.And, [new CompareNode("Quantity", CompareOperator.Ge, Operand.Of(-10L)), new NotNode(new NullCheckNode("Note", true))]),
            };
        }
        CriteriaNode TagWhere()
        {
            var t = tags[random.Next(tags.Count)];
            return random.Next(4) switch
            {
                0 => new CompareNode("Name", CompareOperator.Eq, Operand.Of((string)t[TG.FindMember("Name")!.Index]!)),
                1 => new CompareNode("Name", CompareOperator.Contains, Operand.Of(random.Next(2) == 0 ? "e" : "R")),
                2 => new CompareNode("Color", CompareOperator.Eq, Operand.Of("green")),
                _ => new NullCheckNode("Color", random.Next(2) == 0),
            };
        }
        var node = Collection();
        return random.Next(5) switch
        {
            0 => new NotNode(node),
            1 => new GroupNode(GroupOperator.And, [node, generator.Tree()]),
            2 => new GroupNode(GroupOperator.Or, [node, Collection()]),
            _ => node,
        };
    }
}

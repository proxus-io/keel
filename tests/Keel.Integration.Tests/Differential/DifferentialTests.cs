using System.Text;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests.Differential;

/// <summary>
/// (13) Differential tests: seeded random criteria trees are sent to the API (compiled to SQL, executed on PostgreSQL as keel_app)
/// and evaluated in memory by <see cref="Keel.Runtime.Evaluation.CriteriaEvaluator"/> over the full row set fetched as the
/// administrator. Result sets (and, for invalid trees, the 400 message) must be identical — for the administrator and through
/// the permission predicate path of every other role (Sales object criteria, object-only read, reference read predicates,
/// hidden members). Paging order, groups/aggregates and the write predicate are compared the same way.
/// </summary>
public sealed class DifferentialTests(KeelStack stack, DifferentialData data, ITestOutputHelper output) : IClassFixture<DifferentialData>
{
    public const int TreesPerCaller = 300;

    private static readonly Caller[] Callers =
    [
        new("admin", DemoTenants.Admin, SampleRoles.Administrator),
        new("sales-alice", DemoTenants.Alice, SampleRoles.Sales),
        new("own-alice", DemoTenants.Alice, TestRoles.OwnProducts),
        new("own-bob", DemoTenants.Bob, TestRoles.OwnProducts),
        new("catalog", DemoTenants.Alice, TestRoles.PublicCatalog),
        new("blind", DemoTenants.Alice, TestRoles.CategoryBlind),
        new("viewer", DemoTenants.Victor, SampleRoles.Viewer),
    ];

    public static TheoryData<string> CallerNames => [.. Callers.Select(c => c.Name)];

    private static Caller Find(string name) => Callers.Single(c => c.Name == name);

    private static int Seed(string text, int salt) => text.Aggregate(salt, (h, c) => unchecked(h * 31 + c));

    private sealed class Report(string title)
    {
        private readonly List<string> _failures = [];
        private int _failed;
        public int Total, Errors, Empty, Full, Partial;

        public void Fail(string message)
        {
            _failed++;
            if (_failures.Count < 8) _failures.Add(message);
        }

        public void AssertClean(ITestOutputHelper output)
        {
            output.WriteLine($"{title}: {Total} trees, {Errors} rejected (400), {Empty} empty, {Partial} partial, {Full} full result sets, {_failed} mismatches.");
            Assert.True(_failed == 0, $"{title}: {_failed} mismatches (first {_failures.Count}):\n" + string.Join("\n\n", _failures));
        }
    }

    private static string Body(CriteriaNode? filter, IReadOnlyList<SortSpec>? sort = null, int take = 1000, string? after = null,
        string? groupBy = null, IReadOnlyList<AggregateSpec>? aggregates = null) =>
        QueryRequestJson.ToJson(new QueryRequest
        {
            Filter = filter, Sort = sort ?? [], Select = groupBy is null && aggregates is null ? ["Id"] : null, Take = take, After = after,
            GroupBy = groupBy, Aggregates = aggregates ?? [],
        });

    /// <summary>Wire round trip of the generated tree: what the server parses is what the oracle evaluates.</summary>
    private static (CriteriaNode Node, string Json) Wire(CriteriaNode tree)
    {
        var json = CriteriaJson.ToJson(tree);
        return (CriteriaJson.Parse(json), json);
    }

    private async Task<(HttpStatusCode Status, JsonElement Json)> Post(HttpClient client, string body)
    {
        var response = await client.PostJson(QueryUrl(Product.EntityId), body);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    private async Task FiltersAsync(string callerName, Guid tenant, int trees, int salt)
    {
        var caller = Find(callerName);
        var (products, categories) = await data.LoadAsync(tenant);
        var oracle = new Oracle(caller, tenant, products, categories);
        var generator = new CriteriaGenerator(Seed(caller.Name, salt), products, categories);
        var client = stack.Client(caller.User, tenant, caller.Role);
        var report = new Report($"filters[{caller.Name}@{tenant.ToString()[..4]}]");
        for (var i = 0; i < trees; i++)
        {
            var (node, json) = Wire(generator.Tree());
            var (rows, error) = oracle.Filter(node);
            var (status, result) = await Post(client, Body(node));
            report.Total++;
            if (error is not null)
            {
                report.Errors++;
                if (status != HttpStatusCode.BadRequest || result.GetProperty("detail").GetString() != error)
                    report.Fail($"#{i} {json}\n  expected 400 '{error}', got {(int)status}: {result}");
                continue;
            }
            if (status != HttpStatusCode.OK) { report.Fail($"#{i} {json}\n  expected 200, got {(int)status}: {result}"); continue; }
            Assert.Equal(JsonValueKind.Null, result.GetProperty("next").ValueKind);
            var actual = result.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Id").GetGuid()).ToHashSet();
            var expected = rows!.Select(Oracle.Id).ToHashSet();
            if (expected.Count == 0) report.Empty++; else if (expected.Count == oracle.Readable.Count) report.Full++; else report.Partial++;
            if (!actual.SetEquals(expected))
                report.Fail($"#{i} {json}\n  only SQL: [{string.Join(", ", actual.Except(expected))}]\n  only evaluator: [{string.Join(", ", expected.Except(actual))}]");
        }
        report.AssertClean(output);
        // The generator must be meaningful: valid trees split the row set (unless the caller can read at most one row,
        // e.g. own-bob in tenant A where bob owns nothing), and only a minority of trees is rejected.
        if (oracle.Readable.Count > 1)
            Assert.True(report.Partial >= (report.Total - report.Errors) / 4, $"too few partial result sets ({report.Partial})");
        else
            Assert.Equal(report.Total - report.Errors, report.Empty + report.Full);
        Assert.InRange(report.Errors, 1, report.Total / 2);
    }

    [Theory]
    [MemberData(nameof(CallerNames))]
    public Task Filters_RichTenant_SqlEqualsEvaluator(string caller) => FiltersAsync(caller, DifferentialData.RichTenant, TreesPerCaller, 1);

    [Theory]
    [MemberData(nameof(CallerNames))]
    public Task Filters_SeededTenant_SqlEqualsEvaluator(string caller) => FiltersAsync(caller, DemoTenants.TenantA, 120, 2);

    /// <summary>
    /// Exhaustive (not sampled) string semantics on the multilingual rich tenant: every special/Unicode pattern and every name stem,
    /// in original, .NET-upper and .NET-lower case, with contains/startsWith/endsWith on Name and Category.Name, plus eq/lt on Name.
    /// </summary>
    [Theory]
    [InlineData("admin")]
    [InlineData("catalog")]
    public async Task UnicodeStringOperators_SqlEqualsEvaluator(string callerName)
    {
        var caller = Find(callerName);
        var tenant = DifferentialData.RichTenant;
        var (products, categories) = await data.LoadAsync(tenant);
        var oracle = new Oracle(caller, tenant, products, categories);
        var client = stack.Client(caller.User, tenant, caller.Role);
        var report = new Report($"unicode[{caller.Name}]");
        var values = CriteriaGenerator.Specials.Concat(DifferentialData.NameStems)
            .SelectMany(v => new[] { v, v.ToUpperInvariant(), v.ToLowerInvariant() }).Distinct(StringComparer.Ordinal).ToList();
        var nodes = new List<CriteriaNode>();
        foreach (var v in values)
        {
            foreach (var field in new[] { "Name", "Category.Name" })
            foreach (var op in new[] { CompareOperator.Contains, CompareOperator.StartsWith, CompareOperator.EndsWith })
                nodes.Add(new CompareNode(field, op, Operand.Of(v)));
            nodes.Add(new CompareNode("Name", CompareOperator.Lt, Operand.Of(v)));
        }
        nodes.AddRange(products.Select(p => (string)p[Product.Descriptor.FindMember("Name")!.Index]!).Distinct()
            .Select(n => new CompareNode("Name", CompareOperator.Eq, Operand.Of(n))));
        foreach (var tree in nodes)
        {
            var (node, json) = Wire(tree);
            var (rows, error) = oracle.Filter(node);
            Assert.Null(error);
            var (status, result) = await Post(client, Body(node));
            report.Total++;
            if (status != HttpStatusCode.OK) { report.Fail($"{json}\n  expected 200, got {(int)status}: {result}"); continue; }
            var actual = result.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Id").GetGuid()).ToHashSet();
            var expected = rows!.Select(Oracle.Id).ToHashSet();
            if (expected.Count == 0) report.Empty++; else if (expected.Count == oracle.Readable.Count) report.Full++; else report.Partial++;
            if (!actual.SetEquals(expected))
                report.Fail($"{json}\n  only SQL: {actual.Except(expected).Count()} rows, only evaluator: {expected.Except(actual).Count()} rows");
        }
        report.AssertClean(output);
        Assert.True(report.Partial > report.Total / 4, $"too few partial result sets ({report.Partial} of {report.Total})");
    }

    [Theory]
    [MemberData(nameof(CallerNames))]
    public async Task SortedKeysetPaging_SqlEqualsEvaluator(string callerName)
    {
        var caller = Find(callerName);
        var tenant = DifferentialData.RichTenant;
        var (products, categories) = await data.LoadAsync(tenant);
        var oracle = new Oracle(caller, tenant, products, categories);
        var generator = new CriteriaGenerator(Seed(caller.Name, 3), products, categories);
        var client = stack.Client(caller.User, tenant, caller.Role);
        var random = new Random(Seed(caller.Name, 4));
        var report = new Report($"paging[{caller.Name}]");
        for (var i = 0; i < 40; i++)
        {
            var (node, json) = random.Next(4) == 0 ? (null, "null") : Wire(generator.Tree());
            var sort = generator.Sort();
            var take = random.Next(1, 26);
            var (rows, error) = oracle.Filter(node);
            error ??= oracle.CheckSort(sort);
            var label = $"#{i} filter={json} sort=[{string.Join(",", sort.Select(s => s.Field + (s.Descending ? " desc" : "")))}] take={take}";
            report.Total++;
            var actual = new List<Guid>();
            string? after = null;
            var pages = 0;
            do
            {
                var (status, page) = await Post(client, Body(node, sort, take, after));
                if (error is not null)
                {
                    report.Errors++;
                    if (status != HttpStatusCode.BadRequest || page.GetProperty("detail").GetString() != error)
                        report.Fail($"{label}\n  expected 400 '{error}', got {(int)status}: {page}");
                    break;
                }
                if (status != HttpStatusCode.OK) { report.Fail($"{label}\n  page {pages}: {(int)status} {page}"); break; }
                var ids = page.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Id").GetGuid()).ToList();
                Assert.True(ids.Count <= take);
                actual.AddRange(ids);
                after = page.GetProperty("next").ValueKind == JsonValueKind.String ? page.GetProperty("next").GetString() : null;
                if (after is not null && ids.Count != take) report.Fail($"{label}\n  short page {pages} with a cursor");
            } while (after is not null && ++pages < 500);
            if (error is not null) continue;
            var expected = oracle.Order(rows!, sort).Select(Oracle.Id).ToList();
            if (!actual.SequenceEqual(expected))
                report.Fail($"{label}\n  SQL:       {string.Join(",", actual.Select(g => g.ToString()[..8]))}\n  evaluator: {string.Join(",", expected.Select(g => g.ToString()[..8]))}");
        }
        report.AssertClean(output);
    }

    [Theory]
    [MemberData(nameof(CallerNames))]
    public async Task GroupsAndAggregates_SqlEqualsEvaluator(string callerName)
    {
        var caller = Find(callerName);
        var tenant = DifferentialData.RichTenant;
        var (products, categories) = await data.LoadAsync(tenant);
        var oracle = new Oracle(caller, tenant, products, categories);
        var generator = new CriteriaGenerator(Seed(caller.Name, 5), products, categories);
        var client = stack.Client(caller.User, tenant, caller.Role);
        var resolver = new FieldResolver(KeelStack.Registry);
        AggregateSpec[] aggregates =
        [
            new("Id", AggregateFunction.Count), new("Price", AggregateFunction.Sum), new("Stock", AggregateFunction.Min),
            new("Stock", AggregateFunction.Sum), new("Name", AggregateFunction.Max),
        ];
        var report = new Report($"groups[{caller.Name}]");
        for (var i = 0; i < 40; i++)
        {
            var (node, json) = i % 5 == 0 ? (null, "null") : Wire(generator.Tree());
            var groupBy = i % 7 == 3 ? null : generator.Group();
            var (rows, error) = oracle.Filter(node);
            ResolvedField? group = null;
            if (error is null && groupBy is not null)
            {
                try { group = resolver.Resolve(Product.Descriptor, groupBy, oracle.Permissions, FieldUsage.Group); }
                catch (Keel.Runtime.KeelQueryException ex) { error = ex.Message; }
            }
            var (status, result) = await Post(client, Body(node, groupBy: groupBy, aggregates: aggregates));
            var label = $"#{i} filter={json} groupBy={groupBy}";
            report.Total++;
            if (error is not null)
            {
                report.Errors++;
                if (status != HttpStatusCode.BadRequest || result.GetProperty("detail").GetString() != error)
                    report.Fail($"{label}\n  expected 400 '{error}', got {(int)status}: {result}");
                continue;
            }
            if (status != HttpStatusCode.OK) { report.Fail($"{label}\n  {(int)status} {result}"); continue; }

            var expected = rows!
                .GroupBy(r => RowMaterializer.Canon(groupBy is null ? null : oracle.Value(r, groupBy, FieldUsage.Group)))
                .Select(g => (Key: groupBy is null ? null : oracle.Value(g.First(), groupBy, FieldUsage.Group), Rows: g.ToList()))
                .OrderBy(g => g.Key, Comparer<object?>.Create((a, b) => Oracle.CompareNullsLast(a, b, false)))
                .Select(g => Line(g.Key, g.Rows.Count, g.Rows.Select(r => (decimal)r[Product.Descriptor.FindMember("Price")!.Index]!).DefaultIfEmpty().Sum(),
                    g.Rows.Select(r => (int)r[Product.Descriptor.FindMember("Stock")!.Index]!).DefaultIfEmpty().Min(),
                    g.Rows.Sum(r => (long)(int)r[Product.Descriptor.FindMember("Stock")!.Index]!),
                    g.Rows.Select(r => (string)r[Product.Descriptor.FindMember("Name")!.Index]!).Max(Comparer<string>.Create(Keel.Runtime.Text.KeelText.Compare)), g.Rows.Count > 0))
                .ToList();
            if (groupBy is null && rows!.Count == 0) expected = [Line(null, 0, 0, 0, 0, null, false)];
            var actual = result.Groups().Select(g =>
            {
                var a = g.GetProperty("aggregates");
                object? key = group is null ? null : RowMaterializer.Value(group.DataType, g.GetProperty("key"));
                var count = g.GetProperty("count").GetInt64();
                Assert.Equal(count, a.GetProperty("Count(Id)").GetInt64());
                return count == 0
                    ? Line(key, 0, 0, 0, 0, null, Present(a))
                    : Line(key, (int)count, a.GetProperty("Sum(Price)").GetDecimal(), a.GetProperty("Min(Stock)").GetInt32(),
                        a.GetProperty("Sum(Stock)").GetInt64(), a.GetProperty("Max(Name)").GetString(), true);
            }).ToList();
            Assert.False(result.GetProperty("truncated").GetBoolean());
            if (!actual.SequenceEqual(expected))
                report.Fail($"{label}\n  SQL:       {string.Join(" | ", actual)}\n  evaluator: {string.Join(" | ", expected)}");
        }
        report.AssertClean(output);

        static bool Present(JsonElement a) => a.EnumerateObject().Any(p => p.Name != "Count(Id)" && p.Value.ValueKind != JsonValueKind.Null);
        static string Line(object? key, int count, decimal sum, int min, long sumStock, string? max, bool hasValues) =>
            hasValues
                ? $"{RowMaterializer.Canon(key)}: n={count} sum={RowMaterializer.Canon(sum)} min={min} sumStock={sumStock} max={max}"
                : $"{RowMaterializer.Canon(key)}: n={count} (no values)";
    }

    public static TheoryData<string> Writers => ["sales-alice", "own-alice", "own-bob", "admin"];

    [Theory]
    [MemberData(nameof(Writers))]
    public async Task WritePredicate_PatchSucceedsExactlyWhenEvaluatorAllows(string callerName)
    {
        var caller = Find(callerName);
        var tenant = DifferentialData.RichTenant;
        var (products, categories) = await data.LoadAsync(tenant);
        var oracle = new Oracle(caller, tenant, products, categories);
        var evaluator = new Keel.Runtime.Evaluation.CriteriaEvaluator(KeelStack.Registry, oracle.Context);
        var client = stack.Client(caller.User, tenant, caller.Role);
        var stock = Product.Descriptor.FindMember("Stock")!.Index;
        var readable = oracle.Readable.Select(Oracle.Id).ToHashSet();
        var report = new Report($"write[{caller.Name}]");
        int allowed = 0, denied = 0;
        foreach (var row in products)
        {
            var expected = readable.Contains(Oracle.Id(row)) && evaluator.Matches(Product.Descriptor, oracle.Permissions.WritePredicate, row);
            // Writing the current value: a no-op for the data, a full trip through the write predicate and the update re-check.
            var response = await client.PatchJson(DataUrl(Product.EntityId, Oracle.Id(row)), $"{{\"stock\":{row[stock]}}}");
            var text = await response.Content.ReadAsStringAsync();
            report.Total++;
            if (expected) allowed++; else denied++;
            var want = expected ? HttpStatusCode.OK : HttpStatusCode.NotFound;
            if (response.StatusCode != want) report.Fail($"{Oracle.Id(row)} owner={row[Product.Descriptor.FindMember("OwnerId")!.Index]}: expected {(int)want}, got {(int)response.StatusCode} {text}");
            else if (expected && caller.Role != SampleRoles.Administrator && text.Contains("\"Cost\"", StringComparison.Ordinal))
                report.Fail($"{Oracle.Id(row)}: response leaks Cost: {text}");
        }
        report.AssertClean(output);
        output.WriteLine($"write[{caller.Name}]: {allowed} allowed, {denied} denied");
        Assert.True(allowed > 0);
        if (caller.Role != SampleRoles.Administrator) Assert.True(denied > 0);
        Assert.Equal(products.Select(r => RowMaterializer.Canon(r[stock])), (await data.LoadAsync(tenant)).Products.Select(r => RowMaterializer.Canon(r[stock])));
    }
}

using Keel.Data.Postgres;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// The purchase order state machine over HTTP: the state member is owned (no direct writes for any role without <c>$setState</c>),
/// transitions run as bulk actions with guards and source states evaluated in SQL, permissions and object scope apply like for any
/// action, and the reason travels in the body into the hash-chained audit log.
/// </summary>
public sealed class StateMachineLeakTests(KeelStack stack)
{
    private const string Machine = "Inventory.PurchaseOrder.StateMachine.Status";
    private const int Draft = 0, Ordered = 1, Cancelled = 3;
    private static string Url(string transition) => "/api/actions/" + Machine + "." + transition;
    private static string Ids(params Guid[] ids) => "[" + string.Join(",", ids.Select(i => $"\"{i}\"")) + "]";

    private static Task<HttpResponseMessage> Run(HttpClient client, string transition, Guid[] ids, string? reason = null) =>
        client.PostJson(Url(transition), $$"""{"ids":{{Ids(ids)}}{{(reason is null ? "" : ",\"reason\":" + JsonSerializer.Serialize(reason))}}}""");

    private static async Task<JsonElement> ProblemJson(HttpResponseMessage response, HttpStatusCode expected) => await response.Json(expected);

    private static async Task<int> Status(Tenant t, Guid id) => (await t.GetAsync(PurchaseOrder.EntityId, id)).GetProperty("Status").GetInt32();

    /// <summary>A Draft order of a new supplier, with <paramref name="lines"/> lines (each a new product).</summary>
    private static async Task<Guid> OrderAsync(Tenant t, int lines, string? note = null)
    {
        var supplier = (await (await t.Manager.PostJson(DataUrl(Supplier.EntityId), $$"""{"name":"S{{Guid.NewGuid():N}}"}""")).Json(HttpStatusCode.Created))
            .GetProperty("Id").GetGuid();
        var items = new List<string>();
        for (var i = 0; i < lines; i++)
            items.Add($$"""{"ProductId":"{{await t.ProductAsync("p" + Guid.NewGuid().ToString("N")[..8], t.ManagerId)}}","Quantity":1,"UnitPrice":2}""");
        var noteJson = note is null ? "" : $",\"Note\":\"{note}\"";
        var json = await (await t.Manager.PostJson(DataUrl(PurchaseOrder.EntityId),
            $$"""{"SupplierId":"{{supplier}}"{{noteJson}},"Lines":[{{string.Join(",", items)}}]}"""))
            .Json(HttpStatusCode.Created);
        Assert.Equal(Draft, json.GetProperty("Status").GetInt32()); // initial state, set by the session (not creatable for callers)
        return json.GetProperty("Id").GetGuid();
    }

    [Fact]
    public async Task StateMember_CannotBeWrittenDirectly_ByAnyRole()
    {
        var t = new Tenant(stack);
        var order = await OrderAsync(t, 1);
        var sales = t.As(Guid.CreateVersion7(), SampleRoles.Sales);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        foreach (var client in new[] { t.Manager, sales, admin })
        {
            var problem = await ProblemJson(await client.PatchJson(DataUrl(PurchaseOrder.EntityId, order), """{"Status":"Ordered"}"""), HttpStatusCode.Forbidden);
            Assert.Equal("keel.forbidden.stateMember", problem.GetProperty("code").GetString());
        }
        Assert.Equal(Draft, await Status(t, order));
        var supplier = (await t.GetAsync(PurchaseOrder.EntityId, order)).GetProperty("SupplierId").GetGuid();
        var post = await admin.PostJson(DataUrl(PurchaseOrder.EntityId), $$"""{"SupplierId":"{{supplier}}","Status":"Closed"}""");
        Assert.Equal("keel.forbidden.stateMember", (await ProblemJson(post, HttpStatusCode.Forbidden)).GetProperty("code").GetString());

        // The meta says so: not writable, owned by the machine.
        var status = await MemberMeta(t.Manager, PurchaseOrder.Fields.Status);
        Assert.Equal((false, false, Machine), (status.GetProperty("canWrite").GetBoolean(), status.GetProperty("canCreate").GetBoolean(),
            status.GetProperty("stateMachine").GetString()));

        // AllowSetState: a direct change, audited as an ordinary update.
        var setter = t.As(Guid.CreateVersion7(), TestRoles.StateAdmin);
        Assert.True((await MemberMeta(setter, PurchaseOrder.Fields.Status)).GetProperty("canWrite").GetBoolean());
        await (await setter.PatchJson(DataUrl(PurchaseOrder.EntityId, order), """{"Status":"Cancelled"}""")).Json();
        Assert.Equal(Cancelled, await Status(t, order));
        Assert.Contains("Status", await stack.AdminScalarAsync(
            $"SELECT string_agg(changes, '|') FROM keel.audit_log WHERE object_id = '{order}' AND op = 2"));
    }

    [Fact]
    public async Task Guard_IsEvaluatedInSql_AndDrivesActions()
    {
        var t = new Tenant(stack);
        var empty = await OrderAsync(t, 0);
        var full = await OrderAsync(t, 1);
        Assert.DoesNotContain(Machine + ".Order", Actions(await t.GetAsync(PurchaseOrder.EntityId, empty)));
        Assert.Contains(Machine + ".Order", Actions(await t.GetAsync(PurchaseOrder.EntityId, full)));
        Assert.Contains(Machine + ".Cancel", Actions(await t.GetAsync(PurchaseOrder.EntityId, empty)));
        Assert.DoesNotContain(Machine + ".Receive", Actions(await t.GetAsync(PurchaseOrder.EntityId, full)));

        var failed = await ProblemJson(await Run(t.Manager, "Order", [empty, full]), HttpStatusCode.BadRequest);
        Assert.Equal([empty], failed.GetProperty("invalidIds").EnumerateArray().Select(e => e.GetGuid()));
        Assert.Equal((Draft, Draft), (await Status(t, empty), await Status(t, full)));

        var result = await (await Run(t.Manager, "Order", [full])).Json();
        Assert.Equal(1, result.GetProperty("affected").GetInt32());
        var placed = await t.GetAsync(PurchaseOrder.EntityId, full);
        Assert.Equal(Ordered, placed.GetProperty("Status").GetInt32());
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), placed.GetProperty("OrderDate").GetString()); // OnTransition
        Assert.Contains(Machine + ".Receive", Actions(placed));
        Assert.DoesNotContain(Machine + ".Order", Actions(placed));
    }

    [Fact]
    public async Task SourceState_IsChecked_BulkIsAllOrNothing()
    {
        var t = new Tenant(stack);
        var a = await OrderAsync(t, 1);
        var b = await OrderAsync(t, 1);
        var failed = await ProblemJson(await Run(t.Manager, "Receive", [a]), HttpStatusCode.BadRequest);
        Assert.Equal([a], failed.GetProperty("invalidIds").EnumerateArray().Select(e => e.GetGuid()));
        await (await Run(t.Manager, "Order", [a])).Json();
        // Mixed states: Receive fits a (Ordered) but not b (Draft) ⇒ nothing changes.
        failed = await ProblemJson(await Run(t.Manager, "Receive", [a, b]), HttpStatusCode.BadRequest);
        Assert.Equal([b], failed.GetProperty("invalidIds").EnumerateArray().Select(e => e.GetGuid()));
        Assert.Equal((Ordered, Draft), (await Status(t, a), await Status(t, b)));
        // Bulk over the same source state: both move in one commit.
        await (await Run(t.Manager, "Order", [b])).Json();
        Assert.Equal(2, (await (await Run(t.Manager, "Receive", [a, b])).Json()).GetProperty("affected").GetInt32());
    }

    [Fact]
    public async Task Permissions_DenyAction_ViewerAndObjectScope()
    {
        var t = new Tenant(stack);
        var order = await OrderAsync(t, 1);
        await (await Run(t.Manager, "Cancel", [order], "test")).Json();

        // Sales: transitions follow the write permission, except Reopen (DenyAction) — absent from meta, 403 on run.
        var sales = t.As(Guid.CreateVersion7(), SampleRoles.Sales);
        var salesActions = await TransitionNames(sales);
        Assert.Equal(["Order", "Receive", "Close", "Cancel"], salesActions);
        var denied = await ProblemJson(await Run(sales, "Reopen", [order]), HttpStatusCode.Forbidden);
        Assert.Equal("keel.forbidden.action", denied.GetProperty("code").GetString());
        Assert.Equal(Cancelled, await Status(t, order));
        Assert.Equal(["Order", "Receive", "Close", "Cancel", "Reopen"], await TransitionNames(t.Manager));

        // Viewer: read-only ⇒ no transitions at all, and running one is forbidden.
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        Assert.Empty(await TransitionNames(viewer));
        Assert.Equal("keel.forbidden.action",
            (await ProblemJson(await Run(viewer, "Reopen", [order]), HttpStatusCode.Forbidden)).GetProperty("code").GetString());

        // Object scope: a target outside the write predicate, or in another tenant, is "not found" exactly like a missing id.
        var mine = await OrderAsync(t, 1, note: "mine");
        var theirs = await OrderAsync(t, 1, note: "theirs");
        var own = t.As(Guid.CreateVersion7(), TestRoles.OwnOrders);
        var missing = await (await Run(own, "Order", [Guid.CreateVersion7()])).Problem(HttpStatusCode.NotFound);
        Assert.Equal(missing, await (await Run(own, "Order", [theirs])).Problem(HttpStatusCode.NotFound));
        Assert.Equal(missing, await (await Run(own, "Order", [mine, theirs])).Problem(HttpStatusCode.NotFound));
        var foreign = await OrderAsync(new Tenant(stack), 1);
        Assert.Equal(missing, await (await Run(t.Manager, "Order", [foreign])).Problem(HttpStatusCode.NotFound));
        await (await Run(own, "Order", [mine])).Json();
        Assert.Equal((Ordered, Draft), (await Status(t, mine), await Status(t, theirs)));
    }

    [Fact]
    public async Task Reason_IsRequired_Sanitized_AndAudited()
    {
        var t = new Tenant(stack);
        var order = await OrderAsync(t, 1);
        foreach (var reason in new[] { null, "   " })
        {
            var problem = await ProblemJson(await Run(t.Manager, "Cancel", [order], reason), HttpStatusCode.BadRequest);
            Assert.Equal("Enter a reason for 'Cancel'.", problem.GetProperty("errors").GetProperty("reason")[0].GetString());
            Assert.Equal("keel.stateMachine.reasonRequired", problem.GetProperty("errorCodes").GetProperty("reason")[0].GetString());
        }
        var tooLong = await ProblemJson(await Run(t.Manager, "Cancel", [order], new string('x', 501)), HttpStatusCode.BadRequest);
        Assert.True(tooLong.GetProperty("errors").TryGetProperty("reason", out _));
        Assert.Equal(Draft, await Status(t, order));
        var notString = await t.Manager.PostJson(Url("Cancel"), $$"""{"ids":{{Ids(order)}},"reason":5}""");
        Assert.Equal("'reason' must be a string or null.", await notString.Problem(HttpStatusCode.BadRequest));

        const string turkish = "Tedarikçi siparişi geri çekti: ğüşıöç İ";
        await (await Run(t.Manager, "Cancel", [order], "  " + turkish + "\u0007 ")).Json();
        Assert.Equal(Cancelled, await Status(t, order));
        Assert.Equal(turkish, await stack.AdminScalarAsync(
            $"SELECT DISTINCT reason FROM keel.audit_log WHERE object_id = '{order}' AND reason IS NOT NULL"));
        // One action row (the transition id) and one update row (Status Draft → Cancelled), both with the reason.
        Assert.Equal($"[{{\"a\":\"{Machine}.Cancel\"}}]", await stack.AdminScalarAsync(
            $"SELECT changes FROM keel.audit_log WHERE object_id = '{order}' AND op = 6"));
        await using var admin = NpgsqlDataSource.Create(stack.AdminConnectionString);
        Assert.True((await AuditVerifier.VerifyAsync(admin, t.Id, appRole: false)).Ok);

        var history = (await (await t.Manager.GetAsync($"/api/data/{PurchaseOrder.EntityId}/{order}/history")).Json()).GetProperty("entries");
        var action = history.EnumerateArray().First(e => e.GetProperty("op").GetString() == "action");
        Assert.Equal((Machine + ".Cancel", turkish), (action.GetProperty("action").GetString(), action.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task Meta_PublishesMachinesAndTransitions_NotGuards()
    {
        var entity = await EntityMeta(stack.Admin);
        var machine = entity.GetProperty("stateMachines").EnumerateArray().Single();
        Assert.Equal((Machine, "Status", "Draft"), (machine.GetProperty("id").GetString(), machine.GetProperty("member").GetString(),
            machine.GetProperty("initial").GetString()));
        Assert.Equal(["Draft:gray", "Ordered:blue", "Received:teal", "Cancelled:red", "Closed:green"],
            machine.GetProperty("states").EnumerateArray().Select(s => s.GetProperty("value").GetString() + ":" + s.GetProperty("color").GetString()));
        var cancel = entity.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("id").GetString() == Machine + ".Cancel");
        var transition = cancel.GetProperty("transition");
        Assert.Equal(["Draft", "Ordered"], transition.GetProperty("from").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(("Cancelled", true, "multiple"), (transition.GetProperty("to").GetString(), transition.GetProperty("requireReason").GetBoolean(),
            cancel.GetProperty("selection").GetString()));
        Assert.DoesNotContain("Lines", entity.GetProperty("actions").GetRawText(), StringComparison.Ordinal); // no guard in meta
        // Turkish captions come from the module catalog.
        var tr = new HttpRequestMessage(HttpMethod.Get, "/api/meta");
        tr.Headers.AcceptLanguage.ParseAdd("tr");
        var trMeta = await (await stack.Admin.SendAsync(tr)).Json();
        var trEntity = trMeta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == PurchaseOrder.EntityId);
        Assert.Equal("İptal et", trEntity.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("id").GetString() == Machine + ".Cancel")
            .GetProperty("caption").GetString());
        Assert.Contains("Kapatıldı", trEntity.GetProperty("stateMachines")[0].GetProperty("states").EnumerateArray()
            .Select(s => s.GetProperty("caption").GetString()));
    }

    [Fact]
    public async Task Meta_IsTrimmed_WhenTheStateIsUnreadable()
    {
        var t = new Tenant(stack);
        var blind = t.As(Guid.CreateVersion7(), TestRoles.StateBlind);
        var entity = await EntityMeta(blind);
        Assert.False(entity.TryGetProperty("stateMachines", out _));
        Assert.DoesNotContain(entity.GetProperty("members").EnumerateArray(), m => m.GetProperty("name").GetString() == "Status");
        var transitions = entity.GetProperty("actions").EnumerateArray().Where(a => a.GetProperty("id").GetString()!.StartsWith(Machine, StringComparison.Ordinal)).ToList();
        Assert.Equal(5, transitions.Count);
        Assert.All(transitions, a => Assert.False(a.TryGetProperty("transition", out _)));
        // The state stays invisible on objects too.
        var order = await OrderAsync(t, 1);
        Assert.False((await (await blind.GetAsync(DataUrl(PurchaseOrder.EntityId, order))).Json()).TryGetProperty("Status", out _));
    }

    // ----------------------------------------------------------------- helpers

    private static IEnumerable<string> Actions(JsonElement obj) => obj.GetProperty("$actions").EnumerateArray().Select(e => e.GetString()!);

    private static async Task<JsonElement> EntityMeta(HttpClient client) =>
        (await (await client.GetAsync("/api/meta")).Json()).GetProperty("entities").EnumerateArray()
            .Single(e => e.GetProperty("id").GetString() == PurchaseOrder.EntityId);

    private static async Task<JsonElement> MemberMeta(HttpClient client, string member) =>
        (await EntityMeta(client)).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == member);

    private static async Task<List<string>> TransitionNames(HttpClient client) =>
        [.. (await EntityMeta(client)).GetProperty("actions").EnumerateArray().Where(a => a.TryGetProperty("transition", out _))
            .Select(a => a.GetProperty("name").GetString()!)];
}

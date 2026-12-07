namespace Keel.Integration.Tests;

/// <summary>
/// Explain equals enforcement (design 5c §6 item 4): for every sample role × {Product, Customer, PurchaseOrder, SensorReading} × {read,
/// write, create, delete}, the explanation's decision and object flags match what the API does for a token with that role (GET
/// 200/404, PATCH of a writable member 200/403/404, DELETE 204/403/404, POST 403 or not, meta operations), member readable / writable match the meta's
/// <c>canRead</c> / <c>canWrite</c>, and runnable actions match the meta's action list. All in a fresh tenant (deletes included).
/// </summary>
public sealed class ExplainDifferentialTests(KeelStack stack)
{
    private static readonly string[] SampleRolesAll =
        [SampleRoles.Administrator, SampleRoles.Manager, SampleRoles.Sales, SampleRoles.Viewer, SampleRoles.SalesRep, SampleRoles.TelemetryOperator];

    private static readonly string[] Entities = [Product.EntityId, Customer.EntityId, PurchaseOrder.EntityId, SensorReading.EntityId];

    private sealed record Explained(string Result, JsonElement Json);

    private static async Task<Explained> ExplainAsync(HttpClient admin, string role, string entity, string op, Guid user, Guid? objectId = null,
        string? member = null, string? action = null)
    {
        var extra = (objectId is { } id ? $",\"objectId\":\"{id}\"" : "") + (member is null ? "" : $",\"member\":\"{member}\"")
            + (action is null ? "" : $",\"actionId\":\"{action}\"");
        var json = await (await admin.PostJson("/api/security/explain",
            $$"""{"roles":["{{role}}"],"userId":"{{user}}","entityId":"{{entity}}","operation":"{{op}}"{{extra}}}""")).Json();
        return new Explained(json.GetProperty("decision").GetProperty("result").GetString()!, json);
    }

    private static async Task<Guid> SupplierAsync(Tenant t) =>
        (await (await t.Manager.PostJson(Http.DataUrl(Supplier.EntityId), $$"""{"name":"S{{Guid.NewGuid():N}}"}""")).Json(HttpStatusCode.Created))
            .GetProperty("Id").GetGuid();

    private static string CreateBody(string entity, Guid owner, Guid supplier) => entity switch
    {
        _ when entity == Product.EntityId => $$"""{"name":"p{{Guid.NewGuid():N}}","sku":"{{Guid.NewGuid():N}}","price":1,"cost":1,"ownerId":"{{owner}}"}""",
        _ when entity == Customer.EntityId => $$"""{"name":"c","email":"c{{Guid.NewGuid():N}}@example.com"}""",
        _ => $$"""{"SupplierId":"{{supplier}}"}""", // Number: [AutoNumber]
    };

    private static async Task<Guid> CreateAsync(Tenant t, string entity, Guid owner, Guid supplier) =>
        (await (await t.Manager.PostJson(Http.DataUrl(entity), CreateBody(entity, owner, supplier))).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

    [Fact]
    public async Task Decisions_ObjectFlags_Members_AndActions_EqualTheApi()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var user = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var supplier = await SupplierAsync(t);
        var objects = new Dictionary<string, Guid[]>(StringComparer.Ordinal);
        foreach (var entity in Entities.Where(e => e != SensorReading.EntityId))
            objects[entity] = entity == Product.EntityId
                ? [await CreateAsync(t, entity, user, supplier), await CreateAsync(t, entity, other, supplier)]
                : [await CreateAsync(t, entity, user, supplier)];
        var checks = 0;
        foreach (var role in SampleRolesAll)
        {
            var client = t.As(user, role);
            var meta = await (await client.GetAsync("/api/meta")).Json();
            foreach (var entity in Entities)
            {
                var metaEntity = meta.GetProperty("entities").EnumerateArray().Where(e => e.GetProperty("id").GetString() == entity).Cast<JsonElement?>()
                    .FirstOrDefault();
                foreach (var op in new[] { "read", "write", "create", "delete" })
                {
                    var x = await ExplainAsync(admin, role, entity, op, user);
                    var metaAllows = metaEntity is { } me && me.GetProperty("operations").GetProperty(op).GetBoolean();
                    Assert.True(metaAllows == (x.Result != "denied"), $"{role} {entity} {op}: meta {metaAllows}, explain {x.Result}");
                    checks++;
                }
                if (entity == SensorReading.EntityId) continue;

                var list = await client.PostJson(Http.QueryUrl(entity), "{}");
                var read = await ExplainAsync(admin, role, entity, "read", user);
                Assert.True((list.StatusCode == HttpStatusCode.OK) == (read.Result != "denied"), $"{role} {entity} list {(int)list.StatusCode} vs {read.Result}");
                var create = await client.PostJson(Http.DataUrl(entity), CreateBody(entity, user, supplier));
                var canCreate = (await ExplainAsync(admin, role, entity, "create", user)).Result != "denied";
                Assert.True((create.StatusCode != HttpStatusCode.Forbidden) == canCreate, $"{role} {entity} create {(int)create.StatusCode}");

                foreach (var id in objects[entity])
                {
                    var probe = (await ExplainAsync(admin, role, entity, "read", user, id)).Json.GetProperty("object");
                    Assert.True(probe.GetProperty("found").GetBoolean());
                    var get = await client.GetAsync(Http.DataUrl(entity, id));
                    Assert.True((get.StatusCode == HttpStatusCode.OK) == probe.GetProperty("readable").GetBoolean(), $"{role} {entity} GET {(int)get.StatusCode}");
                    var patch = await client.PatchJson(Http.DataUrl(entity, id), entity == PurchaseOrder.EntityId ? """{"Note":"n"}""" : """{"Name":"renamed"}""");
                    Assert.True((patch.StatusCode == HttpStatusCode.OK) == probe.GetProperty("writable").GetBoolean(), $"{role} {entity} PATCH {(int)patch.StatusCode}");
                    checks += 2;
                }
                // Deletes on fresh copies (same owners), explained first.
                foreach (var owner in entity == Product.EntityId ? new[] { user, other } : [user])
                {
                    var id = await CreateAsync(t, entity, owner, supplier);
                    var deletable = (await ExplainAsync(admin, role, entity, "delete", user, id)).Json.GetProperty("object").GetProperty("deletable").GetBoolean();
                    var delete = await client.DeleteAsync(Http.DataUrl(entity, id));
                    Assert.True((delete.StatusCode == HttpStatusCode.NoContent) == deletable, $"{role} {entity} DELETE {(int)delete.StatusCode}");
                    checks++;
                }

                if (metaEntity is not { } m) continue;
                foreach (var member in m.GetProperty("members").EnumerateArray())
                {
                    var name = member.GetProperty("name").GetString()!;
                    var mx = (await ExplainAsync(admin, role, entity, "read", user, member: name)).Json.GetProperty("member");
                    Assert.True(member.GetProperty("canRead").GetBoolean() == mx.GetProperty("readable").GetBoolean(), $"{role} {entity}.{name} read");
                    Assert.True(member.GetProperty("canWrite").GetBoolean() == mx.GetProperty("writable").GetBoolean(), $"{role} {entity}.{name} write");
                    checks++;
                }
                var metaActions = m.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()!).ToHashSet();
                foreach (var action in KeelStack.Registry.ActionsOf(entity))
                {
                    var ax = await ExplainAsync(admin, role, entity, "execute", user, action: action.Id);
                    var runnable = ax.Json.GetProperty("action").GetProperty("allowed").GetBoolean() && m.GetProperty("operations").GetProperty("read").GetBoolean();
                    Assert.True(metaActions.Contains(action.Id) == runnable, $"{role} {action.Id}: meta {metaActions.Contains(action.Id)}, explain {runnable}");
                    checks++;
                }
            }
        }
        Assert.True(checks > 300, $"{checks} checks");
    }
}

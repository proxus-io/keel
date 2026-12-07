using System.Buffers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Keel.AspNetCore;
using Keel.AspNetCore.Auth;
using Keel.AspNetCore.Meta;
using Keel.Criteria;
using Keel.Data.ClickHouse;
using Keel.Data.Postgres.Ddl;
using Keel.Generated;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime;
using Keel.Runtime.Data;
using Keel.Runtime.Evaluation;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Keel.Tooling.Emit;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Sample.Inventory;
using Sample.Security;
using Sample.Telemetry;

[assembly: Keel.KeelHost]

// Native AOT canary: every check runs through the same code paths the API uses. Exit code = number of failed checks.
var failures = 0;
var checks = 0;
void Check(string name, bool ok, string? detail = null)
{
    checks++;
    if (!ok) failures++;
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}{(ok || detail is null ? "" : " — " + detail)}");
}
T? Try<T>(string name, Func<T> action)
{
    try
    {
        return action();
    }
    catch (Exception ex)
    {
        Check(name, false, ex.GetType().Name + ": " + ex.Message);
        return default;
    }
}

var tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
var alice = Guid.Parse("a0000000-0000-4000-8000-000000000002");
var context = new CriteriaContext(alice, tenant, new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));

// 1. Compile-time module composition + model registry + security engine.
var registry = new ModelRegistry(KeelModules.All);
Check("modules composed in dependency order", string.Join(",", registry.Modules.Select(m => m.Name)) == "Inventory,Telemetry,Security");
Check("18 entities", registry.Entities.Count == 18, registry.Entities.Count.ToString());
// XAF-style controllers: global + interface logic composed per entity, interface actions expanded, generated Assign (no reflection).
Check("global/interface logic composed and bound", registry.LogicOf(Tool.EntityId).Count == 3 && registry.LogicOf(Tool.EntityId).All(l => l.EntityId == Tool.EntityId)
    && registry.FindAction("Inventory.Forklift.Lock") is { Group: "Inventory.*.Lock" } && registry.FindAction("Inventory.App.Recount") is { IsApp: true });
var canaryTool = new Tool { Name = "Saw" };
Keel.Data.EntityValues.SetValue(canaryTool, "Locked", true);
Check("EntityValues.SetValue through generated Assign", canaryTool.Locked && Keel.Data.EntityValues.GetValue(canaryTool, "Name") as string == "Saw");
var citySource = Keel.Runtime.Query.DataSourceCriteria.Of(Site.Descriptor.FindMember("CityId")!);
Check("reference data source parsed and bound", citySource is not null && Site.Descriptor.FindMember("CityId")!.DataSourceParameters.SequenceEqual(["CountryId"])
    && Keel.Runtime.Json.CriteriaJson.ToJson(Keel.Runtime.Query.DataSourceCriteria.Bind(citySource, _ => null)) == """{"const":false}""");
Check("[EntityBase] members mapped first", string.Join(",", Inspection.Descriptor.Members.Take(4).Select(m => m.Name)) == "Id,CreatedAt,CreatedBy,ModifiedAt"
    && Inspection.Descriptor.FindMember("CreatedAt")!.Id == "Inventory.Inspection.CreatedAt");
using (var spanListener = new System.Diagnostics.ActivityListener
{
    ShouldListenTo = s => s.Name == Keel.Runtime.Diagnostics.KeelInstrumentation.Name,
    Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
})
{
    System.Diagnostics.ActivitySource.AddActivityListener(spanListener);
    using var span = Keel.Runtime.Diagnostics.KeelInstrumentation.StartStatement("postgresql", "SELECT 1");
    Check("Keel ActivitySource emits statement spans", span is { OperationName: "SELECT" } && (string?)span.GetTagItem("db.system") == "postgresql");
}
var engine = new SecurityEngine(registry, [.. KeelModules.All.SelectMany(m => m.Roles)]);
var sales = engine.For([SampleRoles.Sales]);
var product = Product.Descriptor;
var salesProduct = sales.For(product);
Check("Sales cannot read Product.Cost", !salesProduct.CanReadMember(Product.Fields.Cost) && salesProduct.CanReadMember(Product.Fields.Name));

// 2. Criteria + query JSON (handwritten Utf8JsonReader/Writer).
const string criteria = """{"and":[{"field":"Name","op":"contains","value":"drill"},{"field":"Price","op":"between","low":1,"high":100.5}]}""";
var node = Try("criteria parse", () => CriteriaJson.Parse(criteria));
Check("criteria JSON round-trip", node is not null && CriteriaJson.ToJson(CriteriaJson.Parse(CriteriaJson.ToJson(node))) == CriteriaJson.ToJson(node));
var request = Try("query parse", () => QueryRequestJson.Parse(
    """{"filter":{"field":"Category.Name","op":"eq","value":"Tools"},"sort":[{"field":"Price","desc":true}],"take":10}"""));

// 3. SQL compilation (PostgreSQL + ClickHouse), tenant + permission predicates, oracle-free errors, keyset cursor.
var options = new SqlCompilerOptions { CursorKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)] };
var pg = new SqlCompiler(registry, PostgresDialect.Instance, options);
var rows = Try("compile rows", () => pg.BuildRows(product, request!, salesProduct, context));
Check("rows SQL bound to tenant", rows is not null && rows.Sql.Contains("\"tenant_id\" = $1", StringComparison.Ordinal)
    && rows.Parameters[0].Value.AsGuid == tenant, rows?.Sql);
Check("rows SQL joins category", rows is not null && rows.Sql.Contains("LEFT JOIN", StringComparison.Ordinal));
string Error(string field)
{
    try
    {
        pg.BuildRows(product, new QueryRequest { Filter = new CompareNode(field, CompareOperator.Gt, Operand.Of(1)) }, salesProduct, context);
        return "no error";
    }
    catch (KeelQueryException ex)
    {
        return ex.Message.Replace(field, "?", StringComparison.Ordinal);
    }
}
Check("unknown == unreadable message", Error("Cost") == Error("Bogus") && Error("Cost") != "no error", Error("Cost"));
var cursor = rows?.Page?.CreateCursor([TypedValue.Decimal(10m), TypedValue.Guid(Guid.CreateVersion7())]);
Check("keyset cursor accepted", cursor is not null
    && Try("cursor", () => pg.BuildRows(product, new QueryRequest { Filter = request!.Filter, Sort = request.Sort, Take = 10, After = cursor }, salesProduct, context)) is not null);
var ch = new SqlCompiler(registry, ClickHouseDialect.Instance, options);
var tina = engine.For([SampleRoles.TelemetryOperator]);
var telemetry = Try("compile telemetry", () => ch.BuildRows(SensorReading.Descriptor,
    new QueryRequest { From = context.Now.AddDays(-1), To = context.Now, Take = 50 }, tina.For(SensorReading.Descriptor), context));
Check("ClickHouse SQL bound to tenant", telemetry is not null && telemetry.Sql.Contains("{p1:UUID}", StringComparison.Ordinal), telemetry?.Sql);

// 4. Body reader → INSERT; in-memory evaluator agrees with the permission predicate.
var body = Try("body reader", () => EntityBodyReader.Read(
    $$$"""{"name":"Drill","sku":"D-1","ownerId":"{{{alice}}}","price":"12.50","status":"Active","attributes":{"color":"red"}}""",
    product, salesProduct, BodyMode.Create));
var insert = body is null ? null : Try("compile insert", () => pg.BuildInsert(body, salesProduct, context));
Check("INSERT compiled", insert is not null && insert.Sql.StartsWith("INSERT INTO", StringComparison.Ordinal), insert?.Sql);
var evaluator = new CriteriaEvaluator(registry, context);
Check("evaluator: own product writable", body is not null && evaluator.Matches(product, salesProduct.WritePredicate, body.Values));

// 5. Generated accessors + RowBinary + JSON-array ingest encoding.
var buffer = new ArrayBufferWriter<byte>();
var sink = new RowBinarySink(SensorReading.Descriptor, buffer);
var reading = new SensorReading { DeviceId = Guid.CreateVersion7(), Metric = "temperature", Value = 21.5, Quality = 192, Timestamp = context.Now };
sink.BeginRow(tenant);
reading.Write(sink);
sink.EndRow();
Check("RowBinary row", sink.Rows == 1 && buffer.WrittenCount == 16 + 16 + 1 + 11 + 8 + 4 + 8, buffer.WrittenCount.ToString());
var ingest = new ArrayBufferWriter<byte>();
var ingested = Try("ingest encode", () => TelemetryIngest.Encode(Encoding.UTF8.GetBytes(
    $$"""[{"deviceId":"{{reading.DeviceId}}","metric":"humidity","value":40.25,"quality":1,"timestamp":"2026-12-04T10:00:00Z"}]"""),
    SensorReading.Descriptor, tina.For(SensorReading.Descriptor), context, ingest));
Check("ingest encoded 1 row", ingested == 1);
var typed = new TypedValueSink(product);
new Product { Name = "Saw", Sku = "S-1", OwnerId = alice, Price = 3.5m }.Write(typed);
Check("generated Write → TypedValueSink", typed.Values[product.FindMember(Product.Fields.Price)!.Index].AsDecimal == 3.5m);

// 6. Metadata, emitters, DDL.
var meta = new ArrayBufferWriter<byte>();
using (var w = new Utf8JsonWriter(meta)) MetaWriter.Write(w, registry, sales);
using (var doc = JsonDocument.Parse(meta.WrittenMemory))
{
    var entities = doc.RootElement.GetProperty("entities").EnumerateArray().Select(e => e.GetProperty("id").GetString()).ToList();
    Check("meta trimmed for Sales", entities.Contains(Product.EntityId) && !entities.Contains(Device.EntityId), string.Join(",", entities));
    var collections = doc.RootElement.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId)
        .GetProperty("collections").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList();
    Check("meta collections", collections.SequenceEqual(["Movements", "Tags"]), string.Join(",", collections));
}

// 6b. Collections: criteria SQL, typed handles, aggregated bodies, evaluator resolver.
Check("collection handle id", Product.Collections.Movements.Id == "Inventory.Product.Movements" && PurchaseOrder.Collections.Lines.Kind == CollectionKind.Aggregated);
var anySql = Try("collection criteria SQL", () => pg.BuildRows(product, new QueryRequest
{
    Filter = CriteriaJson.Parse("""{"collection":"Movements","op":"any","where":{"field":"Quantity","op":"lt","value":0}}"""),
}, salesProduct, context).Sql);
Check("collection criteria → EXISTS", anySql?.Contains("EXISTS (SELECT 1 FROM \"inventory\".\"stock_movement\" AS c1", StringComparison.Ordinal) == true, anySql);
var lines = Try("aggregated body", () => EntityBodyReader.Read(Encoding.UTF8.GetBytes(
    $$"""{"Lines":[{"ProductId":"{{Guid.NewGuid()}}","Quantity":2,"UnitPrice":1.5}]}"""), PurchaseOrder.Descriptor,
    sales.For(PurchaseOrder.Descriptor), BodyMode.Update, aggregated: true));
Check("aggregated body parsed", lines?.Collections.Single().Items.Single().Body?.Mode == BodyMode.Create);
var withMovements = new CriteriaEvaluator(registry, context, null, (_, _, _) => [new object?[StockMovement.Descriptor.Members.Count]]);
var keyed = new object?[product.Members.Count];
keyed[product.KeyIndex] = Guid.NewGuid();
Check("evaluator collection count", withMovements.Matches(product, Crit.Count("Movements", CompareOperator.Eq, 1), keyed));
// 6b. Views: fluent EntityViews from the manifest, layered diff JSON, merge + trim, appearance rules, variant state.
var views = Try("view registry", () => Keel.Runtime.Views.ViewRegistry.Build(registry,
    [new Keel.Runtime.Views.ViewLayer("app", "canary", Keel.Runtime.Views.ViewDiffJson.ParseLayer(
        """{"keelViews":1,"views":{"Inventory.Product.DetailView":[{"op":"move","id":"Cost","parent":"group:Identity","after":null}]}}"""))]));
var productDetail = views?.Find("Inventory.Product.DetailView");
Check("fluent views + app layer", productDetail?.Root.Children[0].Children[0].Id == "Cost" && views?.CodeIssues.Count == 0);
var viewer = engine.For([SampleRoles.Viewer]);
var trimmed = productDetail is null ? null : Keel.Runtime.Views.ViewTrimmer.Trim(registry, product, productDetail, viewer);
Check("view trimmed after merge", trimmed is not null && !trimmed.Root.Descendants().Any(n => n.Id == "Cost"));
var ops = Try("diff JSON", () => Keel.Runtime.Views.ViewDiffJson.ParseOps("""[{"op":"setProp","id":"Price","prop":"caption","value":"List price"}]"""));
Check("diff JSON round trip", ops is not null && Keel.Runtime.Views.ViewDiffJson.ToJson(ops).Contains("List price", StringComparison.Ordinal));
Check("appearance rules", views?.AppearanceOf(product.Id).Count == 3);
Try("variant state", () =>
{
    Keel.Runtime.Views.VariantStateJson.Validate("""{"v":1,"sort":[{"field":"Name","desc":true}],"columnFilters":{"a":{"b":[1]}},"columns":[{"id":"Name","pin":"left","width":120}],"totals":[{"field":"Price","fn":"sum"}]}""",
        new FieldResolver(registry), product, salesProduct, context);
    return true;
});
var viewMeta = Try("meta with layout", () =>
{
    using var buffer = new MemoryStream();
    using (var w = new Utf8JsonWriter(buffer)) MetaWriter.Write(w, registry, views!, sales);
    return Encoding.UTF8.GetString(buffer.ToArray());
});
Check("meta layout + appearance", viewMeta?.Contains("\"layout\"", StringComparison.Ordinal) == true && viewMeta.Contains("\"appearance\"", StringComparison.Ordinal));
Check("TypeScript emitter", TypeScriptEmitter.Emit(registry).Contains("ProductCreateSchema", StringComparison.Ordinal));
Check("OpenAPI emitter", OpenApiEmitter.Emit(registry, "Canary", "1").Contains("\"openapi\"", StringComparison.Ordinal));
Check("PostgreSQL DDL with forced RLS", PostgresDdl.Generate(registry).Contains("FORCE ROW LEVEL SECURITY", StringComparison.Ordinal));
Check("ClickHouse DDL", ClickHouseDdl.Generate(registry).Contains("MergeTree", StringComparison.Ordinal));

// 7. JWT: dev token creation and validation (Microsoft.IdentityModel.JsonWebTokens), claim mapping incl. realm_access.
var auth = new KeelAuthOptions { DevSigningKey = "aot-canary-signing-key-0123456789abcdef", Audience = "keel-api" };
var token = Try("dev token", () => KeelDevTokens.Create(auth, alice, tenant, [SampleRoles.Sales], "alice"));
var validation = token is null ? null : await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
{
    ValidIssuer = auth.DevIssuer,
    ValidAudience = auth.Audience,
    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(auth.DevSigningKey)),
    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
});
Check("dev token validates", validation?.IsValid == true, validation?.Exception?.Message);
var principal = new ClaimsPrincipal(validation?.ClaimsIdentity ?? new ClaimsIdentity());
Check("claims → CurrentUser", KeelClaims.TryGetUser(principal, auth, out var user) && user.TenantId == tenant && user.Roles.SequenceEqual([SampleRoles.Sales]));
var keycloak = new ClaimsPrincipal(new ClaimsIdentity(
    [new Claim("sub", alice.ToString()), new Claim("tenant_id", tenant.ToString()), new Claim("realm_access", """{"roles":["Sales","Viewer"]}""", "JSON")],
    "test"));
Check("realm_access.roles mapped", KeelClaims.TryGetUser(keycloak, auth, out var kc) && kc.Roles.SequenceEqual(["Sales", "Viewer"]));
Check("source-generated JSON", JsonSerializer.Serialize(new IngestResult(3), KeelJsonContext.Default.IngestResult) == """{"rows":3}""");

// 8. Audit trail, outbox payloads and exports (Area 4a): hashing, diff, payload JSON, RowBinary, CSV and XLSX (SpreadCheetah).
var auditRow = new Keel.Runtime.Audit.AuditRow(tenant, Guid.Parse("01a24500-0000-7000-8000-000000000001"),
    new DateTimeOffset(2026, 12, 4, 10, 30, 0, TimeSpan.Zero).AddTicks(1_234_560), Guid.Parse("33333333-3333-3333-3333-333333333333"), "Ayşe Yılmaz",
    Keel.Runtime.Audit.AuditOp.Update, Product.EntityId, Guid.Parse("44444444-4444-4444-4444-444444444444"), null, null,
    """[{"m":"Price","o":10,"n":12.5}]""", "price review", null);
var auditHash = Keel.Runtime.Audit.AuditHash.Row(auditRow);
Check("audit row hash (golden vector)", Convert.ToHexStringLower(auditHash) == "318caaf74319ebb08e1f91d6786534999b52d2392f7634d9dc5805434f41a155");
var diffBefore = new TypedValue[Product.Descriptor.Members.Count];
var diffAfter = new TypedValue[Product.Descriptor.Members.Count];
diffBefore[Product.Descriptor.FindMember("Price")!.Index] = TypedValue.Decimal(10m);
diffAfter[Product.Descriptor.FindMember("Price")!.Index] = TypedValue.Decimal(12.5m);
diffAfter[Product.Descriptor.FindMember("SupplierNotes")!.Index] = TypedValue.String("secret");
Check("audit diff", Keel.Runtime.Audit.AuditDiff.Changes(Product.Descriptor, Keel.Runtime.Audit.AuditOp.Update, diffBefore, diffAfter)
    == """[{"m":"Price","o":10,"n":12.5},{"m":"SupplierNotes","s":1}]""");
var payload = Keel.Runtime.Audit.AuditPayload.Write([(auditRow, auditHash)]);
Check("audit payload round trip", Keel.Runtime.Audit.AuditPayload.Read(Encoding.UTF8.GetBytes(payload)).Single().Row == auditRow);
Check("audit RowBinary", ClickHouseAuditSink.Encode([(auditRow, auditHash)]).Length > 100);
var changedEvent = new Keel.Events.EntityChanged(Product.EntityId, "update", [tenant]);
Check("entity.changed payload", Keel.Events.EntityChanged.Parse(changedEvent.ToJson()).Ids.Single() == tenant);
var exportColumns = new List<Keel.Runtime.Export.ExportColumn>
{
    new("Name", DataType.String, Product.Descriptor.FindMember("Name")), new("Price", DataType.Decimal, Product.Descriptor.FindMember("Price")),
    new("Released", DataType.Date, null), new("Updated", DataType.DateTime, null),
};
TypedValue[] exportRow = [TypedValue.String("=cmd"), TypedValue.Decimal(1234.5m), TypedValue.Date(new DateOnly(2026, 1, 2)), TypedValue.DateTime(context.Now)];
var csv = await Try<Task<string>>("csv export", async () =>
{
    using var stream = new MemoryStream();
    await using (var sink = new Keel.Runtime.Export.CsvRowSink(stream, TimeZoneInfo.Utc))
    {
        await sink.StartAsync(exportColumns, default);
        await sink.WriteRowAsync(exportRow, default);
        await sink.CompleteAsync(default);
    }
    return Encoding.UTF8.GetString(stream.ToArray());
})!;
Check("csv export (guard, invariant)", csv?.Contains("'=cmd,1234.5,2026-01-02,", StringComparison.Ordinal) == true, csv);
var xlsx = await Try<Task<byte[]>>("xlsx export", async () =>
{
    using var stream = new MemoryStream();
    await using (var sink = new Keel.AspNetCore.Http.XlsxRowSink(stream, TimeZoneInfo.Utc, "Products"))
    {
        await sink.StartAsync(exportColumns, default);
        await sink.WriteRowAsync(exportRow, default);
        await sink.CompleteAsync(default);
    }
    return stream.ToArray();
})!;
Check("xlsx export (SpreadCheetah)", xlsx is { Length: > 1000 } && xlsx[0] == (byte)'P' && xlsx[1] == (byte)'K', xlsx?.Length.ToString());

// Import readers (reflection-free XLSX over System.IO.Compression + XmlReader, CSV with a single-byte legacy encoding).
async Task<List<string>?> ReadTable(string name, byte[]? bytes, Keel.Runtime.Import.ImportFileFormat format)
{
    try
    {
        var cells = new List<string>();
        await using var reader = await Keel.Runtime.Import.TabularReaders.OpenAsync(new MemoryStream(bytes ?? []), format, new(Locale: "tr"),
            Keel.Runtime.Import.ImportLimits.Default, default);
        while (await reader.ReadAsync(default) is { } row) cells.AddRange(row.Cells.Select(c => c.Display));
        return cells;
    }
    catch (Exception ex)
    {
        Check(name, false, ex.GetType().Name + ": " + ex.Message);
        return null;
    }
}
var importedXlsx = await ReadTable("import xlsx reader", xlsx, Keel.Runtime.Import.ImportFileFormat.Xlsx);
Check("import xlsx reader (round trip of the export)", importedXlsx is not null && importedXlsx.Contains("Name") && importedXlsx.Contains("=cmd"),
    importedXlsx is null ? null : string.Join("|", importedXlsx));
var legacyCsv = Keel.Runtime.Import.LegacyEncodings.Windows1254.GetBytes("Ad;Şehir\r\nİğne;Ağrı\r\n");
var importedCsv = await ReadTable("import csv reader", legacyCsv, Keel.Runtime.Import.ImportFileFormat.Csv);
Check("import csv reader (windows-1254, ';')", importedCsv is not null && importedCsv.SequenceEqual(["Ad", "Şehir", "İğne", "Ağrı"]),
    importedCsv is null ? null : string.Join("|", importedCsv));

// Real-time invalidations: NOTIFY codec, per-subscriber filter, hub JSON and the .NET 10 SSE result (string items are written raw).
var liveBatch = new Keel.Runtime.Live.LiveBatch(tenant, alice,
    [new Keel.Runtime.Live.LiveGroup(Product.EntityId, Keel.Runtime.Live.LiveOp.Update, [tenant], [42], [Product.Descriptor.FindMember("Cost")!.Index])]);
var livePayloads = Keel.Runtime.Live.LiveCodec.Encode(liveBatch);
Check("live NOTIFY codec round trip", livePayloads.Count == 1 && Keel.Runtime.Live.LiveCodec.Decode(livePayloads[0]) is { } decodedLive
    && decodedLive.Groups.Single().Versions!.Single() == 42 && Keel.Runtime.Live.LiveCodec.Decode("{\"v\":1}") is null);
Check("live filter hides unreadable member changes", Keel.Runtime.Live.LiveFilter.For(liveBatch.Groups[0], sales, false, registry) is null
    && Keel.Runtime.Live.LiveFilter.For(liveBatch.Groups[0], engine.For([SampleRoles.Manager]), true, registry) is { Self: true, Ids.Count: 1 });
var liveRow = SensorReading.Descriptor.Members.Select(m => Keel.Runtime.Query.TypedValue.Null(m.DataType)).ToArray();
liveRow[SensorReading.Descriptor.FindMember("Value")!.Index] = Keel.Runtime.Query.TypedValue.Double(21.5);
liveRow[SensorReading.Descriptor.TimeIndex] = Keel.Runtime.Query.TypedValue.DateTime(context.Now);
var liveRows = Keel.Runtime.Live.TelemetryLiveCodec.EncodeRows(tenant, new(tenant, SensorReading.Descriptor, [liveRow]));
var liveCoalescer = new Keel.Runtime.Live.TelemetryCoalescer("k", Keel.Runtime.Live.TelemetryLiveMode.Window);
liveCoalescer.Add(1, "Value", 21.5);
Check("live telemetry relay codec and coalescer", liveRows is [var liveRowPayload]
    && Keel.Runtime.Live.TelemetryLiveCodec.Decode(liveRowPayload, registry) is Keel.Runtime.Live.TelemetryRelayRows { Rows.Rows: [var decodedRow] }
    && decodedRow[SensorReading.Descriptor.FindMember("Value")!.Index].AsDouble == 21.5
    && liveCoalescer.Flush() == "{\"key\":\"k\",\"seq\":1,\"t\":[1],\"values\":{\"Value.min\":[21.5],\"Value.max\":[21.5],\"Value\":[21.5]}}");
var sse = await Try<Task<string>>("sse result", async () =>
{
    var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
    using var body = new MemoryStream();
    http.Response.Body = body;
    http.RequestServices = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
    static async IAsyncEnumerable<System.Net.ServerSentEvents.SseItem<string>> Items()
    {
        await Task.Yield();
        yield return new("{\"heartbeat\":25}", "hello") { ReconnectionInterval = TimeSpan.FromSeconds(3) };
        yield return new(Keel.AspNetCore.Live.LiveHub.ClientJson(new(Product.EntityId, "update", null, null, false)), "change") { EventId = "1" };
    }
    await Microsoft.AspNetCore.Http.TypedResults.ServerSentEvents(Items()).ExecuteAsync(http);
    return http.Response.ContentType + "\n" + Encoding.UTF8.GetString(body.ToArray());
})!;
Check("sse result writes raw events", sse is not null && sse.StartsWith("text/event-stream", StringComparison.Ordinal)
    && sse.Contains("event: change\ndata: {\"entity\":\"Inventory.Product\",\"op\":\"update\",\"ids\":null,\"versions\":null,\"self\":false}\nid: 1\n\n", StringComparison.Ordinal)
    && sse.Contains("retry: 3000", StringComparison.Ordinal), sse);

// MCP core (Keel.Mcp): JSON-RPC framing, tool listing with a writer-built schema, a tool call and the parse error, all reflection-free.
var mcp = await Try<Task<string>>("mcp server", async () =>
{
    var handler = new CanaryMcpHandler();
    async Task<string> Send(string json) =>
        Encoding.UTF8.GetString((await Keel.Mcp.McpServer.HandleAsync(Encoding.UTF8.GetBytes(json), handler, CancellationToken.None)).Json ?? []);
    return string.Join("\n", await Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}"""),
        await Send("""[{"jsonrpc":"2.0","id":2,"method":"tools/list"},{"jsonrpc":"2.0","method":"notifications/initialized"}]"""),
        await Send("""{"jsonrpc":"2.0","id":"c","method":"tools/call","params":{"name":"echo","arguments":{"text":"Ağrı"}}}"""),
        await Send("{broken"));
})!;
Check("mcp server (initialize, batch tools/list, tools/call, parse error)", mcp is not null
    && mcp.Contains("\"protocolVersion\":\"2025-06-18\"", StringComparison.Ordinal)
    && mcp.Contains("\"inputSchema\":{\"type\":\"object\"}", StringComparison.Ordinal)
    && mcp.Contains("\"text\":\"Ağrı\"", StringComparison.Ordinal)
    && mcp.Contains("\"code\":-32700", StringComparison.Ordinal), mcp);

Console.WriteLine($"aot-canary: {checks - failures}/{checks} checks passed");
return failures;

/// <summary>A minimal MCP handler for the canary.</summary>
internal sealed class CanaryMcpHandler : Keel.Mcp.IMcpHandler
{
    public Keel.Mcp.McpServerInfo Info { get; } = new("canary", "Canary", "1", null);

    public ValueTask<IReadOnlyList<Keel.Mcp.McpTool>> ListToolsAsync(CancellationToken cancellationToken) => new([
        new Keel.Mcp.McpTool("echo", "Echo", "Echoes text.", w =>
        {
            w.WriteStartObject();
            w.WriteString("type", "object");
            w.WriteEndObject();
        }, new Keel.Mcp.McpToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true)),
    ]);

    public ValueTask<Keel.Mcp.McpToolResult> CallToolAsync(string name, JsonElement arguments, CancellationToken cancellationToken) =>
        new(new Keel.Mcp.McpToolResult(arguments.GetProperty("text").GetString()!));

    public ValueTask<IReadOnlyList<Keel.Mcp.McpResource>> ListResourcesAsync(CancellationToken cancellationToken) => new([]);

    public ValueTask<IReadOnlyList<Keel.Mcp.McpResourceTemplate>> ListResourceTemplatesAsync(CancellationToken cancellationToken) => new([]);

    public ValueTask<Keel.Mcp.McpResourceContents?> ReadResourceAsync(string uri, CancellationToken cancellationToken) =>
        new((Keel.Mcp.McpResourceContents?)null);
}

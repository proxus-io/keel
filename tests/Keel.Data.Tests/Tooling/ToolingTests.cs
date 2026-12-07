using System.Diagnostics;
using System.Text.Json;
using Keel.Data.ClickHouse;
using Keel.Data.Postgres.Ddl;
using Keel.Tooling;
using Keel.Tooling.Emit;

namespace Keel.Data.Tests.Tooling;

public sealed class ToolingTests
{
    [Fact]
    public void Typescript_contains_ids_dtos_enums_and_zod_schemas()
    {
        var ts = TypeScriptEmitter.Emit(Registry);
        Assert.Equal(ts, TypeScriptEmitter.Emit(Registry)); // deterministic
        Assert.Contains("import { z } from \"zod\";", ts, StringComparison.Ordinal);
        Assert.Contains("  Product: \"Inventory.Product\",", ts, StringComparison.Ordinal);
        Assert.Contains("    Cost: \"Inventory.Product.Cost\",", ts, StringComparison.Ordinal);
        Assert.Contains("export const ProductStatus = {\n  \"Draft\": 0,\n  \"Active\": 1,\n  \"Discontinued\": 2,\n} as const;", ts, StringComparison.Ordinal);
        Assert.Contains("export const ShadeCaptions: Readonly<Record<Shade, string>> = {\n  \"1\": \"Bright red\",", ts, StringComparison.Ordinal);
        Assert.Contains("  \"Category.Name\"?: string | null;", ts, StringComparison.Ordinal);
        Assert.Contains("  Name: z.string().max(200).regex(/\\S/, \"Required\"),", ts, StringComparison.Ordinal);
        Assert.Contains("  Price: z.number().min(0).max(1000000).optional(),", ts, StringComparison.Ordinal);
        Assert.Contains("  OwnerId: z.guid(),", ts, StringComparison.Ordinal);
        Assert.Contains("  Attributes: z.json().nullable().optional(),", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("UpdatedAt: z.", ts, StringComparison.Ordinal); // ReadOnly: not in payloads
        Assert.Contains("export const SensorReadingCreateSchema", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("SensorReadingUpdateSchema", ts, StringComparison.Ordinal); // append-only
        Assert.Contains("  \"TelemetryOperator\": \"TelemetryOperator\",", ts, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Emitted_typescript_compiles_with_tsc_and_zod_4()
    {
        var npm = FindOnPath(OperatingSystem.IsWindows() ? "npm.cmd" : "npm");
        if (npm is null) Assert.Skip("npm is not installed; the TypeScript compile check needs Node.js.");
        var root = Environment.GetEnvironmentVariable("KEEL_TS_SCRATCH") is { Length: > 0 } s ? s : Path.Combine(AppContext.BaseDirectory, "ts-check");
        Directory.CreateDirectory(root);
        if (!File.Exists(Path.Combine(root, "node_modules", "typescript", "bin", "tsc")) || !Directory.Exists(Path.Combine(root, "node_modules", "zod")))
        {
            await File.WriteAllTextAsync(Path.Combine(root, "package.json"), """{"name":"keel-ts-check","private":true,"type":"module"}""");
            var (code, output) = await RunAsync(npm, ["install", "--no-audit", "--no-fund", "--silent", "typescript@5", "zod@4"], root, TimeSpan.FromMinutes(4));
            if (code != 0) Assert.Skip("npm install typescript@5 zod@4 failed (offline?): " + output);
        }
        var dir = Path.Combine(root, "case-" + Guid.NewGuid().ToString("N")[..8]);
        Assert.Equal(0, await KeelCommands.RunAsync(["keel", "emit", "ts", dir], Registry, new KeelSettings(_ => null), TextWriter.Null));
        await File.WriteAllTextAsync(Path.Combine(dir, "usage.ts"), """
                                                                    import { ProductCreateSchema, ProductStatus, ProductStatusCaptions, ProductMeta, type Product, ShadeCaptions } from "./keel.g.js";
                                                                    const ok = ProductCreateSchema.safeParse({ Name: "Widget", Sku: "W", OwnerId: "11111111-1111-1111-1111-111111111111", Status: ProductStatus.Active });
                                                                    const bad = ProductCreateSchema.safeParse({ Name: " ", Sku: "W", OwnerId: "x", Bogus: 1 });
                                                                    const row: Product = { Id: "id", Name: "n", "Category.Name": null, Status: 2 };
                                                                    export const results: [boolean, boolean, string, string, string] = [ok.success, bad.success, ProductStatusCaptions[row.Status!], ProductMeta.fields.Cost, ShadeCaptions[7]];
                                                                    """);
        var tsc = Path.Combine(root, "node_modules", "typescript", "bin", "tsc");
        var (tscCode, tscOutput) = await RunAsync("node", [tsc, "--noEmit", "--strict", "--target", "es2022", "--module", "nodenext",
            "--moduleResolution", "nodenext", "--skipLibCheck", Path.Combine(dir, "keel.g.ts"), Path.Combine(dir, "usage.ts")], root, TimeSpan.FromMinutes(2));
        Assert.True(tscCode == 0, tscOutput);
    }

    [Fact]
    public void Openapi_is_valid_31_json_with_generic_endpoints_and_entity_schemas()
    {
        var text = OpenApiEmitter.Emit(Registry, "Test", "9.9.9");
        Assert.Equal(text, OpenApiEmitter.Emit(Registry, "Test", "9.9.9"));
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        Assert.Equal("3.1.0", root.GetProperty("openapi").GetString());
        var paths = root.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/meta", out _));
        Assert.True(paths.GetProperty("/api/data/Inventory.Product/query").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/data/Inventory.Product/lookup").TryGetProperty("get", out _));
        var item = paths.GetProperty("/api/data/Inventory.Product/{id}");
        Assert.True(item.TryGetProperty("get", out _) && item.TryGetProperty("patch", out _) && item.TryGetProperty("delete", out _));
        Assert.True(paths.GetProperty("/api/data/Inventory.Product").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/telemetry/Telemetry.SensorReading").TryGetProperty("post", out _));
        Assert.False(paths.TryGetProperty("/api/data/Telemetry.SensorReading/{id}", out _));

        var schemas = root.GetProperty("components").GetProperty("schemas");
        var product = schemas.GetProperty("Product").GetProperty("properties");
        Assert.Equal("""["string","null"]""", Compact(product.GetProperty("Category.Name").GetProperty("type")));
        Assert.Equal("[0,1,2]", Compact(product.GetProperty("Status").GetProperty("enum")));
        // Product has entity logic (OnCreated sets OwnerId): only [Required] members are required on create.
        Assert.Equal("""["Name","Sku"]""", Compact(schemas.GetProperty("ProductCreate").GetProperty("required")));
        Assert.True(paths.GetProperty("/api/data/Inventory.Product/new").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty("/api/actions/{actionId}").TryGetProperty("post", out _));
        Assert.True(schemas.TryGetProperty("PriceAdjustment", out _));
        Assert.False(schemas.GetProperty("ProductUpdate").GetProperty("properties").TryGetProperty("Id", out _));

        // Every $ref resolves.
        foreach (var r in Refs(root))
            Assert.True(schemas.TryGetProperty(r["#/components/schemas/".Length..], out _), r);
    }

    [Fact]
    public async Task Commands_emit_files_and_report_failures_with_exit_codes()
    {
        var dir = Scratch("cmd");
        var settings = new KeelSettings(new Dictionary<string, string?> { [KeelSettings.Keys.DatabaseDirectory] = Path.Combine(dir, "db") });
        var output = new StringWriter();
        Assert.Equal(-1, await KeelCommands.RunAsync(["serve"], Registry, settings, output));
        Assert.False(await KeelCommands.TryRunAsync([], Registry, settings, output));
        Assert.Equal(0, await KeelCommands.RunAsync(["keel", "emit", "ddl", dir], Registry, settings, output));
        Assert.Equal(PostgresDdl.Generate(Registry), await File.ReadAllTextAsync(Path.Combine(dir, "postgres.sql")));
        Assert.Contains("ENGINE = MergeTree", await File.ReadAllTextAsync(Path.Combine(dir, "clickhouse.sql")), StringComparison.Ordinal);
        Assert.Equal(0, await KeelCommands.RunAsync(["keel", "emit", "openapi", Path.Combine(dir, "api", "openapi.json")], Registry, settings, output));
        Assert.True(File.Exists(Path.Combine(dir, "api", "openapi.json")));
        // No migration history yet: diff and apply refuse (naming the absolute directory) instead of silently starting a second
        // history or reporting "up to date"; --init starts one, and is refused once a history exists.
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "migrate", "diff", "init"], Registry, settings, output));
        Assert.Contains($"No migration history at '{Path.Combine(dir, "db")}'", output.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(dir, "db")));
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "migrate", "apply"], Registry, settings, output));
        Assert.Equal(0, await KeelCommands.RunAsync(["keel", "migrate", "diff", "init", "--init"], Registry, settings, output));
        Assert.Contains("Database directory: " + Path.Combine(dir, "db"), output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "migrate", "diff", "again", "--init"], Registry, settings, output));
        Assert.Contains("already has a migration history", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "migrate", "diff", "again", "--bogus"], Registry, settings, output));
        Assert.Equal(0, await KeelCommands.RunAsync(["keel", "migrate", "diff", "again"], Registry, settings, output));
        Assert.Contains("No changes.", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "migrate", "diff", "Bad-Name"], Registry, settings, output));
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "migrate", "apply"], Registry, settings, output)); // no connection string
        Assert.Contains("Missing setting 'ConnectionStrings:KeelOwner'", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "frobnicate"], Registry, settings, output));
        Assert.Equal(0, await KeelCommands.RunAsync(["keel", "--version"], Registry, settings, output));
        Assert.Contains("keel " + KeelCommands.Version + " (.NET ", output.ToString(), StringComparison.Ordinal);
        Assert.NotEmpty(KeelCommands.Version);
    }

    [Fact]
    public void ClickHouse_ddl_orders_by_tenant_dimensions_and_time_with_codecs_and_ttl()
    {
        // SensorReading has a business zone: the columns derived at ingest follow the members.
        var ddl = ClickHouseDdl.CreateTable(SensorReading.Descriptor);
        Assert.Equal("""
            CREATE TABLE IF NOT EXISTS `telemetry`.`sensor_reading`
            (
                `tenant_id` UUID,
                `device_id` UUID CODEC(ZSTD(1)),
                `metric` LowCardinality(String) CODEC(ZSTD(1)),
                `value` Float64 CODEC(Gorilla, ZSTD(1)),
                `quality` Int32 CODEC(ZSTD(1)),
                `timestamp` DateTime64(3, 'UTC') CODEC(DoubleDelta, ZSTD(1)),
                `business_zone` LowCardinality(String) DEFAULT '' CODEC(ZSTD(1)),
                `work_calendar` LowCardinality(String) DEFAULT '' CODEC(ZSTD(1)),
                `production_date` Nullable(Date32) DEFAULT NULL CODEC(ZSTD(1)),
                `shift` LowCardinality(String) DEFAULT '' CODEC(ZSTD(1))
            )
            ENGINE = MergeTree
            PARTITION BY toYYYYMM(`timestamp`)
            ORDER BY (`tenant_id`, `device_id`, `metric`, `timestamp`)
            TTL toDateTime(`timestamp`) + INTERVAL 365 DAY DELETE
            SETTINGS non_replicated_deduplication_window = 1000
            """.ReplaceLineEndings("\n"), ddl);
    }

    private static string Compact(JsonElement e)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer)) e.WriteTo(w);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static IEnumerable<string> Refs(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (p.Name == "$ref") yield return p.Value.GetString()!;
                foreach (var r in Refs(p.Value)) yield return r;
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray())
                foreach (var r in Refs(item)) yield return r;
        }
    }

    private static string? FindOnPath(string file) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists);

    private static async Task<(int Code, string Output)> RunAsync(string file, string[] args, string workingDirectory, TimeSpan timeout)
    {
        var info = new ProcessStartInfo(file) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            return (-1, "timed out");
        }
        return (process.ExitCode, await stdout + await stderr);
    }
}

using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keel.Data.ClickHouse;
using Keel.Data.Postgres;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;
using Sample.Inventory;
using Sample.Telemetry;

namespace Sample.Host.Seeding;

/// <summary>
/// <c>keel seed</c>: demo data for both tenants of the local stack, written through the generated accessors —
/// PostgreSQL rows via <see cref="KeelRepository{T}"/> as <c>keel_app</c> (RLS + tenant predicate), sensor readings as RowBinary
/// blocks. Ids are deterministic per tenant; a tenant that already has data is skipped, so the command is re-runnable.
/// Tenant A: products owned by alice (20), admin (10) and sam (10, product index % 4 == 3); tenant B: products owned by bob.
/// A tenant seeded before sam existed gets his products re-assigned on the next run (<see cref="EnsureOwnersAsync"/>).
/// </summary>
internal static partial class DemoSeed
{
    public const int DevicesPerTenant = 5;
    public const int ReadingsPerSeries = 5_000; // 5 devices × 2 metrics × 5 000 × 2 tenants = 100 000 readings
    private static readonly string[] Metrics = ["temperature", "humidity"];
    private static readonly string[] CategoryNames = ["Electronics", "Tools", "Office", "Garden", "Safety"];
    private static readonly string[] Cities = ["Istanbul", "Ankara", "Izmir"];
    private static readonly string[] Countries = ["TR", "DE", "NL", "US"];

    public static async Task<int> RunAsync(ModelRegistry registry, IConfiguration configuration, TextWriter output)
    {
        var appConnection = configuration["ConnectionStrings:KeelApp"];
        var chEndpoint = configuration["Keel:ClickHouse:Endpoint"];
        if (string.IsNullOrEmpty(appConnection) || string.IsNullOrEmpty(chEndpoint))
        {
            await output.WriteLineAsync("keel: seeding needs ConnectionStrings:KeelApp and Keel:ClickHouse:Endpoint.");
            return 1;
        }
        var watch = Stopwatch.StartNew();
        await using var dataSource = new KeelPostgresDataSource(appConnection);
        var compiler = new SqlCompiler(registry, PostgresDialect.Instance);
        using var http = new HttpClient();
        var clickHouse = new ClickHouseClient(http, new ClickHouseOptions
        {
            Endpoint = new Uri(chEndpoint),
            User = configuration["Keel:ClickHouse:User"] ?? "default",
            Password = configuration["Keel:ClickHouse:Password"],
        });
        var now = DateTimeOffset.UtcNow;
        foreach (var (tenant, owners) in new[]
                 {
                     (DemoTenants.TenantA, new[] { DemoTenants.Alice, DemoTenants.Admin, DemoTenants.Alice, DemoTenants.Sam }),
                     (DemoTenants.TenantB, new[] { DemoTenants.Bob }),
                 })
        {
            var context = new CriteriaContext(owners[0], tenant, now);
            var devices = await SeedPostgresAsync(dataSource, compiler, context, owners, output);
            await SeedPurchasingAsync(dataSource, compiler, context, output);
            await SeedReadingsAsync(clickHouse, tenant, devices, now, output);
        }
        await output.WriteLineAsync($"Seed complete in {watch.ElapsedMilliseconds} ms.");
        return 0;
    }

    private static async Task<List<Guid>> SeedPostgresAsync(KeelPostgresDataSource ds, SqlCompiler compiler, CriteriaContext ctx,
        Guid[] owners, TextWriter output)
    {
        var tenant = ctx.TenantId;
        var devices = Enumerable.Range(0, DevicesPerTenant).Select(i => Id(tenant, "device", i)).ToList();
        var categories = new KeelRepository<Category>(ds, compiler);
        if (await categories.GetAsync(ctx, Id(tenant, "category", 0)) is not null)
        {
            var moved = await EnsureOwnersAsync(new KeelRepository<Product>(ds, compiler), ctx, owners);
            await output.WriteLineAsync($"Tenant {tenant}: PostgreSQL data already present, skipped" + (moved > 0 ? $" ({moved} product owners updated)." : "."));
            return devices;
        }
        var random = new Random(tenant.GetHashCode());
        for (var i = 0; i < CategoryNames.Length; i++)
            await categories.InsertAsync(ctx, new Category
            {
                Id = Id(tenant, "category", i), Name = CategoryNames[i], Code = CategoryNames[i][..3].ToUpperInvariant(),
                Description = $"{CategoryNames[i]} products",
            });

        var warehouses = new KeelRepository<Warehouse>(ds, compiler);
        for (var i = 0; i < Cities.Length; i++)
            await warehouses.InsertAsync(ctx, new Warehouse
            {
                Id = Id(tenant, "warehouse", i), Name = $"{Cities[i]} DC", Code = $"WH-{i + 1:00}", City = Cities[i],
            });

        var products = new KeelRepository<Product>(ds, compiler);
        for (var i = 0; i < 40; i++)
        {
            var price = Math.Round((decimal)(random.NextDouble() * 900 + 10), 2);
            await products.InsertAsync(ctx, new Product
            {
                Id = Id(tenant, "product", i),
                Name = $"{CategoryNames[i % CategoryNames.Length]} item {i + 1:000}",
                Sku = $"SKU-{tenant.ToString("N")[..4]}-{i + 1:0000}",
                Price = price,
                Cost = Math.Round(price * 0.6m, 2),
                Stock = random.Next(0, 500),
                Status = (ProductStatus)(i % 3),
                CategoryId = i % 7 == 6 ? null : Id(tenant, "category", i % CategoryNames.Length),
                OwnerId = owners[i % owners.Length],
                ReleasedOn = i % 4 == 0 ? null : new DateOnly(2025, 1, 1).AddDays(i * 9),
                Attributes = i % 2 == 0 ? Json($"{{\"color\":\"{(i % 4 == 0 ? "red" : "blue")}\",\"weightKg\":{i % 10 + 1}}}") : null,
                UpdatedAt = ctx.NowUtc,
            });
        }

        var customers = new KeelRepository<Customer>(ds, compiler);
        for (var i = 0; i < 20; i++)
            await customers.InsertAsync(ctx, new Customer
            {
                Id = Id(tenant, "customer", i), Name = $"Customer {i + 1:00}", Email = $"customer{i + 1}@example.com",
                Country = Countries[i % Countries.Length], CreditLimit = i % 5 == 0 ? null : 1000m * (i % 5),
            });

        var movements = new KeelRepository<StockMovement>(ds, compiler);
        for (var i = 0; i < 100; i++)
            await movements.InsertAsync(ctx, new StockMovement
            {
                Id = Id(tenant, "movement", i), ProductId = Id(tenant, "product", i % 40), WarehouseId = Id(tenant, "warehouse", i % Cities.Length),
                Quantity = random.Next(-50, 100), MovedAt = ctx.NowUtc.AddHours(-i * 6), Note = i % 10 == 0 ? "Inventory count" : null,
            });

        var deviceRepository = new KeelRepository<Device>(ds, compiler);
        for (var i = 0; i < devices.Count; i++)
            await deviceRepository.InsertAsync(ctx, new Device
            {
                Id = devices[i], Name = $"Sensor {i + 1:00}", SerialNumber = $"SN-{tenant.ToString("N")[..4]}-{i + 1:000}",
                WarehouseId = Id(tenant, "warehouse", i % Cities.Length), InstalledOn = new DateOnly(2025, 6, 1).AddDays(i),
            });
        await output.WriteLineAsync($"Tenant {tenant}: 5 categories, 3 warehouses, 40 products, 20 customers, 100 stock movements, {devices.Count} devices.");
        return devices;
    }

    /// <summary>Re-applies the owner rotation to the seeded products (idempotent); returns the number of products changed.</summary>
    private static async Task<int> EnsureOwnersAsync(KeelRepository<Product> products, CriteriaContext ctx, Guid[] owners)
    {
        var moved = 0;
        for (var i = 0; i < 40; i++)
        {
            if (await products.GetAsync(ctx, Id(ctx.TenantId, "product", i)) is not { } product
                || product.OwnerId == owners[i % owners.Length]) continue;
            product.OwnerId = owners[i % owners.Length];
            await products.UpdateAsync(ctx, product);
            moved++;
        }
        return moved;
    }

    private static async Task SeedReadingsAsync(ClickHouseClient client, Guid tenant, List<Guid> devices, DateTimeOffset now, TextWriter output)
    {
        var table = ClickHouseDdl.TableName(SensorReading.Descriptor);
        var existing = await client.QueryScalarAsync($"SELECT count() FROM {table} WHERE tenant_id = toUUID('{tenant:D}')",
            default, ClickHouseTenantPolicy.Setting(tenant)); // the host's restricted user sees only the tenant named by the setting
        if (existing != "0")
        {
            await output.WriteLineAsync($"Tenant {tenant}: {existing} sensor readings already present, skipped.");
            return;
        }
        var end = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddHours(now.UtcDateTime.Hour);
        var columns = RowBinarySink.Columns(SensorReading.Descriptor).ToArray();
        var random = new Random(tenant.GetHashCode() ^ 0x5eed);
        var total = 0;
        foreach (var device in devices)
        {
            var buffer = new ArrayBufferWriter<byte>(1 << 20);
            var sink = new RowBinarySink(SensorReading.Descriptor, buffer);
            foreach (var metric in Metrics)
            {
                var baseline = metric == "temperature" ? 21.0 : 45.0;
                for (var i = 0; i < ReadingsPerSeries; i++)
                {
                    var reading = new SensorReading
                    {
                        DeviceId = device, Metric = metric,
                        Value = Math.Round(baseline + Math.Sin(i / 60.0) * 3 + random.NextDouble(), 3),
                        Quality = random.Next(0, 100) < 98 ? 192 : 0,
                        Timestamp = end.AddMinutes(-2 * (ReadingsPerSeries - i)),
                    };
                    sink.BeginRow(tenant);
                    reading.Write(sink);
                    sink.EndRow();
                }
            }
            await client.InsertRowBinaryAsync(table, columns, buffer.WrittenMemory, $"seed:{tenant:N}:{device:N}:{end:yyyyMMddHH}");
            total += sink.Rows;
        }
        await output.WriteLineAsync($"Tenant {tenant}: {total} sensor readings ({end.AddMinutes(-2 * ReadingsPerSeries):u} .. {end:u}).");
    }

    /// <summary>Deterministic id per (tenant, kind, index): re-running the seed addresses the same rows.</summary>
    private static Guid Id(Guid tenant, string kind, int index)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{tenant:N}/{kind}/{index}"), hash);
        hash[7] = (byte)((hash[7] & 0x0F) | 0x80); // version 8 (custom), little-endian field layout of System.Guid
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // RFC variant
        return new Guid(hash[..16]);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

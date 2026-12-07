using Keel.Data.Postgres;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;
using Sample.Inventory;

namespace Sample.Host.Seeding;

/// <summary>
/// Area 2 demo data (collections): tags linked to products (many-to-many), suppliers and purchase orders with aggregated lines.
/// Written through a system <see cref="KeelSession"/>, so entity logic runs (order totals) and links use the session API. Skipped when
/// the tenant already has the first tag, so it also upgrades tenants seeded before these entities existed.
/// </summary>
internal static partial class DemoSeed
{
    private static readonly string[] TagNames = ["Bestseller", "Fragile", "Imported", "Eco"];
    private static readonly string[] TagColors = ["red", "orange", "blue", "green"];
    private static readonly string[] SupplierNames = ["Anadolu Tools", "Rhein Components", "Delta Office Supply"];

    private static async Task SeedPurchasingAsync(KeelPostgresDataSource ds, SqlCompiler compiler, CriteriaContext ctx, TextWriter output)
    {
        var tenant = ctx.TenantId;
        var executor = new PostgresExecutor(ds, compiler);
        await using (var probe = KeelSession.CreateSystem(executor, tenant, "demo seed (probe)", ctx.Now))
        {
            if (await probe.GetAsync<Tag>(Id(tenant, "tag", 0)) is not null)
            {
                await output.WriteLineAsync($"Tenant {tenant}: tags, suppliers and purchase orders already present, skipped.");
                return;
            }
        }

        await using (var session = KeelSession.CreateSystem(executor, tenant, "demo seed (tags, suppliers)", ctx.Now))
        {
            for (var i = 0; i < TagNames.Length; i++)
            {
                var tag = (Tag)session.Create(Tag.Descriptor, Id(tenant, "tag", i)).Object;
                tag.Name = TagNames[i];
                tag.Color = TagColors[i];
            }
            for (var i = 0; i < SupplierNames.Length; i++)
            {
                var supplier = (Supplier)session.Create(Supplier.Descriptor, Id(tenant, "supplier", i)).Object;
                supplier.Name = SupplierNames[i];
                supplier.Email = $"orders{i + 1}@supplier.example";
                supplier.Country = Countries[i % Countries.Length];
            }
            await session.CommitAsync();
        }

        var links = 0;
        await using (var session = KeelSession.CreateSystem(executor, tenant, "demo seed (product tags)", ctx.Now))
        {
            // Every product gets 0–2 tags (index pattern), e.g. product 0: Bestseller; product 1: Fragile + Imported; product 3: none.
            for (var i = 0; i < 40; i++)
            {
                if (await session.GetAsync<Product>(Id(tenant, "product", i)) is not { } product) continue;
                var tags = (i % 4) switch
                {
                    0 => new[] { 0 },
                    1 => [1, 2],
                    2 => [3],
                    _ => [],
                };
                if (tags.Length > 0)
                    links += await session.LinkAsync(product, Product.Collections.Tags, tags.Select(t => Id(tenant, "tag", t)));
            }
            await session.CommitAsync();
        }

        await using (var session = KeelSession.CreateSystem(executor, tenant, "demo seed (purchase orders)", ctx.Now))
        {
            for (var o = 0; o < 3; o++)
            {
                var order = (PurchaseOrder)session.Create(PurchaseOrder.Descriptor, Id(tenant, "purchase-order", o)).Object;
                // Number: [AutoNumber], assigned by the commit (PO-{yyyy}-0001..0003 per tenant).
                order.SupplierId = Id(tenant, "supplier", o);
                order.Status = (PurchaseOrderStatus)(o % 3);
                order.OrderDate = DateOnly.FromDateTime(ctx.NowUtc.UtcDateTime).AddDays(-7 * (3 - o));
                order.Note = o == 0 ? "Quarterly restock" : null;
                for (var l = 0; l < 2 + o % 2; l++)
                {
                    var productIndex = (o * 5 + l * 3) % 40;
                    var product = await session.GetAsync<Product>(Id(tenant, "product", productIndex));
                    var line = (PurchaseOrderLine)session.Create(PurchaseOrderLine.Descriptor, Id(tenant, $"purchase-order-{o}-line", l)).Object;
                    line.OrderId = order.Id;
                    line.ProductId = Id(tenant, "product", productIndex);
                    line.Quantity = 5 * (l + 1) + o;
                    line.UnitPrice = product?.Cost ?? 10m;
                }
            }
            await session.CommitAsync();
        }
        await output.WriteLineAsync($"Tenant {tenant}: {TagNames.Length} tags ({links} product links), {SupplierNames.Length} suppliers, 3 purchase orders with lines.");
    }
}

namespace DemoCenter.Module;

/// <summary>4 categories (one Internal) and 6 products in Acme (P-001 .. P-006, so the sample file updates two); 2 products in Globex.</summary>
public sealed class ProductSeed : IDemoSeed
{
    public string Feature => "integration.import";
    public int Version => 1;

    public static Guid CategoryId(int n) => DemoSeeds.Id("7a100000", n);
    public static Guid ProductId(int n) => DemoSeeds.Id("7a200000", n);

    private static readonly (string Code, string Name, bool Internal)[] Categories =
        [("ELK", "Elektronik", false), ("MOB", "Mobilya", false), ("KRT", "Kırtasiye", false), ("DAH", "Dahili", true)];

    private static readonly (string Name, int Category, decimal Price, decimal Cost, int Stock)[] Products =
    [
        ("Kablosuz mouse", 1, 450m, 210m, 40), ("Ofis sandalyesi", 2, 3_200m, 1_900m, 12), ("Defter A4", 3, 35m, 12m, 300),
        ("USB-C hub", 1, 890m, 420m, 25), ("Çalışma masası", 2, 5_400m, 3_100m, 6), ("Test cihazı", 4, 12_000m, 8_000m, 2),
    ];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using (var session = context.System(DemoTenants.Acme, "demo seed products"))
        {
            for (var i = 0; i < Categories.Length; i++)
            {
                var c = context.Create<ProductCategory>(session, CategoryId(i + 1));
                (c.Code, c.Name, c.Internal) = Categories[i];
            }
            for (var i = 0; i < Products.Length; i++)
            {
                var (name, category, price, cost, stock) = Products[i];
                var p = context.Create<Product>(session, ProductId(i + 1));
                p.Code = $"P-{i + 1:000}";
                p.Name = name;
                p.CategoryId = CategoryId(category);
                p.Price = price;
                p.Cost = cost;
                p.Stock = stock;
                p.Status = ProductStatus.Active;
                p.ReleasedOn = new DateOnly(2026, 1 + i, 1);
            }
            await session.CommitAsync(cancellationToken);
        }
        await using (var session = context.System(DemoTenants.Globex, "demo seed products"))
        {
            for (var i = 1; i <= 2; i++)
            {
                var p = context.Create<Product>(session, DemoSeeds.Id("7a200001", i));
                p.Code = $"P-{i:000}";
                p.Name = $"Globex product {i}";
                p.Price = 10m * i;
                p.Cost = 5m * i;
            }
            await session.CommitAsync(cancellationToken);
        }
    }
}

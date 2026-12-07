using System.Globalization;
using System.Text;
using Keel.Metadata;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests.Differential;

/// <summary>
/// The data of the differential tests: a dedicated tenant with edge-case products (LIKE metacharacters in strings, case variants,
/// NULLs in every nullable member, extreme ints/decimals/dates, a category code readable by <see cref="TestRoles.PublicCatalog"/>),
/// created once through the API; plus the seeded tenant A. Rows are always re-read as the administrator (<see cref="LoadAsync"/>).
/// </summary>
public sealed class DifferentialData(KeelStack stack) : IAsyncLifetime
{
    public static readonly Guid RichTenant = Guid.Parse("33333333-3333-4333-8333-333333333333");
    public static readonly Guid OtherOwner = Guid.Parse("a0000000-0000-4000-8000-0000000000ff");
    public const int RichProducts = 160;

    /// <summary>
    /// Strings with LIKE metacharacters, backslashes and case variants, plus Turkish (İ ı Ş ş Ğ ğ Ü ü Ö ö Ç ç), German (ß ẞ),
    /// accented Latin, Greek/Cyrillic, decomposed accents, fullwidth and supplementary characters (Keel.Runtime.Text.KeelText
    /// semantics: code point order, simple-lowercase pattern matching).
    /// </summary>
    public static readonly string[] NameStems =
    [
        "Drill", "drill", "DRILL", "Saw", "50% off", "a_b", "a%b", "axb", "under_score", @"back\slash", "Ab", "aB", "x", "Zed", "zed",
        "%", "_", "100%", "Mixed Case Name", "it's", "a\\%b",
        "İstanbul", "istanbul", "ISTANBUL", "ıspanak", "Işık", "IŞIK", "işçi", "Şişli Şube", "ŞİŞLİ", "Ağrı Dağı", "ĞÜÖÇ", "güzel çiçek",
        "Öğütücü", "ÜRÜN", "Straße", "STRASSE", "Großhandel", "GROẞHANDEL", "Ärger", "ÖL", "Crème Brûlée", "CRÈME", "Ñandú", "Ångström",
        "Œuvre", "ΣΊΣΥΦΟΣ", "добро", "Cafe\u0301", "Café", "Ａｂｃ", "😀 Emoji", "𐐀 Deseret", "\uE000 private",
    ];

    public static readonly decimal[] Prices = [0m, 0.0001m, 1m, 9.99m, 10m, 10.5m, 10.50m, 99.9999m, 100m, 250.25m, 999999.9999m, 1000000m];
    public static readonly decimal[] Costs = [-5.5m, 0m, 0.01m, 3m, 7.125m, 1234.5678m, 12345678901234.5678m, -99999999999999.9999m];
    public static readonly int[] Stocks = [int.MinValue, -10, -1, 0, 1, 7, 42, 1000, int.MaxValue];

    public HttpClient Admin(Guid tenant) => stack.Client(DemoTenants.Admin, tenant, SampleRoles.Administrator);

    public async ValueTask InitializeAsync()
    {
        var admin = Admin(RichTenant);
        if ((await admin.Ids(Category.EntityId)).Count > 0) return;
        var categories = new List<Guid>();
        foreach (var (name, code) in new (string, string?)[]
                 {
                     ("Alpha", "PUB"), ("beta_%", "PUB"), (@"Gamma\Delta", "PRV"), ("100% Pure", null), ("alpha", TestRoles.PublicCategoryCode),
                     ("Tools", TestRoles.PublicCategoryCode), ("İç Mekân", "TR"), ("ŞIK Ürünler", TestRoles.PublicCategoryCode),
                     ("Straße & Groß", "DE"),
                 })
        {
            var codeJson = code is null ? "" : $",\"code\":\"{code}\"";
            var json = await (await admin.PostJson(DataUrl(Category.EntityId), $$"""{"name":{{Str(name)}}{{codeJson}}}""")).Json(HttpStatusCode.Created);
            categories.Add(json.GetProperty("Id").GetGuid());
        }

        var random = new Random(20261204);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        DateOnly[] dates = [new(1, 1, 1), new(1999, 12, 31), new(2000, 2, 29), today.AddDays(-1), today, today.AddDays(1), new(9999, 12, 31)];
        Guid[] owners = [DemoTenants.Alice, DemoTenants.Alice, DemoTenants.Bob, OtherOwner, DemoTenants.Admin];
        for (var i = 0; i < RichProducts; i++)
        {
            T Pick<T>(T[] values) => values[random.Next(values.Length)];
            var name = Pick(NameStems) + (random.Next(3) == 0 ? "" : " " + random.Next(100).ToString(CultureInfo.InvariantCulture));
            var sku = (random.Next(4) switch { 0 => "sku_", 1 => "S%", _ => "SKU-" }) + i.ToString("000", CultureInfo.InvariantCulture);
            var price = Pick(Prices);
            var cost = Pick(Costs);
            var stock = Pick(Stocks);
            var status = random.Next(2) == 0 ? random.Next(3).ToString(CultureInfo.InvariantCulture) : Str(((ProductStatus)random.Next(3)).ToString());
            // ProductLogic.Validate: the price may be below the cost only for discontinued products.
            if (cost > price) status = Str(nameof(ProductStatus.Discontinued));
            var body = new StringBuilder("{")
                .Append("\"name\":").Append(Str(name))
                .Append(",\"sku\":").Append(Str(sku))
                .Append(",\"price\":").Append(Inv(price))
                .Append(",\"cost\":").Append(Inv(cost))
                .Append(",\"stock\":").Append(stock.ToString(CultureInfo.InvariantCulture))
                .Append(",\"status\":").Append(status)
                .Append(",\"ownerId\":\"").Append(Pick(owners)).Append('"');
            if (random.Next(4) != 0) body.Append(",\"categoryId\":\"").Append(Pick([.. categories])).Append('"');
            if (random.Next(10) < 7) body.Append(",\"releasedOn\":\"").Append(Pick(dates).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('"');
            if (random.Next(2) == 0) body.Append(",\"attributes\":{\"k\":").Append(i).Append('}');
            await (await admin.PostJson(DataUrl(Product.EntityId), body.Append('}').ToString())).Json(HttpStatusCode.Created);
        }
    }

    /// <summary>Products and categories of <paramref name="tenant"/> as full rows (administrator view, member-index order).</summary>
    public async Task<(List<object?[]> Products, Dictionary<Guid, object?[]> Categories)> LoadAsync(Guid tenant)
    {
        var admin = Admin(tenant);
        var products = (await admin.AllRows(Product.EntityId, """{"take":1000}""")).Select(r => RowMaterializer.Row(Product.Descriptor, r)).ToList();
        var categories = (await admin.AllRows(Category.EntityId, """{"take":1000}"""))
            .Select(r => RowMaterializer.Row(Category.Descriptor, r)).ToDictionary(r => (Guid)r[Category.Descriptor.KeyIndex]!);
        return (products, categories);
    }

    public static string Str(string s) => JsonSerializer.Serialize(s);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Converts API JSON (TypedValueJson format) back to the evaluator's row value convention.</summary>
public static class RowMaterializer
{
    public static object?[] Row(EntityDescriptor entity, JsonElement json)
    {
        var row = new object?[entity.Members.Count];
        foreach (var m in entity.Members)
            row[m.Index] = json.TryGetProperty(m.Name, out var v) ? Value(m.DataType, v) : throw new InvalidOperationException($"Missing '{m.Name}'.");
        return row;
    }

    public static object? Value(DataType type, JsonElement v) => v.ValueKind == JsonValueKind.Null ? null : type switch
    {
        DataType.String => v.GetString(),
        DataType.Int32 or DataType.Enum => v.GetInt32(),
        DataType.Int64 => v.GetInt64(),
        DataType.Decimal => v.GetDecimal(),
        DataType.Double => v.GetDouble(),
        DataType.Boolean => v.GetBoolean(),
        DataType.Guid => v.GetGuid(),
        DataType.DateTime => v.GetDateTimeOffset().ToUniversalTime(),
        DataType.Date => DateOnly.ParseExact(v.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
        DataType.Json => v.GetRawText(),
        _ => throw new InvalidOperationException($"Unsupported {type}."),
    };

    /// <summary>A canonical text of a value for set/sequence comparison (decimal scale and JSON formatting ignored).</summary>
    public static string Canon(object? value) => value switch
    {
        null => "<null>",
        decimal d => (d / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture),
        DateTimeOffset t => t.UtcTicks.ToString(CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Guid g => g.ToString("D"),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()!,
    };
}

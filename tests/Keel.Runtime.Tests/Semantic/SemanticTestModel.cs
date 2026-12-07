using Keel.I18n;
using Keel.Modules;
using Keel.Runtime.Semantic;
using Keel.Security;

namespace Keel.Runtime.Tests.Semantic;

/// <summary>
/// A small hand-built model (stable golden files, independent of the samples): Shop.Category (minted, one-to-many Products),
/// Shop.Product (schema:Product with IRDI, CURIE / IRDI members, enum with semantic ids, reference, JSON, date, many-to-many Tags, a caption
/// that needs escaping), Shop.Tag and the telemetry Shop.Reading (QUDT unit semantics). Turkish translations exercise language tags.
/// </summary>
internal static class SemanticTestModel
{
    private static SemanticDescriptor Sem(string primary, SemanticScheme scheme = SemanticScheme.Iri, params SemanticIdDescriptor[] also) =>
        new() { Primary = new(primary, scheme), Also = also };

    private static MemberDescriptor Key(string entity) => new()
    {
        Id = entity + ".Id", Name = "Id", Column = "id", Index = 0, DataType = DataType.Guid, Caption = "Id", IsKey = true, ReadOnly = true,
    };

    public static readonly EntityDescriptor Category = new()
    {
        Id = "Shop.Category", Name = "Category", Module = "Shop", Schema = "shop", Table = "category", Caption = "Category", Kind = EntityKind.Entity,
        KeyIndex = 0, DisplayIndex = 1,
        Members =
        [
            Key("Shop.Category"),
            new() { Id = "Shop.Category.Name", Name = "Name", Column = "name", Index = 1, DataType = DataType.String, Caption = "Name", IsRequired = true, MaxLength = 80 },
        ],
        Collections =
        [
            new() { Id = "Shop.Category.Products", Name = "Products", Caption = "Products", Kind = CollectionKind.OneToMany, ElementEntityId = "Shop.Product", InverseMember = "CategoryId" },
        ],
    };

    public static readonly EntityDescriptor Product = new()
    {
        Id = "Shop.Product", Name = "Product", Module = "Shop", Schema = "shop", Table = "product", Caption = "Product", Kind = EntityKind.Entity,
        KeyIndex = 0, DisplayIndex = 1,
        Semantic = Sem("https://schema.org/Product", SemanticScheme.Iri, new SemanticIdDescriptor("0173-1#01-AKJ975#017", SemanticScheme.Irdi)),
        Members =
        [
            Key("Shop.Product"),
            new() { Id = "Shop.Product.Name", Name = "Name", Column = "name", Index = 1, DataType = DataType.String, Caption = "Name", IsRequired = true, MaxLength = 120,
                Semantic = Sem("https://schema.org/name", SemanticScheme.Iri, new SemanticIdDescriptor("0173-1#02-AAW338#001", SemanticScheme.Irdi)) },
            new() { Id = "Shop.Product.Code", Name = "Code", Column = "code", Index = 2, DataType = DataType.String, Caption = "Code \"SKU\"\nline", IsRequired = true, MaxLength = 20 },
            new() { Id = "Shop.Product.Price", Name = "Price", Column = "price", Index = 3, DataType = DataType.Decimal, Caption = "Price", RangeMin = 0, RangeMax = 1_000_000,
                Semantic = Sem("https://schema.org/price") },
            new() { Id = "Shop.Product.Stock", Name = "Stock", Column = "stock", Index = 4, DataType = DataType.Int32, Caption = "Stock", RangeMin = 0 },
            new() { Id = "Shop.Product.Status", Name = "Status", Column = "status", Index = 5, DataType = DataType.Enum, Caption = "Status", ClrType = "Shop.ProductStatus",
                EnumValues =
                [
                    new EnumValue("Draft", 0, "Draft"),
                    new EnumValue("Active", 1, "Active") { Semantic = Sem("https://schema.org/InStock", SemanticScheme.Iri, new SemanticIdDescriptor("ns=2;i=5", SemanticScheme.OpcUaNodeId)) },
                ] },
            new() { Id = "Shop.Product.CategoryId", Name = "CategoryId", Column = "category_id", Index = 6, DataType = DataType.Guid, Caption = "Category", IsNullable = true,
                ReferenceEntityId = "Shop.Category",
                Relation = new RelationDeclaration { Semantic = Sem("https://schema.org/category"), InverseSemantic = Sem("0173-1#02-AAO677#002", SemanticScheme.Irdi) } },
            new() { Id = "Shop.Product.Data", Name = "Data", Column = "data", Index = 7, DataType = DataType.Json, Caption = "Data", IsNullable = true },
            new() { Id = "Shop.Product.ReleasedOn", Name = "ReleasedOn", Column = "released_on", Index = 8, DataType = DataType.Date, Caption = "Released on", IsNullable = true },
            new() { Id = "Shop.Product.Cost", Name = "Cost", Column = "cost", Index = 9, DataType = DataType.Decimal, Caption = "Cost" },
        ],
        Collections =
        [
            new() { Id = "Shop.Product.Tags", Name = "Tags", Caption = "Tags", Kind = CollectionKind.ManyToMany, ElementEntityId = "Shop.Tag",
                Link = new() { Schema = "shop", Table = "product_tags", OwnerColumn = "product_id", TargetColumn = "tag_id" } },
        ],
    };

    public static readonly EntityDescriptor Tag = new()
    {
        Id = "Shop.Tag", Name = "Tag", Module = "Shop", Schema = "shop", Table = "tag", Caption = "Tag", Kind = EntityKind.Entity,
        KeyIndex = 0, DisplayIndex = 1,
        Members =
        [
            Key("Shop.Tag"),
            new() { Id = "Shop.Tag.Name", Name = "Name", Column = "name", Index = 1, DataType = DataType.String, Caption = "Name", IsRequired = true },
        ],
    };

    public static readonly EntityDescriptor Reading = new()
    {
        Id = "Shop.Reading", Name = "Reading", Module = "Shop", Schema = "shop", Table = "reading", Caption = "Reading", Kind = EntityKind.Telemetry,
        TimeIndex = 2, DisplayIndex = 0,
        Members =
        [
            new() { Id = "Shop.Reading.Machine", Name = "Machine", Column = "machine", Index = 0, DataType = DataType.String, Caption = "Machine", IsRequired = true },
            new() { Id = "Shop.Reading.Temperature", Name = "Temperature", Column = "temperature", Index = 1, DataType = DataType.Double, Caption = "Temperature",
                Unit = "°C", Quantity = new() { QuantityKind = "http://qudt.org/vocab/quantitykind/Temperature", UnitIri = "http://qudt.org/vocab/unit/DEG_C", Ucum = "Cel" } },
            new() { Id = "Shop.Reading.Timestamp", Name = "Timestamp", Column = "timestamp", Index = 2, DataType = DataType.DateTime, Caption = "Timestamp" },
        ],
    };

    private sealed class Manifest : KeelModuleManifest
    {
        public override string Name => "Shop";
        public override IReadOnlyList<EntityDescriptor> Entities => [Category, Product, Tag, Reading];
        public override IReadOnlyList<VocabularyPrefix> Vocabularies => [new("ex", "https://example.com/ns#")];

        public override IEnumerable<RoleDefinition> Roles =>
        [
            RoleDefinition.Create("Admin").Administrative().Build(),
            // Clerk: no Cost, no Category (so CategoryId is a plain value, not a link), no telemetry.
            RoleDefinition.Create("Clerk", PermissionPolicy.DenyAllByDefault)
                .Allow(Product.Id, Operations.Read).DenyMembers(Product.Id, Operations.Read, "Cost")
                .Allow(Tag.Id, Operations.Read).Build(),
        ];

        public override IReadOnlyList<TranslationSet> Translations =>
        [
            new("tr",
            [
                new("entity:Shop.Product", "Ürün"),
                new("member:Shop.Product.Name", "Ad"),
                new("enum:Shop.Product.Status.Active", "Aktif"),
                new("collection:Shop.Category.Products", "Ürünler"),
            ]),
        ];
    }

    public static readonly KeelModuleManifest Module = new Manifest();
    public static readonly ModelRegistry Registry = new([Module]);
    public static readonly SecurityEngine Security = new(Registry, Module.Roles);
    public static readonly SemanticVocabulary Vocabulary = new(Registry);
    public static readonly SemanticLabels Labels = SemanticLabels.For(Registry);
}

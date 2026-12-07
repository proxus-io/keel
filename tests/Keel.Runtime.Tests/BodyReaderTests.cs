using Keel.Runtime.Data;

namespace Keel.Runtime.Tests;

public sealed class BodyReaderTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly EntityPermissions Sales = As(P, SampleRoles.Sales);
    private static readonly EntityPermissions Manager = As(P, SampleRoles.Manager);
    private const string Minimal = """ "Name":"Drill","Sku":"D-1","OwnerId":"33333333-3333-3333-3333-333333333333" """;

    private static EntityBody Create(string members, EntityPermissions? perms = null) =>
        EntityBodyReader.Read("{" + Minimal + (members.Length > 0 ? "," + members : "") + "}", P, perms ?? Sales, BodyMode.Create);

    private static string Error<T>(string json, BodyMode mode = BodyMode.Create, EntityPermissions? perms = null) where T : KeelException =>
        Assert.Throws<T>(() => EntityBodyReader.Read(json, P, perms ?? Sales, mode)).Message;

    private static string CreateError<T>(string members) where T : KeelException => Error<T>("{" + Minimal + "," + members + "}");

    [Fact]
    public void Create_Minimal_GeneratesV7Key_AndDefaults()
    {
        var body = Create("");
        Assert.Equal(7, body.Key!.Value.Version);
        Assert.Equal(("Drill", 0m, 0, 0, UserId), (body["Name"], body["Price"], body["Stock"], body["Status"], body["OwnerId"]));
        Assert.True(body.IsPresent("Cost"));            // Sales may write Cost (read-denied only)
        Assert.False(body.IsPresent("CategoryId"));     // nullable ⇒ absent
        Assert.False(body.IsPresent("UpdatedAt"));      // ReadOnly ⇒ server/database
        Assert.Equal(BodyMode.Create, body.Mode);
    }

    [Fact]
    public void Create_AllTypes_CamelCase_AndJsonPassthrough()
    {
        var body = Create("""
            "id":"44444444-4444-4444-4444-444444444444","price":"12.5","cost":7.25,"stock":-3,"status":"Discontinued",
            "categoryId":null,"releasedOn":"2026-02-28","attributes":{"color":"red","sizes":[1,2]}
            """);
        Assert.Equal(SqlAssert.Key, body.Key);
        Assert.Equal((12.5m, 7.25m, -3, 2), (body["Price"], body["Cost"], body["Stock"], body["Status"]));
        Assert.Equal(new DateOnly(2026, 2, 28), body["ReleasedOn"]);
        Assert.Equal("""{"color":"red","sizes":[1,2]}""", body["Attributes"]);
        Assert.True(body.IsPresent("CategoryId"));
        Assert.Null(body["CategoryId"]);
        Assert.Equal(2, Create("\"Status\":2")["Status"]);
    }

    [Theory]
    [InlineData("\"tenant_id\":\"11111111-1111-1111-1111-111111111111\"", "tenant_id")]
    [InlineData("\"tenantId\":\"11111111-1111-1111-1111-111111111111\"", "tenantId")]
    [InlineData("\"TenantId\":\"11111111-1111-1111-1111-111111111111\"", "TenantId")]
    [InlineData("\"bogus\":1", "bogus")]
    [InlineData("\"NAME\":\"x\"", "NAME")]
    public void UnknownProperties_Are400(string member, string name) =>
        Assert.Equal($"Unknown or inaccessible field '{name}'.", CreateError<KeelQueryException>(member));

    [Fact]
    public void Forbidden_Members_Are403()
    {
        Assert.Equal("Field 'UpdatedAt' is read-only.", CreateError<KeelForbiddenException>("\"UpdatedAt\":\"2026-01-01T00:00:00Z\""));
        Assert.Equal("Field 'Id' cannot be changed: the key is taken from the URL.",
            Error<KeelQueryException>("""{"Id":"44444444-4444-4444-4444-444444444444"}""", BodyMode.Update));
        // Viewer reads Cost? no; Viewer cannot write at all ⇒ type-level 403.
        Assert.Equal("Editing 'Product' is not allowed.", Error<KeelForbiddenException>("""{"Name":"x"}""", BodyMode.Update, As(P, SampleRoles.Viewer)));
        Assert.Equal("Creating 'Category' is not allowed.", Assert.Throws<KeelForbiddenException>(() =>
            EntityBodyReader.Read("""{"Name":"x"}""", Category.Descriptor, As(Category.Descriptor, SampleRoles.Sales), BodyMode.Create)).Message);
        // Readable but not writable member ⇒ 403 (it exists for this caller); custom role: write denied on Price.
        var engine = new SecurityEngine(Registry, [Keel.Security.RoleDefinition.Create("W", Keel.Security.PermissionPolicy.AllowAllByDefault)
            .DenyMembers(Product.EntityId, Keel.Security.Operations.Write, Product.Fields.Price).Build()]);
        Assert.Equal("Field 'Price' is not writable.",
            Error<KeelForbiddenException>("""{"Price":1}""", BodyMode.Update, engine.For(["W"]).For(P)));
    }

    [Theory]
    [InlineData("\"Name\":\"\"", "Duplicate field 'Name'.")]
    [InlineData("\"name\":\"b\"", "Duplicate field 'Name'.")]
    [InlineData("\"Price\":\"abc\"", "Invalid value for field 'Price': expected a number.")]
    [InlineData("\"Price\":null", "Field 'Price' cannot be null.")]
    [InlineData("\"Price\":1000001", "Field 'Price' must be between 0 and 1000000.")]
    [InlineData("\"Price\":-0.01", "Field 'Price' must be between 0 and 1000000.")]
    [InlineData("\"Price\":1.23456", "Field 'Price' allows at most 4 decimal places.")]
    [InlineData("\"Cost\":123456789012345", "Field 'Cost' is out of range.")]
    [InlineData("\"Stock\":1.5", "Invalid value for field 'Stock': expected an integer.")]
    [InlineData("\"Stock\":\"3\"", "Invalid value for field 'Stock': expected an integer.")]
    [InlineData("\"Status\":\"Archived\"", "Invalid value for field 'Status': expected a declared enum value.")]
    [InlineData("\"Status\":9", "Invalid value for field 'Status': expected a declared enum value.")]
    [InlineData("\"Status\":\"active\"", "Invalid value for field 'Status': expected a declared enum value.")]
    [InlineData("\"CategoryId\":\"nope\"", "Invalid value for field 'CategoryId': expected a GUID.")]
    [InlineData("\"ReleasedOn\":\"28.02.2026\"", "Invalid value for field 'ReleasedOn': expected a date (yyyy-MM-dd).")]
    [InlineData("\"Sku\":\"12345678901234567890123456789012345678901\"", "Duplicate field 'Sku'.")]
    [InlineData("\"Stock\":[1]", "Invalid value for field 'Stock': expected an integer.")]
    public void Validation_Errors(string member, string message) =>
        Assert.Equal(message, CreateError<KeelQueryException>(member));

    [Fact]
    public void Required_And_MaxLength()
    {
        Assert.Equal("Field 'Name' is required.", Error<KeelQueryException>("""{"Sku":"a","OwnerId":"33333333-3333-3333-3333-333333333333"}"""));
        Assert.Equal("Field 'Name' is required.", Error<KeelQueryException>("""{"Name":"  ","Sku":"a","OwnerId":"33333333-3333-3333-3333-333333333333"}"""));
        Assert.Equal("Field 'Name' is required.", Error<KeelQueryException>("""{"Name":null,"Sku":"a","OwnerId":"33333333-3333-3333-3333-333333333333"}"""));
        Assert.Equal("Field 'OwnerId' is required.", Error<KeelQueryException>("""{"Name":"a","Sku":"a"}"""));
        Assert.Equal("Field 'Sku' exceeds 40 characters.",
            Error<KeelQueryException>("""{"Name":"a","Sku":"12345678901234567890123456789012345678901","OwnerId":"33333333-3333-3333-3333-333333333333"}"""));
        Assert.Equal("Field 'ProductId' is required.", Assert.Throws<KeelQueryException>(() =>
            EntityBodyReader.Read("""{"WarehouseId":"44444444-4444-4444-4444-444444444444","MovedAt":"2026-01-01T00:00:00Z"}""",
                StockMovement.Descriptor, Admin(StockMovement.Descriptor), BodyMode.Create)).Message);
    }

    [Fact]
    public void Update_OnlyPresentMembers_NoDefaults()
    {
        var body = EntityBodyReader.Read("""{"name":"New","CategoryId":null}""", P, Manager, BodyMode.Update);
        Assert.Equal(["Name", "CategoryId"], P.Members.Where(m => body.Present[m.Index]).Select(m => m.Name));
        Assert.Null(body.Key);
        Assert.Equal("Field 'Name' is required.", Error<KeelQueryException>("""{"Name":""}""", BodyMode.Update, Manager));
    }

    [Fact]
    public void DateTimes_AreNormalizedToUtc()
    {
        var sm = StockMovement.Descriptor;
        var body = EntityBodyReader.Read("""{"ProductId":"44444444-4444-4444-4444-444444444444","WarehouseId":"44444444-4444-4444-4444-444444444444","MovedAt":"2026-12-04T13:30:00+03:00","Quantity":1}""",
            sm, Admin(sm), BodyMode.Create);
        var moved = Assert.IsType<DateTimeOffset>(body["MovedAt"]);
        Assert.Equal((Now, TimeSpan.Zero), (moved, moved.Offset));
    }

    [Theory]
    [InlineData("[]", "The body must be a JSON object.")]
    [InlineData("", "Malformed JSON body.")]
    [InlineData("{\"Name\":", "Malformed JSON body.")]
    [InlineData("{\"Name\" \"x\"}", "Malformed JSON body.")]
    public void Malformed_Bodies(string json, string message) => Assert.Equal(message, Error<KeelQueryException>(json));
}

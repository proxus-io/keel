using System.Buffers;
using System.Text.Json;
using DemoCenter.Module;
using Keel.AspNetCore.Meta;
using Keel.Generated;
using Keel.Metadata;
using Keel.Runtime.Security;
using Keel.Runtime.Semantic;

namespace DemoCenter.Tests;

/// <summary>
/// model.semantics on the demo model: the annotations reach <c>/api/meta</c> (schema.org + ECLASS IRDI on Demo.Product, QUDT on
/// Demo.MachineReading), the module's <c>saref</c> prefix is registered, the exports use them, and the viewer's JSON-LD context has no Salary.
/// </summary>
public sealed class SemanticDemoTests
{
    private static readonly ModelRegistry Registry = new(KeelModules.All);
    private static readonly SecurityEngine Engine = new(Registry, [.. KeelModules.All.SelectMany(m => m.Roles)]);
    private static readonly SemanticVocabulary Vocabulary = new(Registry);

    private static JsonElement Entity(string id, params string[] roles)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer)) MetaWriter.Write(w, Registry, Engine.For(roles));
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == id).Clone();
    }

    private static JsonElement Member(JsonElement entity, string name) =>
        entity.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == name);

    [Fact]
    public void Meta_CarriesSemanticIds_AndQuantities()
    {
        var product = Entity(Product.EntityId, DemoRoles.Administrator);
        Assert.Equal("https://schema.org/Product", product.GetProperty("semantic").GetProperty("id").GetString());
        var code = Member(product, "Code").GetProperty("semantic");
        Assert.Equal("https://schema.org/sku", code.GetProperty("id").GetString());
        var also = Assert.Single(code.GetProperty("also").EnumerateArray());
        Assert.Equal(("0173-1#02-AAO676#003", "irdi"), (also.GetProperty("id").GetString(), also.GetProperty("scheme").GetString()));

        var temperature = Member(Entity(MachineReading.EntityId, DemoRoles.Administrator), "Temperature").GetProperty("quantity");
        Assert.Equal("http://qudt.org/vocab/unit/DEG_C", temperature.GetProperty("unit").GetString());
        Assert.Equal("http://qudt.org/vocab/quantitykind/Temperature", temperature.GetProperty("kind").GetString());
        Assert.Equal("Cel", temperature.GetProperty("ucum").GetString());
        Assert.Equal("https://saref.etsi.org/core/Measurement",
            Entity(MachineReading.EntityId, DemoRoles.Administrator).GetProperty("semantic").GetProperty("id").GetString());
    }

    [Fact]
    public void Exports_UseTheDemoAnnotations_AndTheContextIsTrimmedForTheViewer()
    {
        Assert.Contains(Vocabulary.Prefixes, p => p is { Prefix: "saref", Iri: "https://saref.etsi.org/core/" });
        var labels = SemanticLabels.For(Registry);
        Assert.Contains("skos:exactMatch schema:InStock", SemanticExports.Skos(Vocabulary, labels), StringComparison.Ordinal);
        Assert.Contains("qudt:hasUnit unit:DEG_C", RdfSchemaWriter.Write(Vocabulary, labels), StringComparison.Ordinal);
        Assert.Contains("sh:targetClass schema:Product", SemanticExports.Shacl(Vocabulary, labels), StringComparison.Ordinal);

        Assert.Contains("\"Salary\"", SemanticExports.JsonLdContext(Vocabulary, SemanticScope.For(Engine.For([DemoRoles.Administrator]))), StringComparison.Ordinal);
        var viewer = SemanticExports.JsonLdContext(Vocabulary, SemanticScope.For(Engine.For([DemoRoles.Viewer])));
        Assert.Contains($"\"{Employee.EntityId}\"", viewer, StringComparison.Ordinal);
        Assert.DoesNotContain("Salary", viewer, StringComparison.Ordinal);
    }
}

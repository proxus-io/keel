using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Keel.Runtime.Semantic;
using M = Keel.Runtime.Tests.Semantic.SemanticTestModel;

namespace Keel.Runtime.Tests.Semantic;

/// <summary>
/// Golden files of the schema exports (<c>Golden/*</c>; regenerate with <c>KEEL_UPDATE_GOLDEN=1 dotnet test</c>), their validity (the
/// context is JSON, the Turtle files pass a syntax sanity check) and the security trimming of the JSON-LD context and objects.
/// </summary>
public sealed class SemanticExportTests
{
    [Fact]
    public void JsonLdContext_MatchesGolden() => Golden("context.jsonld", SemanticExports.JsonLdContext(M.Vocabulary));

    [Fact]
    public void Shacl_MatchesGolden() => Golden("shapes.ttl", SemanticExports.Shacl(M.Vocabulary, M.Labels));

    [Fact]
    public void Skos_MatchesGolden() => Golden("skos.ttl", SemanticExports.Skos(M.Vocabulary, M.Labels));

    [Fact]
    public void Turtle_MatchesGolden() => Golden("schema.ttl", RdfSchemaWriter.Write(M.Vocabulary, M.Labels));

    [Fact]
    public void Exports_AreDeterministic()
    {
        Assert.Equal(SemanticExports.Shacl(M.Vocabulary, M.Labels), SemanticExports.Shacl(new SemanticVocabulary(M.Registry), SemanticLabels.For(M.Registry)));
        Assert.Equal(SemanticExports.JsonLdContext(M.Vocabulary), SemanticExports.JsonLdContext(new SemanticVocabulary(M.Registry)));
    }

    [Fact]
    public void JsonLdContext_IsJsonWithTypeScopedTerms()
    {
        using var doc = JsonDocument.Parse(SemanticExports.JsonLdContext(M.Vocabulary));
        var context = doc.RootElement.GetProperty("@context");
        Assert.Equal(1.1m, context.GetProperty("@version").GetDecimal());
        Assert.Equal("https://example.com/ns#", context.GetProperty("ex").GetString());
        var product = context.GetProperty("Shop.Product");
        Assert.Equal("https://schema.org/Product", product.GetProperty("@id").GetString());
        var terms = product.GetProperty("@context");
        Assert.Equal("https://schema.org/name", terms.GetProperty("Name").GetProperty("@id").GetString());
        Assert.Equal("urn:keel:vocab:Shop.Product.Code", terms.GetProperty("Code").GetProperty("@id").GetString());
        Assert.Equal("@id", terms.GetProperty("CategoryId").GetProperty("@type").GetString());
        Assert.Equal("@json", terms.GetProperty("Data").GetProperty("@type").GetString());
        Assert.Equal("http://www.w3.org/2001/XMLSchema#date", terms.GetProperty("ReleasedOn").GetProperty("@type").GetString());
        Assert.False(terms.TryGetProperty("Id", out _)); // the key is @id
    }

    [Theory]
    [InlineData("shapes.ttl")]
    [InlineData("skos.ttl")]
    [InlineData("schema.ttl")]
    public void Turtle_PassesSanityChecks(string name)
    {
        var text = name switch
        {
            "shapes.ttl" => SemanticExports.Shacl(M.Vocabulary, M.Labels),
            "skos.ttl" => SemanticExports.Skos(M.Vocabulary, M.Labels),
            _ => RdfSchemaWriter.Write(M.Vocabulary, M.Labels),
        };
        TurtleSanity.Check(text);
    }

    [Fact]
    public void Shacl_MapsValidationToCoreConstraints()
    {
        var shacl = SemanticExports.Shacl(M.Vocabulary, M.Labels);
        var product = Block(shacl, "keel:Shop.ProductShape");
        Assert.Contains("sh:targetClass schema:Product", product);
        Assert.Contains("sh:path keel:Shop.Product.Code ;\n        sh:name \"Code\" ;\n        sh:minCount 1 ;\n        sh:maxCount 1 ;\n        sh:datatype xsd:string ;\n        sh:maxLength 20", product);
        Assert.Contains("sh:minInclusive \"0\"^^xsd:decimal", product);
        Assert.Contains("sh:maxInclusive \"1000000\"^^xsd:decimal", product);
        Assert.Contains("sh:in ( keel:Shop.ProductStatus.Draft keel:Shop.ProductStatus.Active )", product);
        Assert.Contains("sh:class keel:Shop.Category", product);
        Assert.Contains("sh:datatype rdf:JSON", product);
        // Many-to-many: no maxCount; one-to-many: the inverse of the element's reference.
        Assert.Contains("sh:path keel:Shop.Product.Tags ;\n        sh:name \"Tags\" ;\n        sh:class keel:Shop.Tag ;\n        sh:nodeKind sh:IRI\n", product);
        Assert.Contains("sh:path [ sh:inversePath keel:Shop.Product.CategoryId ]", Block(shacl, "keel:Shop.CategoryShape"));
    }

    [Fact]
    public void Skos_HasLanguageTaggedLabelsNotationsAndMatches()
    {
        var skos = SemanticExports.Skos(M.Vocabulary, M.Labels);
        var active = Block(skos, "keel:Shop.ProductStatus.Active");
        Assert.Contains("skos:notation \"Active\"", active);
        Assert.Contains("skos:prefLabel \"Active\"@en", active);
        Assert.Contains("skos:prefLabel \"Aktif\"@tr", active);
        Assert.Contains("skos:exactMatch schema:InStock", active);
        Assert.Contains("dcterms:identifier \"ns=2;i=5\"", active);
        Assert.DoesNotContain("@tr", Block(skos, "keel:Shop.ProductStatus.Draft")); // no Turkish text: no Turkish label
    }

    [Fact]
    public void Turtle_EscapesLiteralsAndNeverRedefinesExternalTerms()
    {
        var ttl = RdfSchemaWriter.Write(M.Vocabulary, M.Labels);
        Assert.Contains("rdfs:label \"Code \\\"SKU\\\"\\nline\"@en", ttl);
        Assert.Contains("rdfs:label \"Ürünler\"@tr", ttl);
        var name = Block(ttl, "schema:name");
        Assert.DoesNotContain("rdfs:domain", name);
        Assert.Contains("dcterms:identifier \"0173-1#02-AAW338#001\"", name);
        var temperature = Block(ttl, "keel:Shop.Reading.Temperature");
        Assert.Contains("qudt:hasUnit unit:DEG_C", temperature);
        Assert.Contains("qudt:hasQuantityKind quantitykind:Temperature", temperature);
        Assert.Contains("qudt:ucumCode \"Cel\"", temperature);
        Assert.Contains("owl:inverseOf keel:Shop.Product.CategoryId", Block(ttl, "keel:Shop.Category.Products"));
    }

    [Fact]
    public void Context_IsTrimmedToTheRoleSet()
    {
        var admin = ContextFor("Admin");
        Assert.True(admin.TryGetProperty("Shop.Reading", out _));
        Assert.True(admin.GetProperty("Shop.Product").GetProperty("@context").TryGetProperty("Cost", out _));

        var clerk = ContextFor("Clerk");
        Assert.False(clerk.TryGetProperty("Shop.Reading", out _));
        Assert.False(clerk.TryGetProperty("Shop.Category", out _));
        var terms = clerk.GetProperty("Shop.Product").GetProperty("@context");
        Assert.False(terms.TryGetProperty("Cost", out _));
        // The member is readable, its target is not: a plain value, never a link into Category.
        Assert.False(terms.GetProperty("CategoryId").TryGetProperty("@type", out _));
        Assert.DoesNotContain("Shop.Category\"", clerk.GetRawText());
        // Relation ends: only traversable ones (Category unreadable: no "category" end; Tags readable both ways).
        Assert.False(terms.TryGetProperty("category", out _));
        Assert.Equal("urn:keel:vocab:Shop.Product.tags", terms.GetProperty("tags").GetProperty("@id").GetString());
        Assert.Equal("https://schema.org/category",
            admin.GetProperty("Shop.Product").GetProperty("@context").GetProperty("category").GetProperty("@id").GetString());
    }

    [Fact]
    public void Relations_AreObjectPropertiesWithInverses_TrimmedToTheRoleSet()
    {
        var ttl = RdfSchemaWriter.Write(M.Vocabulary, M.Labels);
        Assert.Contains("owl:inverseOf keel:Shop.Category.products", Block(ttl, "schema:category"));
        Assert.Contains("owl:inverseOf schema:category", Block(ttl, "keel:Shop.Category.products"));
        Assert.Contains("dcterms:identifier \"0173-1#02-AAO677#002\"", Block(ttl, "keel:Shop.Category.products"));
        var clerk = RdfSchemaWriter.Write(M.Vocabulary, M.Labels, SemanticScope.For(M.Security.For(["Clerk"])));
        Assert.DoesNotContain("schema:category", clerk);
        Assert.Contains("keel:Shop.Product.tags a owl:ObjectProperty", clerk);
        TurtleSanity.Check(clerk);
    }

    [Fact]
    public void Object_WritesOnlyReadableMembersAndLinksToReadableTargets()
    {
        var id = Guid.Parse("0193a000-0000-7000-8000-000000000001");
        var category = Guid.Parse("0193a000-0000-7000-8000-0000000000c1");
        var tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
        TypedValue[] values =
        [
            TypedValue.Guid(id), TypedValue.String("Pump \"P1\""), TypedValue.String("P-1"), TypedValue.Decimal(12.5m), TypedValue.Int32(3),
            TypedValue.Enum(1), TypedValue.Guid(category), TypedValue.Json("""{"a":1}"""), TypedValue.Date(new DateOnly(2026, 3, 15)), TypedValue.Decimal(7m),
        ];
        var admin = ObjectAs("Admin", values, tenant);
        Assert.Equal("urn:keel:11111111-1111-1111-1111-111111111111:Shop.Product/0193a000-0000-7000-8000-000000000001", admin.GetProperty("@id").GetString());
        Assert.Equal("Shop.Product", admin.GetProperty("@type").GetString());
        Assert.Equal("Pump \"P1\"", admin.GetProperty("Name").GetString());
        Assert.Equal(7m, admin.GetProperty("Cost").GetDecimal());
        Assert.Equal("urn:keel:11111111-1111-1111-1111-111111111111:Shop.Category/0193a000-0000-7000-8000-0000000000c1",
            admin.GetProperty("CategoryId").GetProperty("@id").GetString());
        var status = admin.GetProperty("Status");
        Assert.Equal("urn:keel:vocab:Shop.ProductStatus.Active", status.GetProperty("@id").GetString());
        Assert.Equal("Aktif", status.GetProperty("prefLabel").GetProperty("tr").GetString());
        Assert.Equal(1, admin.GetProperty("Data").GetProperty("a").GetInt32());
        Assert.False(admin.TryGetProperty("Id", out _));

        var clerk = ObjectAs("Clerk", values, tenant);
        Assert.False(clerk.TryGetProperty("Cost", out _));
        Assert.Equal(category.ToString("D"), clerk.GetProperty("CategoryId").GetString());
        Assert.False(clerk.GetProperty("@context").TryGetProperty("Shop.Category", out _));
    }

    [Theory]
    [InlineData("urn:keel:{tenant}:", null)]
    [InlineData("https://data.example.com/{tenant}/", null)]
    [InlineData("urn:keel:", "{tenant}")]
    [InlineData("urn:keel:{tenant}:{tenant}:", "{tenant}")]
    [InlineData("urn:keel:{tenant}", "end with")]
    [InlineData("https://ex ample.com/{tenant}/", "character")]
    [InlineData("keel-{tenant}/", "scheme")]
    public void BaseIri_IsValidated(string baseIri, string? error)
    {
        var actual = SemanticVocabulary.BaseIriError(baseIri);
        if (error is null) Assert.Null(actual);
        else Assert.Contains(error, actual);
    }

    [Theory]
    [InlineData("https://schema.org/name", true)]
    [InlineData("urn:isbn:0451450523", true)]
    [InlineData("http://qudt.org/vocab/unit/DEG_C", true)]
    [InlineData("https://example.com/a b", false)]
    [InlineData("https://example.com/<x>", false)]
    [InlineData("https://example.com/%G1", false)]
    [InlineData("schema", false)]
    [InlineData("https:/x", false)]
    public void Iris_AreValidated(string iri, bool valid) => Assert.Equal(valid, IriSyntax.Error(iri) is null);

    [Fact]
    public void Escaping_CoversQuotesBackslashesControlsAndIriRefs()
    {
        Assert.Equal("\"a\\\"b\\\\c\\nd\\u0001\"", IriSyntax.AppendString(new StringBuilder(), "a\"b\\c\nd\u0001").ToString());
        Assert.Equal("<a\\u0020b\\u003Ec>", IriSyntax.AppendIriRef(new StringBuilder(), "a b>c").ToString());
    }

    private static JsonElement ContextFor(string role)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream)) JsonLdWriter.WriteContextDocument(w, M.Vocabulary, SemanticScope.For(M.Security.For([role])));
        return JsonDocument.Parse(stream.ToArray()).RootElement.GetProperty("@context").Clone();
    }

    private static JsonElement ObjectAs(string role, TypedValue[] values, Guid tenant)
    {
        var permissions = M.Security.For([role]);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
            JsonLdWriter.WriteObject(w, M.Vocabulary, SemanticScope.For(permissions), M.Labels, M.Product, values, SemanticVocabulary.DefaultBaseIri, tenant, permissions);
        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    /// <summary>The Turtle block of one subject (from the subject to the terminating " .").</summary>
    private static string Block(string turtle, string subject)
    {
        var start = turtle.IndexOf("\n" + subject + " ", StringComparison.Ordinal);
        Assert.True(start >= 0, $"subject {subject} not found");
        var end = turtle.IndexOf(" .\n", start, StringComparison.Ordinal);
        return turtle[start..end];
    }

    private static void Golden(string name, string actual, [CallerFilePath] string source = "")
    {
        var path = Path.Combine(Path.GetDirectoryName(source)!, "Golden", name);
        if (Environment.GetEnvironmentVariable("KEEL_UPDATE_GOLDEN") == "1" || !File.Exists(path))
        {
            File.WriteAllText(path, actual, new UTF8Encoding(false));
            if (Environment.GetEnvironmentVariable("KEEL_UPDATE_GOLDEN") != "1") Assert.Fail($"Golden file {name} was missing and has been written; re-run.");
            return;
        }
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual.ReplaceLineEndings("\n"));
    }
}

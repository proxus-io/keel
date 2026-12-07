namespace Keel;

/// <summary>
/// Gives an entity, a member or an enum value a real-world identity (linked data). <see cref="Id"/> is the primary id; <see cref="Also"/>
/// lists supplemental ids of other vocabularies. Accepted forms (the scheme is detected at build time):
/// <list type="bullet">
/// <item>an absolute IRI: <c>https://schema.org/Product</c>, <c>urn:...</c>, <c>http://qudt.org/vocab/unit/DEG_C</c> (QUDT);</item>
/// <item>a CURIE whose prefix is built in (<c>schema</c>, <c>qudt</c>, <c>unit</c>, <c>quantitykind</c>, <c>rdf</c>, <c>rdfs</c>, <c>xsd</c>,
/// <c>owl</c>, <c>skos</c>, <c>dcterms</c>, <c>sh</c>) or declared with <see cref="KeelVocabularyAttribute"/>: <c>schema:Product</c>;</item>
/// <item>an IRDI (ISO 29002-5, e.g. ECLASS <c>0173-1#02-AAO677#002</c>);</item>
/// <item>an OPC UA NodeId: <c>nsu=http://opcfoundation.org/UA/;i=2253</c>, <c>ns=2;s=Pump01</c>, <c>i=85</c>.</item>
/// </list>
/// An IRI primary id becomes the class / property IRI of the JSON-LD context, SHACL shapes and the Turtle schema; other ids are exported
/// as <c>skos:exactMatch</c> (IRIs) or <c>dcterms:identifier</c> literals. Problems are the generator errors KEEL050–KEEL053.
/// </summary>
/// <example><code>
/// [Entity, Semantic("schema:Product")]
/// public partial class Product
/// {
///     [Semantic("schema:name", Also = ["0173-1#02-AAW338#001"])] public string Name { get; set; } = "";
/// }
/// </code></example>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Field, Inherited = false)]
public sealed class SemanticAttribute(string id) : Attribute
{
    /// <summary>The primary semantic id (IRI, CURIE, IRDI or OPC UA NodeId).</summary>
    public string Id { get; } = id;

    /// <summary>Supplemental ids (same forms as <see cref="Id"/>), e.g. an ECLASS IRDI next to a schema.org IRI.</summary>
    public string[]? Also { get; set; }
}

/// <summary>
/// Declares a vocabulary prefix for CURIEs in <see cref="SemanticAttribute"/> and unit metadata of this module, and for the compact
/// forms of the exported JSON-LD context: <c>[assembly: KeelVocabulary("eclass", "https://eclass.eu/")]</c>. The prefix is 1–32
/// characters (letter first, then letters, digits, <c>-</c>, <c>_</c>), may not redefine a built-in prefix or an IRI scheme
/// (<c>http</c>, <c>urn</c>, ...), and the IRI must be absolute and end with <c>/</c>, <c>#</c> or <c>:</c> (KEEL053).
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class KeelVocabularyAttribute(string prefix, string iri) : Attribute
{
    public string Prefix { get; } = prefix;
    public string Iri { get; } = iri;
}

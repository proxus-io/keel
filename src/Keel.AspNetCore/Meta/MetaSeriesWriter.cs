using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Security;
using Keel.Runtime.Telemetry;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// <c>series</c> of an entity in <c>/api/meta</c>: its time-series properties the caller may read (<see cref="SeriesAccess"/>), in
/// declaration order; omitted when none:
/// <code>
/// "series":[{ "name","caption","unit"|null,"quantity"?:{"kind","unitIri","ucum"},"interpolation":"linear|step|none","aggregate":"avg",
///   "defaultRange":"24h","source"?:"Demo.MachineSample","rollup"?:{"relation","entityId","series"},"semantic"?:{..} }]
/// </code>
/// Captions use the translation key <c>series:{EntityId}.{Name}</c>.
/// </summary>
internal static class MetaSeriesWriter
{
    public static void Write(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, EffectivePermissions permissions, TextSource text)
    {
        if (e.Kind != EntityKind.Entity || e.Series.Count == 0) return;
        var readable = SeriesAccess.Readable(registry, permissions, e).ToList();
        if (readable.Count == 0) return;
        w.WriteStartArray("series");
        foreach (var s in readable)
        {
            w.WriteStartObject();
            w.WriteString("name", s.Name);
            w.WriteString("caption", text.Find("series:" + e.Id + "." + s.Name) ?? s.Caption);
            if (registry.UnitOf(e, s) is { } unit) w.WriteString("unit", unit); else w.WriteNull("unit");
            if (registry.QuantityOf(e, s) is { } q)
            {
                w.WriteStartObject("quantity");
                if (q.QuantityKind is { } kind) w.WriteString("kind", kind);
                if (q.UnitIri is { } iri) w.WriteString("unitIri", iri);
                if (q.Ucum is { } ucum) w.WriteString("ucum", ucum);
                w.WriteEndObject();
            }
            w.WriteString("interpolation", s.Interpolation switch
            {
                SeriesInterpolation.Step => "step",
                SeriesInterpolation.None => "none",
                _ => "linear",
            });
            w.WriteString("aggregate", SeriesBuckets.FunctionName(s.Aggregate));
            w.WriteString("defaultRange", s.DefaultRange);
            if (registry.RollupOf(e, s) is { } r)
            {
                w.WriteStartObject("rollup");
                w.WriteString("relation", r.End.Name);
                w.WriteString("entityId", r.Entity.Id);
                w.WriteString("series", r.Series.Name);
                w.WriteEndObject();
            }
            else if (registry.SourceOf(s) is { } source) w.WriteString("source", source.Entity.Id);
            if (s.Semantic is { } semantic) Semantic.MetaSemanticWriter.Write(w, semantic);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}

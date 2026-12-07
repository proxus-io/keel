using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Security;
using Keel.Runtime.Telemetry;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// The <c>"trendCharts"</c> of a telemetry entity in <c>/api/meta</c>, trimmed for the caller (only when the entity and its time member are
/// readable): unreadable plotted members are removed (a chart left without members is not written), an unreadable split member becomes
/// <c>null</c>, and an unreadable scope member drops the scope (the chart then shows only on the telemetry list).
/// <code>"trendCharts":[{"name","caption","members":["Temperature"],"aggregate":"avg","envelope":true,"splitBy":"MachineId"|null,
///   "scope":"MachineId"|null,"scopeEntity":"Demo.Machine"|null,"defaultRange":"24h"}]</code>
/// </summary>
internal static class MetaTrendWriter
{
    public static void Write(Utf8JsonWriter w, EntityDescriptor e, EntityPermissions p, TextSource text)
    {
        if (e.Kind != EntityKind.Telemetry || e.TrendCharts.Count == 0 || !p.CanRead || !p.CanReadMember(e.TimeIndex)) return;
        w.WriteStartArray("trendCharts");
        foreach (var c in e.TrendCharts)
        {
            var members = c.Members.Where(p.CanReadMember).ToList();
            if (members.Count == 0) continue;
            w.WriteStartObject();
            w.WriteString("name", c.Name);
            w.WriteString("caption", text.Trend(e, c));
            w.WriteStartArray("members");
            foreach (var i in members) w.WriteStringValue(e.Members[i].Name);
            w.WriteEndArray();
            w.WriteString("aggregate", SeriesBuckets.FunctionName(c.Aggregate));
            w.WriteBoolean("envelope", c.Envelope);
            if (c.SplitBy >= 0 && p.CanReadMember(c.SplitBy)) w.WriteString("splitBy", e.Members[c.SplitBy].Name); else w.WriteNull("splitBy");
            if (c.Scope >= 0 && p.CanReadMember(c.Scope))
            {
                w.WriteString("scope", e.Members[c.Scope].Name);
                w.WriteString("scopeEntity", c.ScopeEntityId);
            }
            else
            {
                w.WriteNull("scope");
                w.WriteNull("scopeEntity");
            }
            w.WriteString("defaultRange", c.DefaultRange);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}

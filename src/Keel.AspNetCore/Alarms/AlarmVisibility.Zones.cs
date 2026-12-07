using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Alarms;

namespace Keel.AspNetCore.Alarms;

/// <summary>
/// Site zones of alarms (<c>"timeZone"</c> on alarm items): the business zone of each scope object as the caller reads it (the same per-hop
/// security as per-row periods, so a hidden site yields nothing), loaded once per response for the alarms about to be written. Absent when
/// the scope entity has no business zone or the object's zone falls back to the organization's.
/// </summary>
internal sealed partial class AlarmVisibility
{
    private readonly Dictionary<(string Entity, Guid Id), string> _zones = [];

    /// <summary>Loads the scope objects' zones of <paramref name="alarms"/> (at most 500 per scope entity).</summary>
    public Task LoadZonesAsync(IEnumerable<AlarmInstance> alarms) => LoadZonesAsync(alarms.Select(a => (a.RuleId, a.ScopeId)));

    /// <summary>Loads the scope objects' zones of alarms given as (rule, scope object).</summary>
    public async Task LoadZonesAsync(IEnumerable<(string RuleId, Guid ScopeId)> alarms)
    {
        if (!call.Runtime.UsesBusinessTime) return;
        var registry = call.Runtime.Registry;
        foreach (var group in alarms.Where(a => Rules.ContainsKey(a.RuleId)).GroupBy(a => Rules[a.RuleId].Rule.ScopeEntityId))
        {
            if (registry.Find(group.Key) is not { Kind: EntityKind.Entity, BusinessZone: not null } entity || !call.Permissions.For(entity).CanRead) continue;
            var ids = group.Select(a => a.ScopeId).Distinct().Where(id => !_zones.ContainsKey((entity.Id, id)))
                .Take(Keel.Runtime.Sql.SqlCompiler.MaxBusinessKeyIds).ToList();
            if (ids.Count == 0) continue;
            var postgres = call.Runtime.Postgres;
            var spec = postgres.Compiler.BuildBusinessKeys(entity, ids, call.Permissions.For(entity), call.Context);
            foreach (var row in await postgres.ReadRowsAsync(spec, call.Context, call.Aborted))
                if (!row[1].IsNull && Keel.Runtime.Time.KeelTimeZones.Find(row[1].AsString) is { } zone)
                    _zones[(entity.Id, row[0].AsGuid)] = Keel.Runtime.Time.KeelTimeZones.IdOf(zone);
        }
    }

    private void WriteZone(Utf8JsonWriter w, AlarmInstance alarm, AlarmRuleDescriptor rule)
    {
        if (_zones.TryGetValue((rule.ScopeEntityId, alarm.ScopeId), out var zone)) w.WriteString("timeZone", zone);
    }
}

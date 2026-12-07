using System.Text;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Runtime.I18n;
using Keel.Runtime.Schedules;
using Keel.Runtime.Views;
using Keel.Views;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Schedules;

internal sealed partial class ScheduleSources
{
    /// <summary>
    /// Checks, when a schedule is saved, that the caller can read its source now (the same REST handlers with a one-row probe); null when it
    /// can, else the problem text. Runs re-check with the owner's and each recipient's permissions at that time.
    /// </summary>
    public async Task<string?> ProbeAsync(ScheduleInput input, KeelCall call, CancellationToken ct)
    {
        var reader = new ScheduleReader(new RunAsIdentity(call.User, call.TimeZoneId), call.Permissions, call.Text,
            new ReaderFormat(call.FormatLocale, call.ViewerZone, call.Text), call.User.UserName, null, false);
        var src = input.Source;
        var unavailable = call.Text.Message(ScheduleMessageCodes.SourceUnavailable, ScheduleMessageCodes.English[ScheduleMessageCodes.SourceUnavailable]);
        switch (src.Type)
        {
            case ScheduleSourceType.Export:
                if (runtime.Registry.Find(src.Entity!) is not { } entity || !call.Permissions.CanExport(entity)) return unavailable;
                return await QueryProbeAsync(reader, ScheduleInvoker.Query, $"/api/data/{entity.Id}/query", new() { ["entityId"] = entity.Id },
                    OneRow(src.QueryJson ?? "{}"), ct);
            case ScheduleSourceType.Dashboard when IsRuntimeDashboard(src.Dashboard, out var runtimeId):
                return await RuntimeDashboardProbeAsync(reader, runtimeId, unavailable, ct);
            case ScheduleSourceType.Dashboard:
                var dashboard = runtime.Views.Dashboards.FirstOrDefault(d => d.Id == src.Dashboard);
                return dashboard is not null && DashboardRegistry.Visible(runtime.Registry, dashboard, call.Permissions, call.Context)
                    .Any(w => w.Kind == DashboardWidgetKind.Kpi) ? null : unavailable;
            case ScheduleSourceType.Alarms:
                return runtime.AlarmsActive ? null : unavailable;
            case ScheduleSourceType.ObjectSet:
                var set = await CallAsync(reader, ScheduleInvoker.SetGet, "GET", $"/api/object-sets/{src.Set}", new() { ["name"] = src.Set }, null, null,
                    1024 * 1024, ct);
                return set.IsSuccess ? null : ProblemText(set) ?? unavailable;
            default:
                if (runtime.Registry.Find(src.Entity!) is not { Key: not null } watched
                    || !runtime.Registry.StateMachines.Any(m => m.EntityId == watched.Id)) return "The entity has no state machine.";
                var filter = src.FilterJson ?? "{\"field\":\"" + watched.Key!.Name + "\",\"op\":\"isNotNull\"}";
                return await QueryProbeAsync(reader, ScheduleInvoker.Query, $"/api/data/{watched.Id}/query", new() { ["entityId"] = watched.Id },
                    "{\"filter\":" + filter + ",\"take\":1}", ct);
        }
    }

    private async Task<string?> QueryProbeAsync(ScheduleReader reader, RequestDelegate handler, string path,
        Microsoft.AspNetCore.Routing.RouteValueDictionary routes, string body, CancellationToken ct)
    {
        var result = await CallAsync(reader, handler, "POST", path, routes, null, Encoding.UTF8.GetBytes(body), 4 * 1024 * 1024, ct);
        return result.IsSuccess ? null : ProblemText(result) ?? $"The source cannot be read ({result.Status}).";
    }

    /// <summary>The query of an export source limited to one row (no keyset position).</summary>
    private static string OneRow(string queryJson)
    {
        using var doc = JsonDocument.Parse(queryJson);
        return ScheduleJson.ToJson(w =>
        {
            w.WriteStartObject();
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Name is not ("take" or "after")) p.WriteTo(w);
            w.WriteNumber("take", 1);
            w.WriteEndObject();
        });
    }
}

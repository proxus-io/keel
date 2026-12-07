using DemoCenter.Module;
using Keel.AspNetCore;
using Keel.Data.Postgres;
using Keel.Data.Postgres.BusinessTime;
using Keel.Runtime.Time;

namespace DemoCenter.Host.Seeding;

#region demo:calendar-seed
/// <summary>
/// Feature telemetry.work-calendar: Acme's work calendars (tenant data in <c>keel.work_calendar</c>, audited like any calendar write).
/// ThreeShift (Berlin, Chicago): production day from 06:00, Early 06–14, Late 14–22 and Night 22–06 Monday to Friday, Christmas and New
/// Year off every year. TwoShift (Bursa): Early and Late Monday to Saturday, Republic Day off. Only missing calendars are created.
/// </summary>
internal static class WorkCalendarSeed
{
    private static readonly (string Name, string Caption, string Definition)[] Calendars =
    [
        (ProductionCountSeed.ThreeShift, "Three shifts (Mon–Fri)", """
            {"productionDayStart":"06:00","shifts":[
              {"name":"Early","caption":"Early shift","start":"06:00","end":"14:00","days":["mon","tue","wed","thu","fri"]},
              {"name":"Late","caption":"Late shift","start":"14:00","end":"22:00","days":["mon","tue","wed","thu","fri"]},
              {"name":"Night","caption":"Night shift","start":"22:00","end":"06:00","days":["mon","tue","wed","thu","fri"]}],
             "holidays":[{"date":"2026-12-25","name":"Christmas","yearly":true},{"date":"2027-01-01","name":"New Year","yearly":true}]}
            """),
        (ProductionCountSeed.TwoShift, "Two shifts (Mon–Sat)", """
            {"productionDayStart":"06:00","shifts":[
              {"name":"Early","caption":"Early shift","start":"06:00","end":"14:00","days":["mon","tue","wed","thu","fri","sat"]},
              {"name":"Late","caption":"Late shift","start":"14:00","end":"22:00","days":["mon","tue","wed","thu","fri","sat"]}],
             "holidays":[{"date":"2026-10-29","name":"Republic Day","yearly":true}]}
            """),
    ];

    public static async Task<string?> RunAsync(KeelRuntime runtime, CancellationToken cancellationToken = default)
    {
        var store = new PgWorkCalendarStore(runtime.Postgres.DataSource);
        var created = new List<string>();
        await using (var session = runtime.CreateSystemSession(DemoTenants.Acme, "demo seed: work calendars"))
        {
            foreach (var (name, caption, definition) in Calendars)
            {
                if (await store.FindAsync(session.Context, name, cancellationToken) is not null) continue;
                var canonical = WorkCalendarJson.ToJson(WorkCalendarJson.Parse(name, definition));
                await PgWorkCalendarStore.CreateAsync((KeelSession)session, name, caption, canonical, cancellationToken);
                created.Add(name);
            }
            if (created.Count == 0) return null;
            await session.CommitAsync(cancellationToken);
        }
        runtime.InvalidateBusinessTime(DemoTenants.Acme);
        return "telemetry.work-calendar: calendars " + string.Join(", ", created);
    }
}
#endregion

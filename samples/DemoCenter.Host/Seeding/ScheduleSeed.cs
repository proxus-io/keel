using DemoCenter.Module;
using Keel.AspNetCore;
using Keel.Data.Postgres.Schedules;
using Keel.Runtime.Schedules;

namespace DemoCenter.Host.Seeding;

#region demo:schedule-seed
/// <summary>
/// Feature integration.schedules: the Acme admin owns a report "Weekday orders export" (every weekday 07:00 Europe/Istanbul, the Orders
/// list as XLSX) and a subscription to critical alarms (checked every 15 minutes), stored through the admin's own session like a save
/// from the schedule dialog. Runs only while the admin has no schedule.
/// </summary>
internal static class ScheduleSeed
{
    public static async Task<string?> RunAsync(KeelRuntime runtime, CancellationToken cancellationToken = default)
    {
        if (!runtime.SchedulesActive) return null;
        var admin = DemoPersonas.Admin;
        await using var session = runtime.OpenSession(new Keel.Security.CurrentUser(admin.UserId, admin.TenantId, admin.Id, admin.Roles));
        if (await runtime.ScheduleStore.CountOwnAsync(session.Context, cancellationToken) > 0) return null;
        var now = DateTimeOffset.UtcNow;
        var weekdays = new Recurrence(RecurrenceKind.Weekdays, new TimeOnly(7, 0), TimeZone: "Europe/Istanbul");
        var report = new ScheduleInput(ScheduleKind.Report, "Weekday orders export",
            new ScheduleSource(ScheduleSourceType.Export) { Entity = Order.EntityId, QueryJson = "{}", Label = "Orders" },
            "xlsx", weekdays, [], Email: true, Enabled: true);
        var alarms = new Recurrence(RecurrenceKind.Interval, Minutes: 15);
        var subscription = new ScheduleInput(ScheduleKind.Subscription, "Critical alarms",
            new ScheduleSource(ScheduleSourceType.Alarms) { MinSeverity = "critical" }, "html", alarms, [], Email: true, Enabled: true);
        foreach (var input in new[] { report, subscription })
            await PgScheduleStore.CreateAsync(session, input,
                await runtime.NextRunAsync(admin.TenantId, admin.UserId, input.Recurrence, now, cancellationToken), cancellationToken);
        await session.CommitAsync(cancellationToken);
        return "integration.schedules: a weekday export and an alarm subscription";
    }
}
#endregion

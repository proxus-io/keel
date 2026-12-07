using Keel.AspNetCore.Schedules;
using Keel.Data.Postgres.BusinessTime;
using Keel.Data.Postgres.Schedules;
using Keel.Runtime.Query;
using Keel.Runtime.Schedules;
using Keel.Runtime.Security;
using Keel.Runtime.Settings;
using Keel.Runtime.Time;
using Keel.Security;

namespace Keel.AspNetCore;

/// <summary>Schedules on the runtime: store, activation and next-run computation.</summary>
public sealed partial class KeelRuntime
{
    private PgScheduleStore? _scheduleStore;

    /// <summary>Is the schedule runner and API on (<c>Keel:Schedules:Enabled</c>, PostgreSQL and the user directory)?</summary>
    public bool SchedulesActive => Options.Schedules.Enabled && Options.PostgresConnectionString is not null && Options.Users.Enabled;

    public PgScheduleStore ScheduleStore => _scheduleStore ??= new PgScheduleStore(Postgres.DataSource);

    /// <summary>
    /// The next occurrence of <paramref name="recurrence"/> after <paramref name="after"/>: in its explicit zone (or the owner's anchor zone),
    /// with the named work calendar (else the tenant's <c>Default</c> calendar) for production-day and shift recurrences.
    /// </summary>
    public async Task<DateTimeOffset?> NextRunAsync(Guid tenant, Guid owner, Recurrence recurrence, DateTimeOffset after, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(recurrence);
        var zone = recurrence.TimeZone is { } id && KeelTimeZones.Find(id) is { } z ? z : (await UserAnchorAsync(tenant, owner, ct)).Zone;
        WorkCalendar? calendar = null;
        if (recurrence.UsesCalendar)
        {
            var ctx = CriteriaContext.For(new CurrentUser(Guid.Empty, tenant, "system", [SystemPermissions.RoleName]), Time.GetUtcNow());
            calendar = (await new PgWorkCalendarStore(Postgres.DataSource).FindAsync(ctx, recurrence.Calendar ?? "Default", ct))?.Calendar;
        }
        return recurrence.Next(after, zone, calendar);
    }

    private static void RegisterScheduleSettings(KeelOptions options, IReadOnlyList<string> locales)
    {
        if (!options.Schedules.Enabled || !options.Settings.Enabled) return;
        if (options.Settings.Build(locales).Schema.Find(ScheduleRunner.MailSetting) is not null) return; // options shared by several runtimes
        options.Settings.Register(SettingDescriptor.ForBool(ScheduleRunner.MailSetting, "E-mail my notifications too", "notifications", true));
    }
}

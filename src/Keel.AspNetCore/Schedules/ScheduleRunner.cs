using Keel.AspNetCore.Http;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Files;
using Keel.Data.Postgres.Schedules;
using Keel.Data.Postgres.Users;
using Keel.Runtime.Files;
using Keel.Runtime.I18n;
using Keel.Runtime.Query;
using Keel.Runtime.Schedules;
using Keel.Runtime.Security;
using Keel.Runtime.Settings;
using Keel.Runtime.Time;
using Keel.Runtime.Users;
using Keel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Schedules;

/// <summary>A user a schedule runs for or delivers to, resolved at run time: current roles, language, formatting locale, e-mail.</summary>
internal sealed record ScheduleReader(RunAsIdentity Identity, EffectivePermissions Permissions, TextSource Text, ReaderFormat Format, string Name,
    string? Email, bool MailOptIn);

/// <summary>The outcome of one run.</summary>
public sealed record ScheduleRunResult(ScheduleRunStatus Status, string? Message, int Notifications, string? StateJson = null, string? Pause = null);

/// <summary>
/// Runs one schedule: resolves the OWNER from the user directory now (deactivated or unknown ⇒ paused <c>inactive</c>; may no longer schedule
/// ⇒ paused <c>forbidden</c>), produces the report or subscription check through the REST handlers as that user, in the schedule's zone and
/// the user's language and formatting locale, and delivers it. A report is produced for every recipient with the RECIPIENT's own current
/// permissions (a recipient who cannot read the source is skipped), so a report never shows a reader more than they may see. The owner
/// losing access to the source pauses the schedule (<c>forbidden</c>). Delivery is one system-session commit per run: the notification
/// center entries, the report files (pending <c>keel.file</c> rows of each recipient that expire through the outbox), one <c>keel.mail</c>
/// outbox event per e-mail (retried and dead-lettered by the dispatcher) and a <c>Keel.Schedule</c> audit row.
/// </summary>
public sealed class ScheduleRunner(KeelRuntime runtime, IServiceProvider services)
{
    private readonly ScheduleSources _sources = new(runtime, services);
    private KeelScheduleOptions Options => runtime.Options.Schedules;

    /// <summary>The settings key of the user's e-mail opt-out (<c>notifications.email</c>, default true).</summary>
    public const string MailSetting = "notifications.email";

    public async Task<ScheduleRunResult> RunAsync(StoredSchedule s, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(s);
        var now = runtime.Time.GetUtcNow();
        if (!runtime.UsersActive) return new(ScheduleRunStatus.Skipped, "Schedules need the user directory (Keel:Users:Enabled).", 0);
        var zone = s.Recurrence.TimeZone ?? (await runtime.UserAnchorAsync(s.TenantId, s.OwnerId, ct)).ZoneId;
        var owner = await ReaderAsync(s.TenantId, s.OwnerId, zone, ct);
        if (owner is null) return new(ScheduleRunStatus.Paused, "The owner is deactivated or unknown.", 0, Pause: SchedulePause.Inactive);
        if (!owner.Permissions.CanSchedule(Options.RequireCapability))
            return new(ScheduleRunStatus.Paused, "The owner may no longer schedule.", 0, Pause: SchedulePause.Forbidden);
        var outputs = new List<(ScheduleReader Reader, ReaderOutput Output)>();
        var first = await ProduceAsync(s, owner, now, ct);
        if (first.Status == ScheduleRunStatus.Failed)
            return first.Unavailable ? new(ScheduleRunStatus.Paused, first.Error, 0, Pause: SchedulePause.Forbidden)
                : new(ScheduleRunStatus.Failed, first.Error, 0, Pause: s.Failures + 1 >= Options.MaxFailures ? SchedulePause.Failures : null);
        outputs.Add((owner, first));
        var skipped = 0;
        if (s.Kind == ScheduleKind.Report)
            foreach (var id in s.Recipients.Where(r => r != s.OwnerId))
            {
                var reader = await ReaderAsync(s.TenantId, id, zone, ct);
                var output = reader is null ? null : await ProduceAsync(s, reader, now, ct);
                if (reader is null || output!.Status == ScheduleRunStatus.Failed) skipped++;
                else outputs.Add((reader, output));
            }
        var delivered = outputs.Where(o => o.Output.Status == ScheduleRunStatus.Ok).ToList();
        if (delivered.Count > 0) await DeliverAsync(s, delivered, now, ct);
        var message = skipped > 0 ? $"{skipped} recipient(s) skipped (inactive or without access)." : null;
        return new(delivered.Count > 0 ? ScheduleRunStatus.Ok : ScheduleRunStatus.Empty, message, delivered.Count, first.StateJson);
    }

    private Task<ReaderOutput> ProduceAsync(StoredSchedule s, ScheduleReader reader, DateTimeOffset now, CancellationToken ct) => s.Source.Type switch
    {
        ScheduleSourceType.Export => _sources.ExportAsync(s, reader, now, ct),
        ScheduleSourceType.Dashboard => _sources.DashboardAsync(s, reader, now, ct),
        ScheduleSourceType.Alarms => _sources.AlarmsAsync(s, reader, s.Kind == ScheduleKind.Report ? null : s.LastRunAt ?? s.CreatedAt, ct),
        ScheduleSourceType.ObjectSet => _sources.ObjectSetAsync(s, reader, ct),
        _ => _sources.WatchAsync(s, reader, ct),
    };

    /// <summary>
    /// The user as the directory knows them now (null: unknown or deactivated): effective roles per <c>Keel:Users:RoleSource</c> from the
    /// roles of their last token and the assigned ones, their language (<c>ui.locale</c>), formatting locale and e-mail preference.
    /// </summary>
    internal async Task<ScheduleReader?> ReaderAsync(Guid tenant, Guid userId, string zoneId, CancellationToken ct)
    {
        var system = CriteriaContext.For(new CurrentUser(Guid.Empty, tenant, "system", [SystemPermissions.RoleName]), runtime.Time.GetUtcNow());
        var d = await new PgUserStore(runtime.Postgres.DataSource).GetAsync(system, userId, ct);
        if (d is null || !d.Active) return null;
        var roles = UserRoleRules.Effective(runtime.Options.Users.RoleSource, d.TokenRoles, d.Roles);
        var user = new CurrentUser(userId, tenant, d.DisplayName ?? userId.ToString("D"), roles);
        var layers = await runtime.TimeLayersAsync(tenant, userId, includeUser: true, ct);
        string? Setting(string key) => (layers.User is { } u && !layers.Tenant.IsLocked(key) ? u.Values.GetValueOrDefault(key)?.Text : null)
            ?? layers.Tenant.Values.GetValueOrDefault(key)?.Text ?? runtime.SettingDefaults.GetValueOrDefault(key)?.Text;
        var text = runtime.Catalog.For(Setting(BuiltInSettings.Locale) ?? runtime.Options.DefaultLocale);
        var resolved = TimeResolution.Resolve(layers.Tenant, layers.User, runtime.SettingDefaults, null, null, null, text.Locale,
            runtime.Options.DefaultTimeZone, layers.DeviceZone);
        var zone = KeelTimeZones.Find(zoneId) ?? resolved.ViewerZone;
        var optIn = (layers.User?.Values.GetValueOrDefault(MailSetting) ?? layers.Tenant.Values.GetValueOrDefault(MailSetting))?.Flag ?? true;
        return new ScheduleReader(new RunAsIdentity(user, KeelTimeZones.IdOf(zone)), runtime.Security.For(user), text,
            new ReaderFormat(resolved.FormatLocale, zone, text), user.UserName, d.Email, optIn);
    }

    private async Task DeliverAsync(StoredSchedule s, List<(ScheduleReader Reader, ReaderOutput Output)> outputs, DateTimeOffset now, CancellationToken ct)
    {
        var retention = Options.FileRetention < runtime.Options.FilesPendingTtl ? Options.FileRetention : runtime.Options.FilesPendingTtl;
        var mailRoutes = runtime.Journal.Routes.Of(MailHandler.Topic);
        var mail = mailRoutes.Count > 0 && services.GetService<IKeelMailSender>() is { IsEnabled: true } && s.Email;
        var blobs = services.GetRequiredService<IBlobStore>();
        var files = new PgFileStore(runtime.Postgres.DataSource);
        var expire = runtime.Journal.Routes.Of(FileTopics.Expire);
        await using var session = KeelSession.CreateSystem(runtime.Postgres, s.TenantId, "schedule " + s.Id.ToString("D"), now, services, runtime.Logger);
        session.AuditChannel = "schedule";
        var commands = new List<Npgsql.NpgsqlBatchCommand>();
        var kind = s.Source.Type switch
        {
            ScheduleSourceType.Export or ScheduleSourceType.Dashboard => "report",
            ScheduleSourceType.Alarms => "alarm",
            ScheduleSourceType.ObjectSet => "objectSet",
            _ => "watch",
        };
        var mails = 0;
        foreach (var (reader, output) in outputs)
        {
            var user = reader.Identity.User;
            NotificationFile? file = null;
            if (output.File is { } bytes)
            {
                var key = new BlobKey(s.TenantId, Guid.CreateVersion7());
                var written = await blobs.PutAsync(key, new MemoryStream(bytes, writable: false), Options.MaxFileBytes, ct);
                await files.InsertPendingAsync(CriteriaContext.For(user, now), new NewFile(key.FileId, Keel.Runtime.Files.FileNames.Sanitize(output.FileName!),
                    output.ContentType!, written.Size, written.Sha256, 0), expire, retention, ct);
                file = new NotificationFile(key.FileId, output.FileName!, written.Size, output.ContentType!, now + retention);
            }
            var text = file is null ? output.Text : output.Text + "\n" + reader.Text.Message(ScheduleMessageCodes.FileExpires,
                ScheduleMessageCodes.English[ScheduleMessageCodes.FileExpires], ("until", reader.Format.DateTime(file.ExpiresAt)));
            commands.Add(PgNotificationStore.Insert(s.TenantId, new NotificationEntry(Guid.CreateVersion7(), user.UserId, kind,
                output.Title, text, s.Id, file, output.Link?.Entity, output.Link?.Id, now, null)));
            if (!mail || !reader.MailOptIn || reader.Email is not { Length: > 0 } email) continue;
            var footer = reader.Text.Message(ScheduleMessageCodes.MailFooter, ScheduleMessageCodes.English[ScheduleMessageCodes.MailFooter],
                ("name", s.Name), ("owner", s.OwnerName));
            var html = "<html><body style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px\"><h2 style=\"font-size:18px\">" +
                System.Net.WebUtility.HtmlEncode(output.Title) + "</h2>" + (output.Html ?? "<pre>" + System.Net.WebUtility.HtmlEncode(output.Text) + "</pre>") +
                "<p style=\"color:#666;font-size:12px\">" + System.Net.WebUtility.HtmlEncode(footer) + "</p></body></html>";
            var payload = MailHandler.Payload(email, reader.Name, output.Title, output.Text + "\n\n" + footer, html, file?.Id, file?.FileName, file?.ContentType);
            foreach (var consumer in mailRoutes)
                commands.Add(PgNotificationStore.OutboxCommand(s.TenantId, user.UserId, consumer, MailHandler.Topic, payload));
            mails++;
        }
        await PgNotificationStore.WriteAsync(session, commands, ct);
        session.RecordFrameworkAudit(PgScheduleStore.AuditEntity, s.Id, Keel.Runtime.Audit.AuditOp.Action,
            "[{\"a\":\"$run\",\"notifications\":" + outputs.Count + ",\"mails\":" + mails + "}]");
        await session.CommitAsync(ct);
        if (mails > 0 || expire.Count > 0) runtime.Journal.Signal.Pulse();
    }
}

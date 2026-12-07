using System.Collections.Frozen;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Alarms;
using Keel.Metadata;
using Keel.Runtime.Alarms;
using Keel.Runtime.Live;

namespace Keel.AspNetCore;

public sealed partial class KeelRuntime
{
    /// <summary>The user setting that mutes the toasts of new critical alarms (registered when the model declares alarm rules).</summary>
    public const string AlarmToastsSetting = "alarms.toasts";

    private FrozenDictionary<string, AlarmRuleDescriptor>? _alarmRules;
    private PgAlarmStore? _alarmStore;
    private Alarms.AlarmEngine? _alarmEngine;

    /// <summary>Alarm instances, timelines and rule memory (PostgreSQL).</summary>
    public PgAlarmStore AlarmStore => _alarmStore ??= new PgAlarmStore(Postgres.DataSource);

    /// <summary>The alarm evaluator (also used directly by tests and demo seeding for deterministic passes).</summary>
    public Alarms.AlarmEngine AlarmEngine => _alarmEngine ??= new Alarms.AlarmEngine(this);

    /// <summary>Every alarm rule of the model by id.</summary>
    public FrozenDictionary<string, AlarmRuleDescriptor> AlarmRules =>
        _alarmRules ??= AlarmSecurity.AllRules(Registry).ToFrozenDictionary(r => r.Id, StringComparer.Ordinal);

    /// <summary>Are alarms in use (<c>Keel:Alarms:Enabled</c>, rules in the model and a PostgreSQL connection string)?</summary>
    public bool AlarmsActive => Options.Alarms.Enabled && AlarmRules.Count > 0 && Options.PostgresConnectionString is not null;

    /// <summary>
    /// Announces alarm transitions of <paramref name="session"/>'s unit of work: with the PostgreSQL live transport as NOTIFY inside the
    /// transaction (delivered on COMMIT to every node); call <see cref="PublishAlarmsAfterCommit"/> after COMMIT for the local transport.
    /// </summary>
    public async Task NotifyAlarmsAsync(KeelSession session, IReadOnlyList<AlarmChange> changes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0 || !Options.Live.IsActive || Options.Live.Transport != LiveTransport.Postgres) return;
        await PgAlarmStore.NotifyAsync(session, Options.Live.Channel, AlarmLiveCodec.Encode(changes), ct);
    }

    /// <summary>The local live transport: publishes committed alarm transitions to this node's subscribers.</summary>
    public void PublishAlarmsAfterCommit(IReadOnlyList<AlarmChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0 || !Options.Live.IsActive || Options.Live.Transport != LiveTransport.Local) return;
        Live.PublishAlarms(changes);
    }

    private static void RegisterAlarmSettings(KeelOptions options, ModelRegistry registry, IReadOnlyList<string> locales)
    {
        if (!registry.Entities.Any(e => e.Alarms.Count > 0) || !options.Settings.Enabled) return;
        if (options.Settings.Build(locales).Schema.Find(AlarmToastsSetting) is not null) return; // options shared by several runtimes
        options.Settings.Register(Keel.Runtime.Settings.SettingDescriptor.ForBool(AlarmToastsSetting, "Pop-ups for new critical alarms", "notifications", true));
    }
}

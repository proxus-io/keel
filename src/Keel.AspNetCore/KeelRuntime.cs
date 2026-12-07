using Keel.Data.ClickHouse;
using Keel.Data.Postgres;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Keel.Runtime.Views;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Keel.AspNetCore;

/// <summary>
/// The per-application Keel services (singleton): model, security engine and the two executors. Data stores are created on
/// first use, so a host without telemetry needs no ClickHouse settings (and vice versa).
/// </summary>
public sealed partial class KeelRuntime : IAsyncDisposable
{
    private readonly Lazy<PostgresExecutor> _postgres;
    private readonly Lazy<ClickHouseExecutor> _clickHouse;
    /// <summary>Pooled ClickHouse HTTP connections idle longer than this are closed client-side (below the server's 30 s keep-alive).</summary>
    public static readonly TimeSpan ClickHouseIdleTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _http;
    private readonly Lazy<Meta.ViewLayerCache> _layers;

    public KeelRuntime(KeelOptions options, TimeProvider time, ILoggerFactory? loggers = null,
        IEnumerable<Keel.Events.IKeelEventHandler>? handlers = null)
    {
        if (options.Modules.Count == 0)
            throw new InvalidOperationException("Keel: no modules configured. Pass Keel.Generated.KeelModules.All to AddKeel.");
        Options = options;
        Time = time;
        Logger = (loggers ?? NullLoggerFactory.Instance).CreateLogger("Keel");
        // The time zone database must resolve IANA zones (tzdata on Linux): otherwise every non-UTC zone silently degrades.
        if (Keel.Runtime.Time.KeelTimeZones.SelfCheck() is { } tzProblem)
        {
            if (options.RequireTimeZoneData) throw new InvalidOperationException(tzProblem);
            LogTimeZoneData(Logger, tzProblem);
        }
        Registry = new ModelRegistry(options.Modules);
        Security = new SecurityEngine(Registry, [.. options.Modules.SelectMany(m => m.Roles), .. options.AdditionalRoles], options.Audit);
        Keel.Runtime.Logic.StateMachineRules.Validate(Registry);
        Keel.Runtime.Numbering.AutoNumberRules.Validate(Registry);
        foreach (var issue in Keel.Runtime.Logic.StateMachineRules.UnreadableGuardFields(Security))
            LogGuardField(Logger, issue.Role, issue.Transition, issue.Message);
        Views = ViewRegistry.Build(Registry, [.. options.ViewLayers.Select(l => new ViewLayer("app", l.Name, ViewDiffJson.ParseLayer(l.Json)))],
            options.Audit);
        ObjectSets = Keel.Runtime.ObjectSets.ObjectSetRegistry.Build(Registry);
        Handlers = [.. handlers ?? []];
        options.Live.Validate();
        Live = new Live.LiveHub(options.Live, Registry);
        Journal = new CommitJournal(Registry, options.Audit, OutboxRoutes.From(Handlers))
        {
            FileDetachedGrace = options.FilesDetachedGrace,
            Live = options.Live.IsActive ? options.Live.Transport : Keel.Runtime.Live.LiveTransport.Off,
            LiveChannel = options.Live.Channel,
            LiveMaxIds = options.Live.MaxIdsPerEvent,
            LocalSink = Live,
        };
        foreach (var issue in Views.CodeIssues)
            LogViewIssue(Logger, issue.Layer + ":" + issue.Scope, issue.ViewId, issue.OpIndex, issue.Code + ": " + issue.Message);
        Catalog = new TranslationCatalog(
            [.. options.Modules.SelectMany(m => m.Translations), .. options.Translations.Select(t => TranslationJson.Parse(t.Locale, t.Json))],
            options.DefaultLocale);
        foreach (var (locale, key) in TranslationKeys.Unknown(Catalog, Registry, Views)) LogUnknownTranslation(Logger, key, locale);
        // Fails fast on a broken setting registration or an invalid Keel:Settings:Defaults value.
        options.Settings.StartPages = [.. Views.Dashboards.Select(d => d.Id)];
        options.Settings.RuntimeStartPages = options.Dashboards.Enabled && options.PostgresConnectionString is not null;
        RegisterAlarmSettings(options, Registry, Catalog.Locales);
        RegisterScheduleSettings(options, Catalog.Locales);
        if (options.Settings.Enabled) options.Settings.Build(Catalog.Locales);
        options.Users.Validate(Security);
        options.Alarms.Validate(Registry, Security);
        CompilerOptions = new SqlCompilerOptions
        {
            CursorKey = options.CursorKey ?? System.Security.Cryptography.RandomNumberGenerator.GetBytes(32),
            MaxTelemetryRowRange = options.MaxTelemetryRowRange ?? TimeSpan.FromDays(31),
        };
        // Idle connections are dropped before ClickHouse's keep_alive_timeout (server default 30 s) closes them: reusing a
        // connection the server is closing at that moment failed a query with net_http_invalid_response_status_line (bench/RESULTS.md).
        _http = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = ClickHouseIdleTimeout,
        })
        {
            Timeout = TimeSpan.FromSeconds(100),
        };
        _postgres = new(() =>
        {
            var cs = options.PostgresConnectionString
                ?? throw new InvalidOperationException($"Keel: missing PostgreSQL connection string ({KeelOptions.AppConnectionStringKey}).");
            return new PostgresExecutor(new KeelPostgresDataSource(cs, statementTimeout: options.StatementTimeout),
                new SqlCompiler(Registry, PostgresDialect.Instance, CompilerOptions))
            {
                Journal = Journal,
                Numbering = new() { Override = options.NumberingTimeZone, TimeZone = options.DefaultTimeZone, TenantTimeZone = options.NumberingTenantTimeZone },
                SystemTime = TenantAnchor,
                BusinessTimeChanged = InvalidateBusinessTime,
                UserTime = UserAnchor,
            };
        });
        _layers = new(() => new Meta.ViewLayerCache(this));
        _clickHouse = new(() =>
        {
            var ch = options.ClickHouse ?? throw new InvalidOperationException("Keel: missing ClickHouse settings (Keel:ClickHouse:Endpoint).");
            return new ClickHouseExecutor(new ClickHouseClient(_http, ch), new SqlCompiler(Registry, ClickHouseDialect.Instance, CompilerOptions));
        });
    }

    public KeelOptions Options { get; }
    public TimeProvider Time { get; }
    public ILogger Logger { get; }
    public ModelRegistry Registry { get; }
    public SecurityEngine Security { get; }
    /// <summary>Code-layer views (defaults, fluent EntityViews, app layers), untrimmed.</summary>
    public ViewRegistry Views { get; }
    public SqlCompilerOptions CompilerOptions { get; }
    /// <summary>Translations of the framework, the modules and the host (<see cref="TranslationCatalog"/>).</summary>
    public TranslationCatalog Catalog { get; }
    /// <summary>Registered outbox consumers (<see cref="Keel.Events.IKeelEventHandler"/>), unique by name.</summary>
    public IReadOnlyList<Keel.Events.IKeelEventHandler> Handlers { get; }
    /// <summary>The node's real-time subscribers (<c>GET /api/events</c>).</summary>
    public Live.LiveHub Live { get; }
    /// <summary>Audit trail and outbox fan-out written by every session commit.</summary>
    public CommitJournal Journal { get; }
    /// <summary>Database view layers (tenant / role / user) and their merges.</summary>
    internal Meta.ViewLayerCache ViewLayers => _layers.Value;
    public PostgresExecutor Postgres => _postgres.Value;
    public ClickHouseExecutor ClickHouse => _clickHouse.Value;

    /// <summary>A secured unit of work (<see cref="KeelSession"/>) for <paramref name="user"/> with its role permissions.</summary>
    public KeelSession OpenSession(Keel.Security.CurrentUser user, IServiceProvider? services = null) =>
        KeelSession.Open(Postgres, user, Security.For(user), Time.GetUtcNow(), services, Logger);

    /// <summary>
    /// A system session for trusted server code in <paramref name="tenantId"/> (no role permissions; the tenant applies). The reason is
    /// mandatory and logged with the tenant (event 20) so privileged work stays auditable.
    /// </summary>
    public KeelSession CreateSystemSession(Guid tenantId, string reason, IServiceProvider? services = null) =>
        KeelSession.CreateSystem(Postgres, tenantId, reason, Time.GetUtcNow(), services, Logger);

    [LoggerMessage(EventId = 80, Level = LogLevel.Warning,
        Message = "Role {Role} may run transition {Transition} but cannot read its guard ({Detail}); $actions reveals whether the guard holds")]
    private static partial void LogGuardField(ILogger logger, string role, string transition, string detail);

    [LoggerMessage(EventId = 32, Level = LogLevel.Warning, Message = "{Problem} Continuing (Keel:Time:RequireTimeZoneData=false): only UTC works.")]
    private static partial void LogTimeZoneData(ILogger logger, string problem);

    [LoggerMessage(EventId = 31, Level = LogLevel.Warning, Message = "Unknown translation key {Key} ({Locale})")]
    private static partial void LogUnknownTranslation(ILogger logger, string key, string locale);

    [LoggerMessage(EventId = 30, Level = LogLevel.Warning, Message = "Keel view diff {Layer}/{ViewId}#{OpIndex}: {Message}")]
    private static partial void LogViewIssue(ILogger logger, string layer, string viewId, int opIndex, string message);

    public async ValueTask DisposeAsync()
    {
        if (_postgres.IsValueCreated) await _postgres.Value.DataSource.DisposeAsync();
        _http.Dispose();
    }
}

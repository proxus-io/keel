using System.Globalization;
using Keel.Data.ClickHouse;
using Keel.Modules;
using Keel.Security;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore;

/// <summary>
/// Options of <see cref="KeelServiceCollectionExtensions.AddKeel"/>. Read from configuration first
/// (<see cref="ReadFrom"/>, handwritten — no reflection-based binder), then adjusted by the host's configure delegate.
/// <list type="bullet">
/// <item><c>ConnectionStrings:KeelApp</c> — PostgreSQL as the application role <c>keel_app</c> (RLS enforced).</item>
/// <item><c>Keel:ClickHouse:Endpoint|User|Password|Database</c> — telemetry store. <c>User</c> should be the restricted user created
/// by <c>keel ch apply</c> (tenant row policies, see <c>ClickHouseTenantPolicy</c>); <c>AdminUser|AdminPassword</c> are read by
/// <c>keel ch apply</c> only.</item>
/// <item><c>Keel:Auth:*</c> — see <see cref="KeelAuthOptions"/>.</item>
/// <item><c>Keel:Query:CursorKey</c> (base64, ≥ 32 bytes; shared by all nodes), <c>Keel:Query:MaxTelemetryRowRangeDays</c>.</item>
/// <item><c>Keel:Http:MaxRequestBodyBytes</c> (default 1 MiB).</item>
/// <item><c>Keel:Telemetry:MaxFutureSkewSeconds</c> (default 900), <c>Keel:Telemetry:MaxAgeDays</c> (default: the entity's TTL, else 400)
/// — accepted ingest time window, see <see cref="TelemetryIngestLimits"/>.</item>
/// <item><c>Keel:Database:SchemaCheck</c>: <c>warn</c> (default: log a model/database mismatch at startup and report it on
/// <c>/health/ready</c>), <c>fail</c> (also stop the host) or <c>off</c>.</item>
/// <item><c>Keel:Database:StatementTimeout</c>: server-side limit of every statement of a request's transaction (<c>SET LOCAL
/// statement_timeout</c>); seconds (<c>30</c>) or a TimeSpan (<c>00:00:30</c>); <c>0</c> = the server's setting. Default 30 s. A
/// cancelled statement is a 503 problem with <c>"code": "timeout"</c>.</item>
/// <item><c>Keel:Views:DatabaseLayers</c> (default true: tenant/role/user view diffs stored in <c>keel.model_difference</c>),
/// <c>Keel:Views:LayerCacheSeconds</c> (default 30), <c>Keel:Views:AllowUserLayers</c> (default true). App layers are added in code
/// with <see cref="AddViewLayer"/>.</item>
/// <item><c>Keel:Audit:Mode</c> (<c>optIn</c> default | <c>all</c>), <c>Keel:Audit:HistoryForReaders</c> (true),
/// <c>Keel:Audit:ReasonHeader</c> (<c>X-Keel-Reason</c>, ≤ 500 characters), <c>Keel:Audit:ClickHouse</c> (false: also copy audit rows to
/// ClickHouse <c>keel_audit</c> through the outbox), <c>Keel:Audit:Actions</c> (true: record action runs).</item>
/// <item><c>ConnectionStrings:KeelDispatcher</c> (role <c>keel_dispatcher</c>; absent ⇒ the outbox dispatcher is disabled, warning event 40),
/// <c>Keel:Outbox:Enabled|PollMilliseconds|BatchSize|MaxAttempts|LeaseSeconds</c>.</item>
/// <item><c>ConnectionStrings:KeelOwner</c> (optional; lets the host keep monthly audit partitions ahead, see
/// <c>AuditPartitionMaintainer</c>), <c>Keel:Audit:PartitionsAhead</c> (2), <c>Keel:Audit:PartitionIntervalMinutes</c> (720; 0 = off).</item>
/// <item><c>Keel:I18n:DefaultLocale</c> (<c>en</c>), <c>Keel:I18n:LocaleClaim</c> (<c>locale</c>), <c>Keel:I18n:TimeZoneClaim</c>
/// (<c>zoneinfo</c>); host translations are added in code with <see cref="AddTranslations"/>.</item>
/// <item><c>Keel:Files:Root</c> (<c>App_Data/keel-files</c>, blob directory of <see cref="Files.FileSystemBlobStore"/>),
/// <c>Keel:Files:MaxBytes</c> (10 MiB default per file member), <c>Keel:Files:HardMaxBytes</c> (100 MiB cap), <c>Keel:Files:RequireScan</c>
/// (false: a skipped antivirus scan is accepted), <c>Keel:Files:PendingTtlHours</c> (24: unsaved uploads are removed after this) and
/// <c>Keel:Files:DetachedGraceHours</c> (24: replaced / cleared files are removed after this). Removal runs through the outbox
/// (consumer <c>keel.files.cleanup</c>, when the dispatcher is configured) or <c>keel files gc</c>.</item>
/// <item><c>Keel:Branding:Enabled</c> (true: <c>/api/branding</c> is served) and <c>Keel:Branding:MaxImageBytes</c> (262144, at most 1 MiB:
/// size limit of a logo / favicon).</item>
/// <item><c>Keel:Export:MaxRows</c> (50000), <c>Keel:Export:StatementTimeout</c> (120 s), <c>Keel:Export:IncludeSensitive</c> (false).</item>
/// <item><c>Keel:Time:DefaultZone</c> (<c>UTC</c>; env <c>Keel__Time__DefaultZone</c>) — install default time zone (IANA or Windows id) when
/// neither the organization nor the user set <c>time.zone</c>; <c>Keel:Time:RequireTimeZoneData</c> (true: startup fails when the OS time
/// zone database is missing; false: warn only, for UTC-only edge installs).</item>
/// <item><c>Keel:Numbering:TimeZone</c> (unset) — explicit zone of auto-number date tokens for every tenant (compatibility override);
/// unset ⇒ the organization's <c>time.zone</c> (else the install default). A per-tenant zone may also be set in code
/// (<see cref="NumberingTenantTimeZone"/>).</item>
/// <item><c>Keel:Live:*</c> — real-time invalidations over SSE, see <see cref="Live.KeelLiveOptions"/>.</item>
/// <item><c>Keel:Import:*</c> — CSV/XLSX import with preview, see <see cref="Import.KeelImportOptions"/>.</item>
/// <item><c>Keel:Bulk:*</c> — bulk edit / delete of list selections, see <see cref="Bulk.KeelBulkOptions"/>.</item>
/// <item><c>Keel:Attachments:*</c> — attachments of <c>[Attachments]</c> entities, see <see cref="Files.KeelAttachmentOptions"/>.</item>
/// <item><c>Keel:Alarms:*</c> — alarm engine (interval, lag, look-back, limits), see <see cref="Alarms.KeelAlarmOptions"/>.</item>
/// <item><c>Keel:Schedules:*</c>, <c>Keel:Mail:*</c> — scheduled reports and notifications, e-mail delivery.</item>
/// <item><c>Keel:Dashboards:*</c> — runtime dashboards, see <see cref="Dashboards.KeelDashboardOptions"/>.</item>
/// <item><c>Keel:Users:*</c> — user directory, deactivation, role source, operator role, see <see cref="Users.KeelUsersOptions"/>.</item>
/// <item><c>Keel:Settings:Enabled|Defaults:{key}</c> — layered UI settings (view strategy, detail open mode, theme, ...), see <see cref="Settings.KeelSettingsOptions"/>.</item>
/// <item><c>Keel:Mcp:*</c> — Model Context Protocol server at <c>/mcp</c> (off by default), see <see cref="Mcp.KeelMcpOptions"/>.</item>
/// <item><c>Keel:Ai:*</c> — natural-language filters (<c>POST /api/ai/filter/{entityId}</c>, off by default), see <see cref="Ai.KeelAiOptions"/>.</item>
/// <item><c>Keel:Semantic:Enabled|BaseIri|VocabularyIri</c> — JSON-LD context and ld+json objects, see <see cref="Semantic.KeelSemanticOptions"/>.</item>
/// <item><c>Keel:Security:Tools|ViewAsKey|ViewAsMinutes</c> — permission debugger, role matrix and view-as, see <see cref="KeelSecurityToolsOptions"/>.</item>
/// </list>
/// </summary>
public sealed class KeelOptions
{
    public const string AppConnectionStringKey = "ConnectionStrings:KeelApp";
    public const string DispatcherConnectionStringKey = "ConnectionStrings:KeelDispatcher";
    public const string OwnerConnectionStringKey = "ConnectionStrings:KeelOwner";

    /// <summary>Owner-role connection used only for audit partition maintenance (<c>ConnectionStrings:KeelOwner</c>).</summary>
    public string? OwnerConnectionString { get; set; }
    public int AuditPartitionsAhead { get; set; } = 2;
    public TimeSpan AuditPartitionInterval { get; set; } = TimeSpan.FromHours(12);

    /// <summary>Audit settings (<c>Keel:Audit:*</c>).</summary>
    public Runtime.Audit.AuditPolicy Audit { get; set; } = Runtime.Audit.AuditPolicy.Default;
    public string AuditReasonHeader { get; set; } = "X-Keel-Reason";
    public bool AuditToClickHouse { get; set; }
    public bool AuditActions { get; set; } = true;

    /// <summary>Outbox dispatcher (<c>ConnectionStrings:KeelDispatcher</c>, <c>Keel:Outbox:*</c>).</summary>
    public string? DispatcherConnectionString { get; set; }
    public bool OutboxEnabled { get; set; } = true;
    public TimeSpan OutboxPollInterval { get; set; } = TimeSpan.FromSeconds(1);
    public int OutboxBatchSize { get; set; } = 100;
    public int OutboxMaxAttempts { get; set; } = 10;
    public TimeSpan OutboxLease { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Locale of callers that ask for none or an unsupported one (<c>Keel:I18n:DefaultLocale</c>).</summary>
    public string DefaultLocale { get; set; } = "en";
    /// <summary>JWT claim with the user's preferred locale (<c>Keel:I18n:LocaleClaim</c>; OIDC standard <c>locale</c>).</summary>
    public string LocaleClaim { get; set; } = "locale";
    /// <summary>JWT claim with the user's IANA time zone (<c>Keel:I18n:TimeZoneClaim</c>; OIDC standard <c>zoneinfo</c>), passed to the UI.</summary>
    public string TimeZoneClaim { get; set; } = "zoneinfo";

    /// <summary>Blob directory (<c>Keel:Files:Root</c>); relative paths are resolved against the working directory.</summary>
    public string FilesRoot { get; set; } = Path.Combine("App_Data", "keel-files");
    public long FilesMaxBytes { get; set; } = 10L * 1024 * 1024;
    public long FilesHardMaxBytes { get; set; } = 100L * 1024 * 1024;
    public bool FilesRequireScan { get; set; }
    public TimeSpan FilesPendingTtl { get; set; } = TimeSpan.FromHours(24);
    public TimeSpan FilesDetachedGrace { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Tenant branding (<c>/api/branding</c>, <c>Keel:Branding:Enabled</c>); false answers those endpoints 404.</summary>
    public bool BrandingEnabled { get; set; } = true;

    /// <summary>Hard cap of <see cref="BrandingMaxImageBytes"/> (the database CHECK allows 1 MiB).</summary>
    public const long BrandingHardMaxImageBytes = 1024 * 1024;

    /// <summary>Size limit of a branding image (<c>Keel:Branding:MaxImageBytes</c>, default 256 KiB, at most 1 MiB).</summary>
    public long BrandingMaxImageBytes { get; set; } = 256 * 1024;

    /// <summary>Effective upload limit of a file member: its MaxBytes (else <see cref="FilesMaxBytes"/>), capped by <see cref="FilesHardMaxBytes"/>.</summary>
    public long FileMaxBytes(Metadata.FileMemberDescriptor file) =>
        Math.Min(file.MaxBytes > 0 ? file.MaxBytes : FilesMaxBytes, FilesHardMaxBytes);

    private readonly List<(string Locale, string Json)> _translations = [];

    /// <summary>Host translation files (<c>{"keelI18n":1,"messages":{...}}</c>), applied over the modules' translations in order.</summary>
    public IReadOnlyList<(string Locale, string Json)> Translations => _translations;

    /// <summary>Adds host translations for <paramref name="locale"/>; parsed strictly at startup (a malformed file stops the host).</summary>
    public KeelOptions AddTranslations(string locale, string json)
    {
        ArgumentException.ThrowIfNullOrEmpty(locale);
        ArgumentNullException.ThrowIfNull(json);
        _translations.Add((locale, json));
        return this;
    }

    /// <summary>Explicit zone of <see cref="AutoNumberAttribute"/> date tokens and counter scopes for every tenant (<c>Keel:Numbering:TimeZone</c>);
    /// null (default) = the organization's <c>time.zone</c> setting, else <see cref="DefaultTimeZone"/>.</summary>
    public TimeZoneInfo? NumberingTimeZone { get; set; }
    /// <summary>Install default zone (<c>Keel:Time:DefaultZone</c>, default UTC): viewer and organization zone when no setting or claim gives one.</summary>
    public TimeZoneInfo DefaultTimeZone { get; set; } = TimeZoneInfo.Utc;
    /// <summary><c>Keel:Time:RequireTimeZoneData</c> (true): fail at startup when a non-UTC IANA zone cannot be resolved (missing tzdata);
    /// false logs a warning instead (UTC-only edge installs).</summary>
    public bool RequireTimeZoneData { get; set; } = true;
    /// <summary>Optional per-tenant zone of auto numbers (null result = the organization setting); called inside commits, keep it cached.</summary>
    public Func<Guid, TimeZoneInfo?>? NumberingTenantTimeZone { get; set; }

    /// <summary>Exports (<c>Keel:Export:*</c>).</summary>
    public int ExportMaxRows { get; set; } = 50_000;
    public TimeSpan ExportStatementTimeout { get; set; } = TimeSpan.FromSeconds(120);
    public bool ExportIncludeSensitive { get; set; }

    /// <summary>The host's modules, normally <c>Keel.Generated.KeelModules.All</c> (compile-time composition).</summary>
    public IReadOnlyList<KeelModuleManifest> Modules { get; set; } = [];

    /// <summary>Roles in addition to the ones contributed by the modules.</summary>
    public IList<RoleDefinition> AdditionalRoles { get; } = [];

    public string? PostgresConnectionString { get; set; }
    public ClickHouseOptions? ClickHouse { get; set; }
    public KeelAuthOptions Auth { get; } = new();

    /// <summary>Real-time invalidations over SSE (<c>Keel:Live:*</c>, see <see cref="Live.KeelLiveOptions"/>).</summary>
    public Live.KeelLiveOptions Live { get; } = new();

    /// <summary>CSV/XLSX import with preview (<c>Keel:Import:*</c>, see <see cref="Import.KeelImportOptions"/>).</summary>
    public Import.KeelImportOptions Import { get; } = new();

    /// <summary>Bulk edit / delete of list selections (<c>Keel:Bulk:*</c>, see <see cref="Bulk.KeelBulkOptions"/>).</summary>
    public Bulk.KeelBulkOptions Bulk { get; } = new();

    /// <summary>Model Context Protocol server (<c>Keel:Mcp:*</c>, see <see cref="Mcp.KeelMcpOptions"/>); off by default.</summary>
    public Mcp.KeelMcpOptions Mcp { get; } = new();

    /// <summary>Natural-language filters (<c>Keel:Ai:*</c>, see <see cref="Ai.KeelAiOptions"/>); off by default.</summary>
    public Ai.KeelAiOptions Ai { get; } = new();

    /// <summary>Attachments of <c>[Attachments]</c> entities (<c>Keel:Attachments:*</c>, see <see cref="Files.KeelAttachmentOptions"/>).</summary>
    public Files.KeelAttachmentOptions Attachments { get; } = new();

    /// <summary>Layered settings: application defaults, organization defaults and locks, user preferences (<c>Keel:Settings:*</c>, see
    /// <see cref="Settings.KeelSettingsOptions"/>).</summary>
    public Settings.KeelSettingsOptions Settings { get; } = new();

    /// <summary>User directory, role source, operator role (<c>Keel:Users:*</c>, see <see cref="Users.KeelUsersOptions"/>).</summary>
    public Users.KeelUsersOptions Users { get; } = new();

    /// <summary>The alarm engine and API (<c>Keel:Alarms:*</c>, see <see cref="Alarms.KeelAlarmOptions"/>).</summary>
    public Alarms.KeelAlarmOptions Alarms { get; } = new();

    /// <summary>Scheduled reports, subscriptions and notifications (<c>Keel:Schedules:*</c>, see <see cref="Schedules.KeelScheduleOptions"/>).</summary>
    public Schedules.KeelScheduleOptions Schedules { get; } = new();

    /// <summary>Runtime (user-built) dashboards (<c>Keel:Dashboards:*</c>, see <see cref="Dashboards.KeelDashboardOptions"/>).</summary>
    public Dashboards.KeelDashboardOptions Dashboards { get; } = new();

    /// <summary>Outgoing e-mail (<c>Keel:Mail:*</c>, see <see cref="Schedules.KeelMailOptions"/>).</summary>
    public Schedules.KeelMailOptions Mail { get; } = new();

    /// <summary>Linked data: JSON-LD context and ld+json objects, base / vocabulary IRIs (<c>Keel:Semantic:*</c>, see
    /// <see cref="Semantic.KeelSemanticOptions"/>).</summary>
    public Semantic.KeelSemanticOptions Semantic { get; } = new();

    /// <summary>Administrative security tools: explain, role matrix, view-as (<c>Keel:Security:*</c>, see <see cref="KeelSecurityToolsOptions"/>).</summary>
    public KeelSecurityToolsOptions Security { get; } = new();

    /// <summary>HMAC key of keyset cursors. Null ⇒ random per process (single node only).</summary>
    public byte[]? CursorKey { get; set; }
    public TimeSpan? MaxTelemetryRowRange { get; set; }

    /// <summary>Upper bound of every request body Keel reads (default 1 MiB).</summary>
    public long MaxRequestBodyBytes { get; set; } = 1 << 20;

    /// <summary>Accepted time window and partition cap of telemetry ingest.</summary>
    public TelemetryIngestLimits TelemetryIngest { get; set; } = TelemetryIngestLimits.Default;

    /// <summary>Startup comparison of the compiled model with the PostgreSQL schema (<c>Keel:Database:SchemaCheck</c>).</summary>
    public SchemaCheckMode SchemaCheck { get; set; } = SchemaCheckMode.Warn;

    /// <summary>Per-transaction PostgreSQL statement timeout (<c>Keel:Database:StatementTimeout</c>); <see cref="TimeSpan.Zero"/> = server setting.</summary>
    public TimeSpan StatementTimeout { get; set; } = DefaultStatementTimeout;

    public static readonly TimeSpan DefaultStatementTimeout = TimeSpan.FromSeconds(30);

    private readonly List<(string Name, string Json)> _viewLayers = [];

    /// <summary>App view layers (JSON <c>{"keelViews":1,"views":{viewId:[op,...]}}</c>) applied over the code views, in order.</summary>
    public IReadOnlyList<(string Name, string Json)> ViewLayers => _viewLayers;

    /// <summary>Adds an app view layer (see <see cref="ViewLayers"/>); parsed strictly at startup (a malformed file stops the host).</summary>
    public KeelOptions AddViewLayer(string name, string json)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(json);
        _viewLayers.Add((name, json));
        return this;
    }

    /// <summary>Tenant, role and user view layers from the database (<c>Keel:Views:DatabaseLayers</c>).</summary>
    public bool DatabaseViewLayers { get; set; } = true;

    /// <summary>How long database view layers are cached per tenant/user (<c>Keel:Views:LayerCacheSeconds</c>).</summary>
    public TimeSpan ViewLayerCacheDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>May users save their own view layer (<c>Keel:Views:AllowUserLayers</c>).</summary>
    public bool AllowUserViewLayers { get; set; } = true;

    /// <summary>Applies the configuration keys documented on <see cref="KeelOptions"/>.</summary>
    public KeelOptions ReadFrom(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration[AppConnectionStringKey] is { Length: > 0 } pg) PostgresConnectionString = pg;
        if (configuration["Keel:ClickHouse:Endpoint"] is { Length: > 0 } endpoint)
        {
            ClickHouse = new ClickHouseOptions
            {
                Endpoint = new Uri(endpoint, UriKind.Absolute),
                User = configuration["Keel:ClickHouse:User"] is { Length: > 0 } u ? u : "default",
                Password = configuration["Keel:ClickHouse:Password"],
                Database = configuration["Keel:ClickHouse:Database"] is { Length: > 0 } d ? d : "default",
            };
        }
        if (configuration["Keel:Query:CursorKey"] is { Length: > 0 } key)
        {
            CursorKey = Convert.FromBase64String(key);
            if (CursorKey.Length < 32) throw new InvalidOperationException("Keel:Query:CursorKey must be at least 32 bytes (base64).");
        }
        if (configuration["Keel:Query:MaxTelemetryRowRangeDays"] is { Length: > 0 } days)
            MaxTelemetryRowRange = TimeSpan.FromDays(double.Parse(days, CultureInfo.InvariantCulture));
        if (configuration["Keel:Http:MaxRequestBodyBytes"] is { Length: > 0 } max)
            MaxRequestBodyBytes = long.Parse(max, CultureInfo.InvariantCulture);
        if (configuration["Keel:Telemetry:MaxFutureSkewSeconds"] is { Length: > 0 } skew)
            TelemetryIngest = TelemetryIngest with { MaxFutureSkew = TimeSpan.FromSeconds(int.Parse(skew, CultureInfo.InvariantCulture)) };
        if (configuration["Keel:Telemetry:MaxAgeDays"] is { Length: > 0 } age)
            TelemetryIngest = TelemetryIngest with { MaxAge = TimeSpan.FromDays(int.Parse(age, CultureInfo.InvariantCulture)) };
        if (configuration["Keel:Database:SchemaCheck"] is { Length: > 0 } check)
            SchemaCheck = check.ToLowerInvariant() switch
            {
                "warn" => SchemaCheckMode.Warn,
                "fail" => SchemaCheckMode.Fail,
                "off" => SchemaCheckMode.Off,
                _ => throw new InvalidOperationException("Keel:Database:SchemaCheck must be 'warn', 'fail' or 'off'."),
            };
        if (configuration["Keel:Database:StatementTimeout"] is { Length: > 0 } statementTimeout)
            StatementTimeout = ParseTimeout(statementTimeout);
        if (configuration["Keel:Views:DatabaseLayers"] is { Length: > 0 } dbLayers) DatabaseViewLayers = bool.Parse(dbLayers);
        if (configuration["Keel:Views:AllowUserLayers"] is { Length: > 0 } userLayers) AllowUserViewLayers = bool.Parse(userLayers);
        if (configuration["Keel:Views:LayerCacheSeconds"] is { Length: > 0 } cacheSeconds)
            ViewLayerCacheDuration = TimeSpan.FromSeconds(int.Parse(cacheSeconds, CultureInfo.InvariantCulture));
        ReadAuditOutboxExport(configuration);
        Auth.ReadFrom(configuration.GetSection("Keel:Auth"));
        Live.ReadFrom(configuration.GetSection("Keel:Live"));
        Import.ReadFrom(configuration.GetSection("Keel:Import"));
        Bulk.ReadFrom(configuration.GetSection("Keel:Bulk"));
        Mcp.ReadFrom(configuration.GetSection("Keel:Mcp"));
        Ai.ReadFrom(configuration.GetSection("Keel:Ai"), configuration["ANTHROPIC_API_KEY"]);
        Attachments.ReadFrom(configuration.GetSection("Keel:Attachments"));
        Settings.ReadFrom(configuration.GetSection("Keel:Settings"));
        Users.ReadFrom(configuration.GetSection("Keel:Users"));
        Alarms.ReadFrom(configuration.GetSection("Keel:Alarms"));
        Schedules.ReadFrom(configuration.GetSection("Keel:Schedules"));
        Mail.ReadFrom(configuration.GetSection("Keel:Mail"));
        Dashboards.ReadFrom(configuration.GetSection("Keel:Dashboards"));
        Security.ReadFrom(configuration.GetSection("Keel:Security"));
        Semantic.ReadFrom(configuration.GetSection("Keel:Semantic"));
        return this;
    }

    private void ReadAuditOutboxExport(IConfiguration c)
    {
        static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);
        if (c["Keel:Audit:Mode"] is { Length: > 0 } mode)
            Audit = Audit with
            {
                Mode = mode.ToLowerInvariant() switch
                {
                    "optin" => Runtime.Audit.AuditScope.OptIn,
                    "all" => Runtime.Audit.AuditScope.All,
                    _ => throw new InvalidOperationException("Keel:Audit:Mode must be 'optIn' or 'all'."),
                },
            };
        if (c["Keel:Audit:HistoryForReaders"] is { Length: > 0 } readers) Audit = Audit with { HistoryForReaders = bool.Parse(readers) };
        if (c["Keel:Audit:ReasonHeader"] is { Length: > 0 } header) AuditReasonHeader = header;
        if (c["Keel:Audit:ClickHouse"] is { Length: > 0 } ch) AuditToClickHouse = bool.Parse(ch);
        if (c["Keel:Audit:Actions"] is { Length: > 0 } actions) AuditActions = bool.Parse(actions);
        if (c[DispatcherConnectionStringKey] is { Length: > 0 } dispatcher) DispatcherConnectionString = dispatcher;
        if (c[OwnerConnectionStringKey] is { Length: > 0 } owner) OwnerConnectionString = owner;
        if (c["Keel:Audit:PartitionsAhead"] is { Length: > 0 } ahead) AuditPartitionsAhead = Math.Clamp(Int(ahead), 0, 24);
        if (c["Keel:Audit:PartitionIntervalMinutes"] is { Length: > 0 } interval)
            AuditPartitionInterval = TimeSpan.FromMinutes(Math.Clamp(Int(interval), 0, 60 * 24 * 7));
        if (c["Keel:Outbox:Enabled"] is { Length: > 0 } enabled) OutboxEnabled = bool.Parse(enabled);
        if (c["Keel:Outbox:PollMilliseconds"] is { Length: > 0 } poll) OutboxPollInterval = TimeSpan.FromMilliseconds(Math.Max(10, Int(poll)));
        if (c["Keel:Outbox:BatchSize"] is { Length: > 0 } batch) OutboxBatchSize = Math.Clamp(Int(batch), 1, 1000);
        if (c["Keel:Outbox:MaxAttempts"] is { Length: > 0 } attempts) OutboxMaxAttempts = Math.Max(1, Int(attempts));
        if (c["Keel:Outbox:LeaseSeconds"] is { Length: > 0 } lease) OutboxLease = TimeSpan.FromSeconds(Math.Max(1, Int(lease)));
        if (c["Keel:I18n:DefaultLocale"] is { Length: > 0 } locale)
            DefaultLocale = Runtime.I18n.TranslationCatalog.Normalize(locale) ?? throw new InvalidOperationException("Keel:I18n:DefaultLocale is not a locale (e.g. 'en', 'tr-TR').");
        if (c["Keel:I18n:LocaleClaim"] is { Length: > 0 } localeClaim) LocaleClaim = localeClaim;
        if (c["Keel:I18n:TimeZoneClaim"] is { Length: > 0 } zoneClaim) TimeZoneClaim = zoneClaim;
        if (c["Keel:Files:Root"] is { Length: > 0 } filesRoot) FilesRoot = filesRoot;
        if (c["Keel:Files:HardMaxBytes"] is { Length: > 0 } hardMax) FilesHardMaxBytes = Math.Max(1, long.Parse(hardMax, CultureInfo.InvariantCulture));
        if (c["Keel:Files:MaxBytes"] is { Length: > 0 } maxBytes) FilesMaxBytes = Math.Clamp(long.Parse(maxBytes, CultureInfo.InvariantCulture), 1, FilesHardMaxBytes);
        if (c["Keel:Files:RequireScan"] is { Length: > 0 } requireScan) FilesRequireScan = bool.Parse(requireScan);
        if (c["Keel:Files:PendingTtlHours"] is { Length: > 0 } ttl)
            FilesPendingTtl = TimeSpan.FromHours(Math.Max(0, double.Parse(ttl, CultureInfo.InvariantCulture)));
        if (c["Keel:Files:DetachedGraceHours"] is { Length: > 0 } grace)
            FilesDetachedGrace = TimeSpan.FromHours(Math.Max(0, double.Parse(grace, CultureInfo.InvariantCulture)));
        if (c["Keel:Branding:Enabled"] is { Length: > 0 } branding) BrandingEnabled = bool.Parse(branding);
        if (c["Keel:Branding:MaxImageBytes"] is { Length: > 0 } imageBytes)
            BrandingMaxImageBytes = Math.Clamp(long.Parse(imageBytes, CultureInfo.InvariantCulture), 1, BrandingHardMaxImageBytes);
        if (c["Keel:Export:MaxRows"] is { Length: > 0 } rows) ExportMaxRows = Math.Max(1, Int(rows));
        if (c["Keel:Export:StatementTimeout"] is { Length: > 0 } timeout) ExportStatementTimeout = ParseTimeout(timeout);
        if (c["Keel:Export:IncludeSensitive"] is { Length: > 0 } sensitive) ExportIncludeSensitive = bool.Parse(sensitive);
        if (c["Keel:Numbering:TimeZone"] is { Length: > 0 } zone)
            NumberingTimeZone = Runtime.Time.KeelTimeZones.Find(zone) ?? throw new InvalidOperationException($"Keel:Numbering:TimeZone '{zone}' is not a known time zone id.");
        if (c["Keel:Time:DefaultZone"] is { Length: > 0 } defaultZone)
            DefaultTimeZone = Runtime.Time.KeelTimeZones.Find(defaultZone) ?? throw new InvalidOperationException(
                $"Keel:Time:DefaultZone '{defaultZone}' is not a known time zone id (IANA, e.g. Europe/Berlin; is the OS time zone database installed?).");
        if (c["Keel:Time:RequireTimeZoneData"] is { Length: > 0 } requireTz) RequireTimeZoneData = bool.Parse(requireTz);
    }

    public static KeelOptions FromConfiguration(IConfiguration configuration) => new KeelOptions().ReadFrom(configuration);

    private static TimeSpan ParseTimeout(string text)
    {
        var value = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span) ? span : TimeSpan.MinValue;
        return value >= TimeSpan.Zero
            ? value
            : throw new InvalidOperationException("Keel:Database:StatementTimeout must be a non-negative number of seconds or a TimeSpan (hh:mm:ss).");
    }
}

/// <summary>What the host does when the PostgreSQL schema lacks tables or columns of the compiled model.</summary>
public enum SchemaCheckMode
{
    /// <summary>Log an error at startup and report 503 on <c>/health/ready</c>.</summary>
    Warn,
    /// <summary>Like <see cref="Warn"/>, and stop the host.</summary>
    Fail,
    Off,
}

/// <summary>
/// JWT bearer settings (<c>Keel:Auth:*</c>). Two token sources may be enabled side by side:
/// an OpenID Connect issuer (<see cref="Authority"/>, e.g. Keycloak <c>http://localhost:58080/realms/keel</c>) and, for development,
/// tests and benchmarks only, HS256 tokens signed with <see cref="DevSigningKey"/> and issued by <see cref="DevIssuer"/>
/// (<c>keel dev-token</c>). Requests whose user id or tenant claim is missing or not a GUID are rejected with 401.
/// </summary>
public sealed class KeelAuthOptions
{
    public string? Authority { get; set; }
    /// <summary>Expected <c>aud</c>. Null disables audience validation (not recommended outside development).</summary>
    public string? Audience { get; set; }
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>UTF-8 secret (≥ 32 bytes) for development tokens. Never configure it in production: accepted only in the Development
    /// environment, or with <see cref="AllowDevTokens"/> (never in Production).</summary>
    public string? DevSigningKey { get; set; }

    /// <summary>Explicit opt-in (<c>Keel:Auth:AllowDevTokens</c>) for development tokens outside the Development environment — test and
    /// benchmark hosts only. Production always refuses them.</summary>
    public bool AllowDevTokens { get; set; }
    public string DevIssuer { get; set; } = "keel-dev";

    public string UserIdClaim { get; set; } = "sub";
    public string TenantClaim { get; set; } = "tenant_id";
    public string UserNameClaim { get; set; } = "preferred_username";

    /// <summary>Role sources in order: a plain claim name (<c>roles</c>, one claim per value) or <c>claim.path</c> into a JSON
    /// object claim (Keycloak's <c>realm_access.roles</c>).</summary>
    public IList<string> RoleClaims { get; set; } = ["realm_access.roles", "roles"];

    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromSeconds(30);

    public bool DevTokensEnabled => DevSigningKey is { Length: > 0 };

    public KeelAuthOptions ReadFrom(IConfiguration section)
    {
        if (section["Authority"] is { Length: > 0 } authority) Authority = authority;
        if (section["Audience"] is { Length: > 0 } audience) Audience = audience;
        if (section["RequireHttpsMetadata"] is { Length: > 0 } https) RequireHttpsMetadata = bool.Parse(https);
        if (section["DevSigningKey"] is { Length: > 0 } devKey) DevSigningKey = devKey;
        if (section["DevIssuer"] is { Length: > 0 } devIssuer) DevIssuer = devIssuer;
        if (section["AllowDevTokens"] is { Length: > 0 } allowDev) AllowDevTokens = bool.Parse(allowDev);
        if (section["UserIdClaim"] is { Length: > 0 } userId) UserIdClaim = userId;
        if (section["TenantClaim"] is { Length: > 0 } tenant) TenantClaim = tenant;
        if (section["UserNameClaim"] is { Length: > 0 } userName) UserNameClaim = userName;
        if (section["ClockSkewSeconds"] is { Length: > 0 } skew) ClockSkew = TimeSpan.FromSeconds(int.Parse(skew, CultureInfo.InvariantCulture));
        var roleClaims = section.GetSection("RoleClaims").GetChildren().Select(c => c.Value).OfType<string>().Where(v => v.Length > 0).ToList();
        if (roleClaims.Count > 0) RoleClaims = roleClaims;
        return this;
    }
}

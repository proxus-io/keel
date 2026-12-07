using Keel.AspNetCore.Auth;
using Keel.AspNetCore.Http;
using Keel.AspNetCore.Meta;
using Keel.Metadata;
using Keel.Runtime.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore;

public static partial class KeelServiceCollectionExtensions
{
    /// <summary>
    /// Registers Keel: <see cref="KeelOptions"/> (configuration, then <paramref name="configure"/>), <see cref="KeelRuntime"/>
    /// (<see cref="ModelRegistry"/> from the host's modules, <see cref="SecurityEngine"/> with every module role, PostgreSQL and
    /// ClickHouse executors created on first use), JWT bearer authentication (<see cref="KeelAuthentication"/>), authorization
    /// and the source-generated <see cref="KeelJsonContext"/>. All registrations are factories — no reflection-based activation.
    /// Options are resolved lazily from <see cref="IConfiguration"/>, so test hosts can override settings. Development tokens
    /// (<see cref="KeelAuthOptions.DevSigningKey"/>) are accepted only in the Development environment or with the explicit
    /// <see cref="KeelAuthOptions.AllowDevTokens"/> opt-in, never in Production; when enabled a startup warning is logged.
    /// </summary>
    public static IServiceCollection AddKeel(this IServiceCollection services, Action<KeelOptions>? configure = null)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(sp =>
        {
            var options = KeelOptions.FromConfiguration(sp.GetRequiredService<IConfiguration>());
            configure?.Invoke(options);
            options.Semantic.Validate();
            CheckDevTokens(options.Auth, sp.GetService<IHostEnvironment>(), sp.GetService<ILoggerFactory>());
            return options;
        });
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<KeelOptions>();
            IEnumerable<Keel.Events.IKeelEventHandler> handlers = sp.GetServices<Keel.Events.IKeelEventHandler>();
            if (options.AuditToClickHouse) handlers = handlers.Append(new Events.ClickHouseAuditHandler());
            // File cleanup through the outbox only when a dispatcher will deliver it; otherwise `keel files gc` sweeps.
            if (options.OutboxEnabled && options.DispatcherConnectionString is { Length: > 0 }) handlers = handlers.Append(new Files.FileCleanupHandler());
            if (options.OutboxEnabled && options.DispatcherConnectionString is { Length: > 0 } && options.Import.Enabled)
                handlers = handlers.Append(new Import.ImportCleanupHandler());
            if (options.OutboxEnabled && options.DispatcherConnectionString is { Length: > 0 } && options.Alarms.Enabled
                && Alarms.AlarmEntityHandler.TopicsOf(options.Modules.SelectMany(m => m.Entities)) is { Count: > 0 } alarmTopics)
                handlers = handlers.Append(new Alarms.AlarmEntityHandler(alarmTopics));
            // Scheduled reports: e-mail through the outbox (consumer keel.mail) when the dispatcher will deliver it.
            if (options.OutboxEnabled && options.DispatcherConnectionString is { Length: > 0 } && options.Schedules.Enabled)
                handlers = handlers.Append(new Schedules.MailHandler());
            return new KeelRuntime(options, sp.GetRequiredService<TimeProvider>(), sp.GetService<ILoggerFactory>(), handlers);
        });
        services.AddSingleton<IHostedService>(sp => new Events.OutboxDispatcher(sp.GetRequiredService<KeelRuntime>(), sp,
            sp.GetRequiredService<ILogger<Events.OutboxDispatcher>>()));
        services.AddSingleton<IHostedService>(sp => new Events.AuditPartitionMaintainer(sp.GetRequiredService<KeelRuntime>(),
            sp.GetRequiredService<ILogger<Events.AuditPartitionMaintainer>>()));
        services.AddSingleton<IHostedService>(sp => new Alarms.AlarmEvaluator(sp.GetRequiredService<KeelRuntime>(),
            sp.GetRequiredService<ILogger<Alarms.AlarmEvaluator>>()));
        services.AddSingleton(sp => new Schedules.ScheduleWorker(sp.GetRequiredService<KeelRuntime>(), sp,
            sp.GetRequiredService<ILogger<Schedules.ScheduleWorker>>()));
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<Schedules.ScheduleWorker>());
        services.TryAddSingleton<Schedules.IKeelMailSender>(sp => new Schedules.SmtpMailSender(sp.GetRequiredService<KeelOptions>().Mail));
        services.AddSingleton(sp => sp.GetRequiredService<KeelRuntime>().Live);
        services.AddSingleton(sp => sp.GetRequiredService<KeelRuntime>().BusinessTime);
        services.AddSingleton(sp => new Live.LiveListener(sp.GetRequiredService<KeelRuntime>(), sp.GetRequiredService<ILogger<Live.LiveListener>>()));
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<Live.LiveListener>());
        services.AddSingleton<IHostedService>(sp => new Live.TelemetryLiveService(sp.GetRequiredService<KeelRuntime>(),
            sp.GetRequiredService<ILogger<Live.TelemetryLiveService>>()));
        services.AddSingleton(sp => new KeelSchemaCheck(sp.GetRequiredService<KeelRuntime>(), sp.GetRequiredService<ILogger<KeelSchemaCheck>>()));
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<KeelSchemaCheck>());
        // File storage: replaceable (a host registration of IBlobStore / IFileScanner wins).
        services.TryAddSingleton<Runtime.Files.IBlobStore>(sp => new Files.FileSystemBlobStore(sp.GetRequiredService<KeelOptions>().FilesRoot));
        services.TryAddSingleton<Runtime.Files.IFileScanner>(Runtime.Files.SkipScanner.Instance);
        services.AddSingleton(sp => sp.GetRequiredService<KeelRuntime>().Registry);
        services.AddSingleton(sp => sp.GetRequiredService<KeelRuntime>().Security);
        services.TryAddSingleton<Import.ImportGate>();
        services.TryAddSingleton<Bulk.BulkGate>();
        services.TryAddSingleton(sp => new Mcp.McpRateLimiter(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new Ai.KeelAiRateLimiter(sp.GetRequiredService<TimeProvider>()));
        // Natural-language filters: the Claude Messages API client unless the host registers its own IKeelAiClient (fakes, other gateways).
        services.TryAddSingleton<Runtime.Ai.IKeelAiClient>(sp => Ai.KeelAiClientFactory.Create(sp.GetRequiredService<KeelOptions>().Ai,
            sp.GetService<ILoggerFactory>()));
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, KeelJsonContext.Default));
        KeelAuthentication.Add(services);
        return services;
    }

    /// <summary>Development tokens: never in Production; elsewhere only in Development or with the explicit opt-in; warn when enabled.</summary>
    private static void CheckDevTokens(KeelAuthOptions auth, IHostEnvironment? environment, ILoggerFactory? loggers)
    {
        if (!auth.DevTokensEnabled) return;
        if (environment?.IsProduction() == true)
            throw new InvalidOperationException("Keel:Auth:DevSigningKey must not be configured in the Production environment.");
        if (environment?.IsDevelopment() != true && !auth.AllowDevTokens)
            throw new InvalidOperationException(
                $"Keel:Auth:DevSigningKey is accepted only in the Development environment (current: '{environment?.EnvironmentName ?? "unknown"}'); " +
                "test and benchmark hosts must opt in with Keel:Auth:AllowDevTokens=true.");
        LogDevTokensEnabled(loggers?.CreateLogger("Keel.Auth") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            environment?.EnvironmentName ?? "unknown");
    }

    [LoggerMessage(EventId = 90, Level = LogLevel.Warning,
        Message = "Keel development tokens are ENABLED (Keel:Auth:DevSigningKey, environment {Environment}): anyone holding the key can mint tokens for any user, tenant and role. Never enable them outside development and tests.")]
    private static partial void LogDevTokensEnabled(ILogger logger, string environment);
}

public static class KeelEventServiceCollectionExtensions
{
    /// <summary>
    /// Registers an outbox consumer (explicit, AOT-safe: no assembly scanning). The factory must not resolve <see cref="KeelRuntime"/>
    /// (the runtime is built from the handlers); handlers use their <see cref="Keel.Events.KeelEventContext"/> instead.
    /// </summary>
    public static IServiceCollection AddKeelEventHandler(this IServiceCollection services, Func<IServiceProvider, Keel.Events.IKeelEventHandler> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        services.AddSingleton(factory);
        return services;
    }
}

public static class KeelEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the Keel API under <paramref name="prefix"/> (default <c>/api</c>), all requiring an authenticated caller with valid
    /// user and tenant claims:
    /// <c>GET meta</c>; <c>GET events</c> (SSE change notifications, <see cref="LiveEndpoints"/>); <c>POST data/{entityId}/query</c>; <c>POST data/{entityId}/export?format=csv|xlsx</c>;
    /// <c>GET data/{entityId}/{id}/history</c>; <c>GET data/{entityId}/lookup?search=&amp;take=</c>;
    /// <c>POST data/{entityId}/candidates/{member}</c> (reference candidates under the data source criteria, <see cref="CandidateEndpoints"/>);
    /// <c>GET data/{entityId}/new</c>; <c>GET|PATCH|DELETE data/{entityId}/{id}</c>; <c>POST data/{entityId}</c>;
    /// <c>POST data/{entityId}/{id}/collections/{name}/query|link|unlink</c>; <c>GET data/{entityId}/{id}/files/{member}</c>;
    /// <c>GET|POST data/{entityId}/{id}/attachments</c>, <c>GET|DELETE data/{entityId}/{id}/attachments/{attachmentId}</c> (<see cref="AttachmentEndpoints"/>);
    /// <c>POST files?entity=&amp;member=</c> (raw body upload); <c>GET files/{fileId}</c> (own pending upload); <c>POST actions/{actionId}</c>; <c>POST telemetry/{entityId}</c> (JSON array);
    /// <c>POST telemetry/{entityId}/query</c>; <c>POST telemetry/{entityId}/series</c> (trend buckets); <c>GET views/report</c>; <c>GET|PUT|DELETE views/{viewId}/layers/{layer}</c>;
    /// <c>GET|POST views/{viewId}/variants</c>; <c>PUT|DELETE views/{viewId}/variants/{id}</c>; administrators: <c>POST security/explain</c>,
    /// <c>GET security/matrix</c>, <c>POST security/view-as</c> (<see cref="SecurityEndpoints"/>); <c>GET|PUT|DELETE branding</c> and
    /// <c>GET|PUT|DELETE branding/assets/{slot}</c> (tenant branding, <see cref="BrandingEndpoints"/>); import (<see cref="ImportEndpoints"/>,
    /// <see cref="ImportRunEndpoints"/>): <c>POST data/{entityId}/import</c>, <c>GET data/{entityId}/import/template</c>,
    /// <c>GET|DELETE imports/{importId}</c>, <c>POST imports/{importId}/inspect|preview|commit</c>, <c>GET imports/{importId}/rows|errors</c>; <c>POST data/{entityId}/bulk</c> (bulk edit / delete, <see cref="BulkEndpoints"/>). <c>GET settings</c>, <c>PUT|DELETE settings/user|tenant</c> (layered settings, <see cref="SettingsEndpoints"/>). Alarms (<see cref="Alarms.AlarmEndpoints"/>): <c>GET alarms</c>,
    /// <c>GET alarms/summary</c>, <c>POST alarms/seen</c>, <c>GET alarms/{id}</c>, <c>POST alarms/{id}/ack|shelve|unshelve|comment</c>. <c>POST ai/filter/{entityId}</c>
    /// (natural-language filter suggestion, <see cref="Ai.AiFilterEndpoint"/>; 404 unless <c>Keel:Ai</c> is active). With <c>Keel:Mcp:Enabled</c>
    /// also the MCP server at <c>Keel:Mcp:Path</c> (default <c>/mcp</c>, outside the prefix; <see cref="Mcp.McpEndpoint"/>). Handlers are <see cref="RequestDelegate"/>s (no delegate binding, no RDG interceptors).
    /// </summary>
    public static RouteGroupBuilder MapKeel(this IEndpointRouteBuilder endpoints, string prefix = "/api")
    {
        var api = endpoints.MapGroup(prefix);
        api.RequireAuthorization();
        api.MapGet("/meta", KeelHandler.Wrap("meta", MetaEndpoint.GetAsync));
        api.MapGet("/events", KeelHandler.Wrap("events", LiveEndpoints.StreamAsync));
        api.MapPut("/live/subscriptions", KeelHandler.Wrap("live.subscriptions", Live.TelemetrySubscriptions.PutAsync));
        api.MapPost("/data/{entityId}/query", KeelHandler.Wrap("query", DataEndpoints.QueryAsync));
        api.MapPost("/data/{entityId}/export", KeelHandler.Wrap("export", ExportEndpoints.ExportAsync));
        api.MapGet("/data/{entityId}/lookup", KeelHandler.Wrap("lookup", DataEndpoints.LookupAsync));
        api.MapPost("/data/{entityId}/candidates/{member}", KeelHandler.Wrap("candidates", CandidateEndpoints.QueryAsync));
        api.MapGet("/data/{entityId}/new", KeelHandler.Wrap("new", ObjectEndpoints.NewAsync));
        api.MapGet("/data/{entityId}/{id}", KeelHandler.Wrap("get", ObjectEndpoints.GetAsync));
        api.MapGet("/data/{entityId}/{id}/history", KeelHandler.Wrap("history", HistoryEndpoints.GetAsync));
        api.MapPost("/data/{entityId}", KeelHandler.Wrap("create", ObjectEndpoints.CreateAsync));
        api.MapMethods("/data/{entityId}/{id}", [HttpMethods.Patch], KeelHandler.Wrap("update", ObjectEndpoints.PatchAsync));
        api.MapDelete("/data/{entityId}/{id}", KeelHandler.Wrap("delete", ObjectEndpoints.DeleteAsync));
        api.MapPost("/data/{entityId}/{id}/collections/{name}/query", KeelHandler.Wrap("collection.query", CollectionEndpoints.QueryAsync));
        api.MapPost("/data/{entityId}/{id}/collections/{name}/link", KeelHandler.Wrap("collection.link", CollectionEndpoints.LinkAsync));
        api.MapPost("/data/{entityId}/{id}/collections/{name}/unlink", KeelHandler.Wrap("collection.unlink", CollectionEndpoints.UnlinkAsync));
        api.MapGet("/data/{entityId}/{id}/files/{member}", KeelHandler.Wrap("file.download", FileEndpoints.DownloadAsync));
        api.MapGet("/data/{entityId}/{id}/attachments", KeelHandler.Wrap("attachment.list", AttachmentEndpoints.ListAsync));
        api.MapPost("/data/{entityId}/{id}/attachments", KeelHandler.Wrap("attachment.upload", AttachmentEndpoints.UploadAsync));
        api.MapGet("/data/{entityId}/{id}/attachments/{attachmentId}", KeelHandler.Wrap("attachment.download", AttachmentEndpoints.DownloadAsync));
        api.MapDelete("/data/{entityId}/{id}/attachments/{attachmentId}", KeelHandler.Wrap("attachment.delete", AttachmentEndpoints.DeleteAsync));
        api.MapPost("/files", KeelHandler.Wrap("file.upload", FileEndpoints.UploadAsync));
        api.MapGet("/files/{fileId}", KeelHandler.Wrap("file.pending", FileEndpoints.PendingAsync));
        api.MapPost("/actions/{actionId}", KeelHandler.Wrap("action", ActionEndpoints.RunAsync));
        api.MapPost("/telemetry/{entityId}", KeelHandler.Wrap("telemetry.ingest", TelemetryEndpoints.IngestAsync));
        api.MapPost("/telemetry/{entityId}/query", KeelHandler.Wrap("telemetry.query", TelemetryEndpoints.QueryAsync));
        api.MapPost("/telemetry/{entityId}/series", KeelHandler.Wrap("telemetry.series", TrendEndpoints.SeriesAsync));
        api.MapGet("/views/report", KeelHandler.Wrap("views.report", ViewEndpoints.ReportAsync));
        api.MapGet("/views/{viewId}/layers/{layer}", KeelHandler.Wrap("views.layer.get", ViewEndpoints.GetLayerAsync));
        api.MapPut("/views/{viewId}/layers/{layer}", KeelHandler.Wrap("views.layer.put", ViewEndpoints.PutLayerAsync));
        api.MapDelete("/views/{viewId}/layers/{layer}", KeelHandler.Wrap("views.layer.delete", ViewEndpoints.DeleteLayerAsync));
        api.MapGet("/views/{viewId}/variants", KeelHandler.Wrap("views.variants", VariantEndpoints.ListAsync));
        api.MapPost("/views/{viewId}/variants", KeelHandler.Wrap("views.variant.create", VariantEndpoints.CreateAsync));
        api.MapPut("/views/{viewId}/variants/{id}", KeelHandler.Wrap("views.variant.update", VariantEndpoints.UpdateAsync));
        api.MapDelete("/views/{viewId}/variants/{id}", KeelHandler.Wrap("views.variant.delete", VariantEndpoints.DeleteAsync));
        api.MapPost("/security/explain", KeelHandler.Wrap("security.explain", SecurityEndpoints.ExplainAsync));
        api.MapGet("/security/matrix", KeelHandler.Wrap("security.matrix", SecurityEndpoints.MatrixAsync));
        api.MapPost("/security/view-as", KeelHandler.Wrap("security.viewAs", SecurityEndpoints.ViewAsAsync));
        api.MapGet("/branding", KeelHandler.Wrap("branding", BrandingEndpoints.GetAsync));
        api.MapPut("/branding", KeelHandler.Wrap("branding.put", BrandingEndpoints.PutAsync));
        api.MapDelete("/branding", KeelHandler.Wrap("branding.reset", BrandingEndpoints.DeleteAsync));
        api.MapGet("/branding/assets/{slot}", KeelHandler.Wrap("branding.asset", BrandingEndpoints.GetImageAsync));
        api.MapPut("/branding/assets/{slot}", KeelHandler.Wrap("branding.asset.put", BrandingEndpoints.PutImageAsync));
        api.MapDelete("/branding/assets/{slot}", KeelHandler.Wrap("branding.asset.delete", BrandingEndpoints.DeleteImageAsync));
        api.MapPost("/data/{entityId}/import", KeelHandler.Wrap("import.upload", ImportEndpoints.UploadAsync));
        api.MapGet("/data/{entityId}/import/template", KeelHandler.Wrap("import.template", ImportEndpoints.TemplateAsync));
        api.MapGet("/imports/{importId}", KeelHandler.Wrap("import.get", ImportEndpoints.GetAsync));
        api.MapDelete("/imports/{importId}", KeelHandler.Wrap("import.delete", ImportEndpoints.DeleteAsync));
        api.MapPost("/imports/{importId}/inspect", KeelHandler.Wrap("import.inspect", ImportEndpoints.InspectAsync));
        api.MapPost("/imports/{importId}/preview", KeelHandler.Wrap("import.preview", ImportRunEndpoints.PreviewAsync));
        api.MapPost("/imports/{importId}/commit", KeelHandler.Wrap("import.commit", ImportRunEndpoints.CommitAsync));
        api.MapGet("/imports/{importId}/rows", KeelHandler.Wrap("import.rows", ImportRunEndpoints.RowsAsync));
        api.MapGet("/imports/{importId}/errors", KeelHandler.Wrap("import.errors", ImportRunEndpoints.ErrorsAsync));
        api.MapPost("/data/{entityId}/bulk", KeelHandler.Wrap("bulk", BulkEndpoints.RunAsync));
        api.MapGet("/data/{entityId}/{id}/ancestors", KeelHandler.Wrap("tree.ancestors", TreeEndpoints.AncestorsAsync));
        api.MapGet("/semantic/context", KeelHandler.Wrap("semantic.context", Semantic.SemanticEndpoints.ContextAsync)); // JSON-LD (Keel:Semantic)
        api.MapPost("/graph/neighbors", KeelHandler.Wrap("graph.neighbors", GraphEndpoints.NeighborsAsync));
        api.MapPost("/graph/expand", KeelHandler.Wrap("graph.expand", GraphEndpoints.ExpandAsync));
        api.MapPost("/graph/path", KeelHandler.Wrap("graph.path", GraphEndpoints.PathAsync));
        api.MapPost("/data/{entityId}/{id}/series/query", KeelHandler.Wrap("series.query", SeriesEndpoints.QueryAsync)); // [TimeSeries]
        api.MapPost("/series/latest", KeelHandler.Wrap("series.latest", SeriesEndpoints.LatestAsync));
        api.MapPost("/dashboards/query", KeelHandler.Wrap("dashboards.query", Dashboards.DashboardQueryEndpoints.QueryAsync)); // runtime dashboards: widget queries as the viewer
        api.MapGet("/settings", KeelHandler.Wrap("settings", SettingsEndpoints.GetAsync));
        api.MapPut("/settings/user", KeelHandler.Wrap("settings.user.put", SettingsEndpoints.PutUserAsync));
        api.MapDelete("/settings/user", KeelHandler.Wrap("settings.user.reset", SettingsEndpoints.DeleteUserAsync));
        api.MapPut("/settings/tenant", KeelHandler.Wrap("settings.tenant.put", SettingsEndpoints.PutTenantAsync));
        api.MapDelete("/settings/tenant", KeelHandler.Wrap("settings.tenant.reset", SettingsEndpoints.DeleteTenantAsync));
        // data/{entity}/{id}/business-time, calendars[/{name}|{id}] (work calendars): only for models that declare a business zone.
        if (endpoints.ServiceProvider.GetService<ModelRegistry>()?.Entities.Any(e => e.BusinessZone is not null) == true)
            BusinessTimeEndpoints.Map(api);
        ObjectSetEndpoints.Map(api); // object-sets[/{name}[/rows|count]], object-sets/{id} (named, secured per caller)
        UserEndpoints.Map(api); // me, users, users/lookup, tenants (Keel:Users)
        Schedules.ScheduleEndpoints.Map(api); // schedules[/info|next-runs|{id}[/run|pause|resume]], notifications[/read|{id}] (Keel:Schedules)
        Dashboards.DashboardEndpoints.Map(api); // dashboards[/{id}[/versions[/{v}]|restore/{v}|duplicate]|from-code/{code}] (Keel:Dashboards)
        Alarms.AlarmEndpoints.Map(api); // alarms, alarms/summary|seen, alarms/{id}[/ack|shelve|unshelve|comment] (Keel:Alarms)
        api.MapPost("/ai/filter/{entityId}", KeelHandler.Wrap("ai.filter", Ai.AiFilterEndpoint.FilterAsync)); // 404 unless Keel:Ai is active
        // MCP server (Keel:Mcp:Enabled, off by default) at its own path outside the prefix, same bearer authentication.
        if (endpoints.ServiceProvider.GetService<KeelOptions>()?.Mcp is { Enabled: true } mcp)
            endpoints.MapMethods(mcp.Path, [HttpMethods.Post, HttpMethods.Get, HttpMethods.Delete], KeelHandler.Wrap("mcp", Mcp.McpEndpoint.HandleAsync))
                .RequireAuthorization();
        return api;
    }

    /// <summary>
    /// Anonymous probes: liveness <paramref name="pattern"/> (<c>{"status":"ok"}</c>) and readiness <c>{pattern}/ready</c>, which
    /// answers 503 <c>{"status":"schema-mismatch"}</c> while the PostgreSQL schema lacks tables or columns of the compiled model
    /// (<see cref="KeelSchemaCheck"/>; details are logged, never returned) and 503 <c>{"status":"unavailable"}</c> while the database
    /// cannot be reached.
    /// </summary>
    public static IEndpointConventionBuilder MapKeelHealth(this IEndpointRouteBuilder endpoints, string pattern = "/health")
    {
        endpoints.MapGet(pattern.TrimEnd('/') + "/ready", static async http =>
        {
            var result = await http.RequestServices.GetRequiredService<KeelSchemaCheck>().GetAsync(http.RequestAborted);
            var status = result.State switch
            {
                SchemaCheckState.Mismatch => "schema-mismatch",
                SchemaCheckState.Unavailable => "unavailable",
                _ => "ok",
            };
            await WriteStatus(http, status, status == "ok" ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        }).AllowAnonymous();
        return endpoints.MapGet(pattern, static http => WriteStatus(http, "ok", StatusCodes.Status200OK)).AllowAnonymous();
    }

    private static Task WriteStatus(HttpContext http, string status, int code)
    {
        http.Response.StatusCode = code;
        http.Response.ContentType = "application/json; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        return System.Text.Json.JsonSerializer.SerializeAsync(http.Response.Body, new HealthStatus(status),
            KeelJsonContext.Default.HealthStatus, http.RequestAborted);
    }
}

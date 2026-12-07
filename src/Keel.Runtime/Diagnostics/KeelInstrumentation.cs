using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Keel.Runtime.Diagnostics;

/// <summary>
/// The framework's tracing and metrics sources (<see cref="System.Diagnostics"/> only: AOT-safe, no OpenTelemetry dependency). Hosts
/// export them with any listener, e.g. OpenTelemetry's <c>AddSource("Keel")</c> / <c>AddMeter("Keel")</c>.
/// <para>Spans (<see cref="Source"/>): <c>keel {operation}</c> per API call (<c>keel.operation</c>, <c>keel.entity</c> or
/// <c>keel.action</c>), <c>{verb}</c> per SQL statement (<c>db.system</c>=<c>postgresql</c>|<c>clickhouse</c>,
/// <c>db.operation.name</c>, <c>db.response.returned_rows</c>), <c>keel session.commit</c>, <c>keel action</c> and
/// <c>keel telemetry.ingest</c>.</para>
/// <para>Metrics (<see cref="Meter"/>): <c>keel.request.duration</c> (s), <c>keel.query.rows</c>, <c>keel.db.duration</c> (s),
/// <c>keel.session.commit.duration</c> (s), <c>keel.telemetry.ingest.rows</c>, <c>keel.logic.saved_failures</c>,
/// <c>keel.live.connections|events|dropped|notify_bytes</c>.</para>
/// <para>Privacy: no span or metric carries parameter values, request bodies, object keys, user names or exception messages; SQL text
/// is not attached either (only its verb). Entity and action tags are model ids, recorded only after they resolved to the model
/// (unknown ids from URLs never become tag values).</para>
/// </summary>
public static class KeelInstrumentation
{
    public const string Name = "Keel";

    public const string OperationTag = "keel.operation";
    public const string EntityTag = "keel.entity";
    public const string ActionTag = "keel.action";
    public const string DbSystemTag = "db.system";
    public const string DbOperationTag = "db.operation.name";
    public const string ReturnedRowsTag = "db.response.returned_rows";
    public const string StatusCodeTag = "http.response.status_code";
    public const string ErrorTypeTag = "error.type";

    public static readonly ActivitySource Source = new(Name);
    public static readonly Meter Meter = new(Name);

    public static readonly Histogram<double> RequestDuration =
        Meter.CreateHistogram<double>("keel.request.duration", "s", "Duration of Keel API calls (keel.operation, keel.entity, http.response.status_code).");
    public static readonly Histogram<long> QueryRows =
        Meter.CreateHistogram<long>("keel.query.rows", "{row}", "Rows or groups returned by a Keel list query (keel.entity, db.system).");
    public static readonly Histogram<double> DbDuration =
        Meter.CreateHistogram<double>("keel.db.duration", "s", "Duration of Keel database statements (db.system, db.operation.name).");
    public static readonly Histogram<double> CommitDuration =
        Meter.CreateHistogram<double>("keel.session.commit.duration", "s", "Duration of KeelSession commits (error.type on failure).");
    public static readonly Counter<long> IngestRows =
        Meter.CreateCounter<long>("keel.telemetry.ingest.rows", "{row}", "Telemetry rows accepted for ingest (keel.entity).");
    public static readonly Counter<long> OutboxDelivered =
        Meter.CreateCounter<long>("keel.outbox.delivered", "{event}", "Outbox events delivered (keel.outbox.consumer).");
    public static readonly Counter<long> OutboxFailed =
        Meter.CreateCounter<long>("keel.outbox.failed", "{event}", "Outbox deliveries that failed and will be retried (keel.outbox.consumer).");
    public static readonly Counter<long> OutboxDead =
        Meter.CreateCounter<long>("keel.outbox.dead", "{event}", "Outbox events dead-lettered after the last attempt (keel.outbox.consumer).");
    public static readonly Histogram<double> OutboxLag =
        Meter.CreateHistogram<double>("keel.outbox.lag", "s", "Time from commit to successful delivery of outbox events (keel.outbox.consumer).");
    public static readonly Histogram<long> ExportRows =
        Meter.CreateHistogram<long>("keel.export.rows", "{row}", "Rows written by exports (keel.entity, keel.export.format).");
    public const string ConsumerTag = "keel.outbox.consumer";
    public static readonly Counter<long> StateTransitions =
        Meter.CreateCounter<long>("keel.state.transitions", "{object}", "Objects moved by committed state machine transitions (keel.state.machine, keel.state.transition).");
    public const string TransitionTag = "keel.transition";
    public static readonly UpDownCounter<long> LiveConnections =
        Meter.CreateUpDownCounter<long>("keel.live.connections", "{connection}", "Open real-time event streams (GET /api/events) on this node.");
    public static readonly Counter<long> LiveEvents =
        Meter.CreateCounter<long>("keel.live.events", "{event}", "Change events queued to real-time subscribers.");
    public static readonly Counter<long> LiveDropped =
        Meter.CreateCounter<long>("keel.live.dropped", "{event}", "Change events dropped for slow subscribers (they get a reset instead).");
    public static readonly Histogram<long> LiveNotifyBytes =
        Meter.CreateHistogram<long>("keel.live.notify_bytes", "By", "Size of the PostgreSQL NOTIFY payloads written by commits.");
    public static readonly Counter<long> SavedFailures =
        Meter.CreateCounter<long>("keel.logic.saved_failures", "{failure}", "OnSaved hooks that failed after the commit (keel.entity).");
    public static readonly Counter<long> ImportRows =
        Meter.CreateCounter<long>("keel.import.rows", "{row}", "Rows processed by CSV/XLSX imports (keel.entity, keel.import.outcome, keel.import.phase).");
    public static readonly Histogram<double> ImportDuration =
        Meter.CreateHistogram<double>("keel.import.duration", "s", "Duration of import previews and commits (keel.import.phase).");

    /// <summary>A span for one database statement (<see cref="ActivityKind.Client"/>); null when nobody listens.</summary>
    public static Activity? StartStatement(string system, string sql)
    {
        var verb = Verb(sql);
        var activity = Source.StartActivity(verb, ActivityKind.Client);
        if (activity is null) return null;
        activity.SetTag(DbSystemTag, system);
        activity.SetTag(DbOperationTag, verb);
        return activity;
    }

    /// <summary>Ends a statement span and records <c>keel.db.duration</c>.</summary>
    public static void EndStatement(Activity? activity, string system, string sql, long startTimestamp, int? rows = null, Exception? error = null)
    {
        if (rows is { } n) activity?.SetTag(ReturnedRowsTag, n);
        if (error is not null) Fail(activity, error);
        activity?.Dispose();
        if (DbDuration.Enabled)
            DbDuration.Record(Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds,
                new KeyValuePair<string, object?>(DbSystemTag, system), new KeyValuePair<string, object?>(DbOperationTag, Verb(sql)));
    }

    /// <summary>Marks a span as failed with a low-cardinality <c>error.type</c> (never the exception message).</summary>
    public static void Fail(Activity? activity, Exception error)
    {
        if (activity is null) return;
        var type = ErrorType(error);
        activity.SetTag(ErrorTypeTag, type);
        activity.SetStatus(ActivityStatusCode.Error, type);
    }

    /// <summary><c>keel_{status}</c> for client-facing Keel errors, <c>cancelled</c>, else <c>_OTHER</c> (OpenTelemetry convention).</summary>
    public static string ErrorType(Exception error) => error switch
    {
        KeelException k => k.StatusCode switch
        {
            400 => "keel_400", 403 => "keel_403", 404 => "keel_404", 409 => "keel_409", 503 => "keel_503",
            _ => "keel_error",
        },
        OperationCanceledException => "cancelled",
        _ => "_OTHER",
    };

    /// <summary>The statement's leading keyword (SELECT, INSERT, UPDATE, DELETE, WITH, ...) — never any part of its arguments.</summary>
    public static string Verb(string sql)
    {
        var span = sql.AsSpan().TrimStart();
        var end = 0;
        while (end < span.Length && end < 16 && char.IsAsciiLetter(span[end])) end++;
        return span[..end] switch
        {
            var s when s.Equals("SELECT", StringComparison.OrdinalIgnoreCase) => "SELECT",
            var s when s.Equals("INSERT", StringComparison.OrdinalIgnoreCase) => "INSERT",
            var s when s.Equals("UPDATE", StringComparison.OrdinalIgnoreCase) => "UPDATE",
            var s when s.Equals("DELETE", StringComparison.OrdinalIgnoreCase) => "DELETE",
            var s when s.Equals("WITH", StringComparison.OrdinalIgnoreCase) => "WITH",
            _ => "SQL",
        };
    }
}

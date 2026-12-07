using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Diagnostics;
using Keel.Runtime;
using Keel.Runtime.Data;
using Keel.Runtime.Query;
using Keel.Runtime.BusinessTime;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;

namespace Keel.Data.ClickHouse;

/// <summary>
/// Generic ingestion of a JSON array of telemetry objects (the <c>POST /api/telemetry/{entityId}</c> body): every object is
/// validated by <see cref="EntityBodyReader"/> (create mode: permissions, types, ranges, required members) and encoded as
/// RowBinary for the caller's tenant; the whole array is inserted as one block with one deduplication token.
/// Time values must lie inside the server window of <see cref="TelemetryIngestLimits"/> (400 otherwise): the table is partitioned
/// by month and shared by every tenant, so unbounded timestamps would let one caller create arbitrarily many partitions.
/// </summary>
public static class TelemetryIngest
{
    public const int MaxRows = 10_000;

    /// <summary>Parses and encodes the body. Returns the number of rows; the block is written to <paramref name="output"/>.
    /// Member columns only (<see cref="RowBinarySink.Columns"/>): business-time columns keep their defaults (underived).</summary>
    public static int Encode(ReadOnlySpan<byte> utf8Json, EntityDescriptor entity, EntityPermissions permissions, CriteriaContext context,
        IBufferWriter<byte> output, TelemetryIngestLimits? limits = null) =>
        Write(Parse(utf8Json, entity, permissions, context, limits), entity, context.TenantId, null, output);

    /// <summary>Validates the body into typed rows (see the class remarks).</summary>
    internal static List<TypedValue[]> Parse(ReadOnlySpan<byte> utf8Json, EntityDescriptor entity, EntityPermissions permissions,
        CriteriaContext context, TelemetryIngestLimits? limits)
    {
        if (entity.Kind != EntityKind.Telemetry)
            throw new KeelQueryException($"'{entity.Caption}' is not a telemetry entity.");
        // SecurityEngine rejects object rules on telemetry, so ingested rows never need an object-scope check; fail closed if a
        // permission source ever produced one anyway.
        if (permissions.ReadPredicate is not Keel.Criteria.ConstantNode || permissions.WritePredicate is not Keel.Criteria.ConstantNode)
            throw new InvalidOperationException($"Object-level permissions on telemetry '{entity.Id}' are not supported.");
        var (earliest, latest) = (limits ?? TelemetryIngestLimits.Default).Window(entity, context.NowUtc);
        var maxPartitions = (limits ?? TelemetryIngestLimits.Default).MaxPartitionsPerRequest;
        var partitions = new HashSet<int>();
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = 64 });
        var rows = new List<TypedValue[]>();
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
                throw new KeelQueryException("The body must be a JSON array of objects.");
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (rows.Count >= MaxRows)
                    throw new KeelQueryException($"At most {MaxRows} rows can be ingested per request.");
                if (reader.TokenType != JsonTokenType.StartObject)
                    throw new KeelQueryException("The body must be a JSON array of objects.");
                var body = EntityBodyReader.Read(ref reader, entity, permissions, BodyMode.Create);
                var values = body.ToTypedValues();
                var time = values[entity.TimeIndex];
                if (!time.IsNull)
                {
                    var at = time.AsDateTime;
                    if (at < earliest || at > latest)
                        throw new KeelQueryException(
                            $"Row {rows.Count + 1}: '{entity.Members[entity.TimeIndex].Name}' must be between {Iso(earliest)} and {Iso(latest)}.");
                    if (partitions.Add(at.Year * 100 + at.Month) && partitions.Count > maxPartitions)
                        throw new KeelQueryException($"At most {maxPartitions} distinct months can be ingested per request.");
                }
                foreach (var m in entity.Members)
                    if (!body.Present[m.Index] && !m.IsNullable)
                        throw new KeelQueryException($"Field '{m.Name}' is required.");
                rows.Add(values);
            }
            if (reader.TokenType != JsonTokenType.EndArray || reader.Read())
                throw new KeelQueryException("The body must be a single JSON array.");
        }
        catch (JsonException ex)
        {
            throw new KeelQueryException("Malformed JSON body.", ex);
        }
        return rows;
    }

    /// <summary>Encodes typed rows; with <paramref name="stamps"/> each row is followed by its derived business-time columns
    /// (<see cref="TelemetryBusinessTime.Columns"/>).</summary>
    internal static int Write(List<TypedValue[]> rows, EntityDescriptor entity, Guid tenant, IReadOnlyDictionary<Guid, BusinessStamp>? stamps,
        IBufferWriter<byte> output)
    {
        var sink = new RowBinarySink(entity, output);
        var scope = stamps is null ? -1 : TelemetryBusinessTime.ScopeIndex(entity);
        try
        {
            foreach (var values in rows)
            {
                sink.BeginRow(tenant);
                foreach (var m in entity.Members) sink.Write(m.Index, values[m.Index]);
                sink.EndRow();
                if (stamps is null) continue;
                var id = scope < 0 || values[scope].IsNull ? Guid.Empty : values[scope].AsGuid;
                var time = values[entity.TimeIndex];
                TelemetryBusinessTime.WriteDerived(output, stamps.GetValueOrDefault(id), time.IsNull ? null : time.AsDateTime);
            }
        }
        catch (ArgumentException ex) // e.g. more decimal places than the column scale
        {
            throw new KeelQueryException(ex.Message, ex);
        }
        return sink.Rows;
    }

    private static string Iso(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The ClickHouse deduplication token of an insert: random without <paramref name="idempotencyKey"/>; otherwise bound to the tenant,
    /// the user and the entity (<c>tenant:user:entity-hash:key-hash</c>), so a key only ever deduplicates the same caller's retries — another
    /// user of the tenant cannot pre-poison a key and make a later legitimate batch disappear.
    /// </summary>
    public static string DeduplicationToken(EntityDescriptor entity, CriteriaContext context, string? idempotencyKey)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(context);
        if (idempotencyKey is null) return Guid.CreateVersion7().ToString("N");
        static string Hash(string value) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        return context.TenantId.ToString("N") + ":" + context.UserId.ToString("N") + ":" + Hash(entity.Id)[..16] + ":" + Hash(idempotencyKey);
    }

    /// <summary>Validates, encodes and inserts the body; returns the row count. <paramref name="idempotencyKey"/> (e.g. a client
    /// request id) becomes the deduplication token (<see cref="DeduplicationToken"/>) so a retried request is stored once.</summary>
    /// <para>With <paramref name="businessTime"/> and an entity with a business zone, each row also stores its zone, calendar, production
    /// date and shift (<see cref="TelemetryBusinessTime"/>), resolved once per distinct scope object.</para>
    /// <para><paramref name="accepted"/> (live telemetry) receives the validated rows (member values by index) after a successful insert;
    /// it must not block.</para>
    public static async Task<int> IngestAsync(ClickHouseClient client, ReadOnlyMemory<byte> utf8Json, EntityDescriptor entity,
        EntityPermissions permissions, CriteriaContext context, string? idempotencyKey = null, CancellationToken cancellationToken = default,
        TelemetryIngestLimits? limits = null, BusinessStampResolver? businessTime = null, Action<List<TypedValue[]>>? accepted = null)
    {
        using var activity = KeelInstrumentation.Source.StartActivity("keel telemetry.ingest");
        activity?.SetTag(KeelInstrumentation.EntityTag, entity.Id);
        var buffer = new ArrayBufferWriter<byte>(Math.Max(1024, utf8Json.Length));
        int rows;
        IEnumerable<string> columns;
        List<TypedValue[]> parsed;
        try
        {
            parsed = Parse(utf8Json.Span, entity, permissions, context, limits);
            IReadOnlyDictionary<Guid, BusinessStamp>? stamps = null;
            if (businessTime is not null && entity.BusinessZone is not null && parsed.Count > 0)
                stamps = await businessTime(TelemetryBusinessTime.ScopeIds(entity, parsed), cancellationToken);
            rows = Write(parsed, entity, context.TenantId, stamps, buffer);
            columns = stamps is null ? RowBinarySink.Columns(entity) : TelemetryBusinessTime.Columns(entity);
        }
        catch (Exception ex)
        {
            KeelInstrumentation.Fail(activity, ex);
            throw;
        }
        activity?.SetTag("keel.telemetry.rows", rows);
        if (rows == 0) return 0;
        var token = DeduplicationToken(entity, context, idempotencyKey);
        try
        {
            await client.InsertRowBinaryAsync(ClickHouseDdl.TableName(entity), columns, buffer.WrittenMemory, token,
                cancellationToken);
        }
        catch (Exception ex)
        {
            KeelInstrumentation.Fail(activity, ex);
            throw;
        }
        KeelInstrumentation.IngestRows.Add(rows, new KeyValuePair<string, object?>(KeelInstrumentation.EntityTag, entity.Id));
        accepted?.Invoke(parsed);
        return rows;
    }
}

/// <summary>
/// Server-side bounds of ingested telemetry times: <c>[now − MaxAge, now + MaxFutureSkew]</c>, always inside ClickHouse
/// <c>DateTime64(3)</c>'s range (1900-01-01 .. 2299-12-31), and at most <see cref="MaxPartitionsPerRequest"/> distinct months
/// (partitions) per request — well below ClickHouse's <c>max_partitions_per_insert_block</c> (100).
/// </summary>
public sealed record TelemetryIngestLimits
{
    public static readonly TelemetryIngestLimits Default = new();
    /// <summary>Oldest accepted age when the entity has no TTL.</summary>
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(400);
    private static readonly DateTimeOffset MinStorable = new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MaxStorable = new(2299, 12, 31, 23, 59, 59, TimeSpan.Zero);

    /// <summary>How far ahead of the server clock a reading may be (device clock skew). Default 15 minutes.</summary>
    public TimeSpan MaxFutureSkew { get; init; } = TimeSpan.FromMinutes(15);
    /// <summary>Oldest accepted reading. Null ⇒ the entity's TTL (rows older than it would be dropped anyway), or
    /// <see cref="DefaultMaxAge"/> when the entity has none.</summary>
    public TimeSpan? MaxAge { get; init; }
    public int MaxPartitionsPerRequest { get; init; } = 24;

    /// <summary>The accepted [earliest, latest] time window at <paramref name="now"/>.</summary>
    public (DateTimeOffset Earliest, DateTimeOffset Latest) Window(EntityDescriptor entity, DateTimeOffset now)
    {
        var age = MaxAge ?? (entity.TtlDays > 0 ? TimeSpan.FromDays(entity.TtlDays) : DefaultMaxAge);
        var earliest = age >= now - MinStorable ? MinStorable : now - age;
        var latest = MaxFutureSkew >= MaxStorable - now ? MaxStorable : now + MaxFutureSkew;
        return (earliest, latest);
    }
}

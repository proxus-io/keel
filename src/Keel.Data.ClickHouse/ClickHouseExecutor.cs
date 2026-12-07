using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Diagnostics;
using Keel.Query;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;

namespace Keel.Data.ClickHouse;

/// <summary>
/// Executes statements compiled by a ClickHouse <see cref="SqlCompiler"/> and streams the response
/// (<c>JSONCompactEachRowWithNamesAndTypes</c>, unquoted 64-bit integers and decimals, ISO date-times) line by line into
/// the same JSON shapes as the PostgreSQL executor. Every statement must carry the context's tenant as <c>p1</c>, and is sent with
/// the <see cref="ClickHouseTenantPolicy.SettingName"/> setting for the restricted user's row policies.
/// </summary>
public sealed partial class ClickHouseExecutor
{
    private const int FlushThreshold = 32 * 1024;

    /// <summary>Output settings of every query.</summary>
    public static readonly IReadOnlyDictionary<string, string> QuerySettings = new Dictionary<string, string>
    {
        ["default_format"] = "JSONCompactEachRowWithNamesAndTypes",
        ["output_format_json_quote_64bit_integers"] = "0",
        ["output_format_json_quote_decimals"] = "0",
        ["date_time_output_format"] = "iso",
        ["readonly"] = "2",
    };

    public ClickHouseExecutor(ClickHouseClient client, SqlCompiler compiler)
    {
        if (compiler.Dialect is not ClickHouseDialect)
            throw new ArgumentException("The compiler must use the ClickHouse dialect.", nameof(compiler));
        Client = client;
        Compiler = compiler;
    }

    public ClickHouseClient Client { get; }
    public SqlCompiler Compiler { get; }

    /// <summary>Compiles and streams a telemetry list query (rows, or groups when grouping/aggregates are requested).</summary>
    public async Task QueryAsync(EntityDescriptor entity, QueryRequest request, EntityPermissions permissions, CriteriaContext context,
        Utf8JsonWriter writer, CancellationToken cancellationToken = default)
    {
        if (request.GroupBy is not null || request.Aggregates.Count > 0)
            await WriteGroupsAsync(Compiler.BuildGroups(entity, request, permissions, context), context, writer, cancellationToken);
        else
        {
            var (count, _) = await WriteRowsAsync(Compiler.BuildRows(entity, request, permissions, context), context, writer, cancellationToken);
            if (KeelInstrumentation.QueryRows.Enabled)
                KeelInstrumentation.QueryRows.Record(count, new(KeelInstrumentation.EntityTag, entity.Id), new(KeelInstrumentation.DbSystemTag, Db));
        }
    }

    /// <summary>Streams <c>{"rows":[..],"next":..}</c>.</summary>
    public async Task<(int Count, string? Next)> WriteRowsAsync(SqlCommandSpec spec, CriteriaContext context, Utf8JsonWriter writer,
        CancellationToken cancellationToken = default)
    {
        var page = new RowPageWriter(spec, writer);
        await ReadAsync(spec, context, async row =>
        {
            if (!page.Add(row.Span)) return false;
            if (writer.BytesPending > FlushThreshold) await writer.FlushAsync(cancellationToken);
            return true;
        }, cancellationToken);
        var next = page.Complete();
        return (page.Count, next);
    }

    /// <summary>Streams <c>{"groups":[..],"truncated":bool}</c>.</summary>
    public async Task<bool> WriteGroupsAsync(SqlCommandSpec spec, CriteriaContext context, Utf8JsonWriter writer,
        CancellationToken cancellationToken = default)
    {
        var groups = new GroupResultWriter(spec, writer);
        await ReadAsync(spec, context, row => ValueTask.FromResult(groups.Add(row.Span)), cancellationToken);
        return groups.Complete();
    }

    /// <summary>Reads every row as typed values (server-side use and tests).</summary>
    public async Task<List<TypedValue[]>> ReadRowsAsync(SqlCommandSpec spec, CriteriaContext context, CancellationToken cancellationToken = default)
    {
        var rows = new List<TypedValue[]>();
        await ReadAsync(spec, context, row =>
        {
            rows.Add(row.ToArray());
            return ValueTask.FromResult(true);
        }, cancellationToken);
        return rows;
    }

    /// <summary>Runs the statement and calls <paramref name="onRow"/> per row (the buffer is reused) until it returns false.</summary>
    public Task ReadAsync(SqlCommandSpec spec, CriteriaContext context, Func<ReadOnlyMemory<TypedValue>, ValueTask<bool>> onRow,
        CancellationToken cancellationToken = default) => ReadAsync(spec, context, onRow, null, cancellationToken);

    /// <summary><see cref="ReadAsync(SqlCommandSpec, CriteriaContext, Func{ReadOnlyMemory{TypedValue}, ValueTask{bool}}, CancellationToken)"/>
    /// with extra settings (e.g. <c>max_execution_time</c>) on top of <see cref="QuerySettings"/>.</summary>
    public async Task ReadAsync(SqlCommandSpec spec, CriteriaContext context, Func<ReadOnlyMemory<TypedValue>, ValueTask<bool>> onRow,
        IReadOnlyDictionary<string, string>? settings, CancellationToken cancellationToken = default)
    {
        if (spec.Parameters.Count == 0 || spec.Parameters[0] is not { DataType: DataType.Guid } p || p.Value.IsNull
            || p.Value.AsGuid != context.TenantId)
            throw new InvalidOperationException("The statement is not bound to the request tenant.");

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var activity = KeelInstrumentation.StartStatement(Db, spec.Sql);
        var line = 0;
        try
        {
            await ReadCoreAsync(spec, context, onRow, settings, () => line++, cancellationToken);
        }
        catch (Exception ex)
        {
            KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, error: ex);
            throw;
        }
        KeelInstrumentation.EndStatement(activity, Db, spec.Sql, started, Math.Max(0, line - 2));
    }

    /// <summary><c>db.system</c> of ClickHouse spans and metrics.</summary>
    internal const string Db = "clickhouse";

    private async Task ReadCoreAsync(SqlCommandSpec spec, CriteriaContext context, Func<ReadOnlyMemory<TypedValue>, ValueTask<bool>> onRow,
        IReadOnlyDictionary<string, string>? extra, Func<int> nextLine, CancellationToken cancellationToken)
    {
        // The tenant also travels as the row-policy setting (ClickHouseTenantPolicy): a restricted user sees only this tenant.
        // Extra settings never replace the tenant setting: it is added last.
        IReadOnlyDictionary<string, string> merged = QuerySettings;
        if (extra is not null)
        {
            var all = new Dictionary<string, string>(QuerySettings, StringComparer.Ordinal);
            foreach (var (k, v) in extra) all[k] = v;
            merged = all;
        }
        var settings = ClickHouseTenantPolicy.With(merged, context.TenantId);
        using var response = await Client.QueryAsync(spec, settings, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var lines = new LineReader(stream);
        var row = new TypedValue[spec.Columns.Count];
        try
        {
            while (await lines.ReadLineAsync(cancellationToken) is { } bytes)
            {
                var line = nextLine() + 1;
                if (line <= 2) // names, types
                {
                    if (line == 1) CheckHeader(spec, bytes.Span);
                    continue;
                }
                ParseRow(bytes.Span, spec.Columns, row);
                if (!await onRow(row)) break;
            }
        }
        finally
        {
            lines.Dispose();
        }
    }

    private static void CheckHeader(SqlCommandSpec spec, ReadOnlySpan<byte> line)
    {
        var reader = new Utf8JsonReader(line);
        var count = 0;
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) throw Malformed(line);
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) count++;
        }
        catch (JsonException)
        {
            throw Malformed(line);
        }
        if (count != spec.Columns.Count)
            throw new ClickHouseException($"Expected {spec.Columns.Count} result columns, got {count}.");
    }

    private static void ParseRow(ReadOnlySpan<byte> line, IReadOnlyList<SqlColumn> columns, Span<TypedValue> row)
    {
        var reader = new Utf8JsonReader(line);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) throw Malformed(line);
            for (var i = 0; i < columns.Count; i++)
            {
                if (!reader.Read() || reader.TokenType == JsonTokenType.EndArray) throw Malformed(line);
                row[i] = ClickHouseValues.Read(ref reader, columns[i].DataType);
            }
            if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray) throw Malformed(line);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or OverflowException)
        {
            throw Malformed(line, ex);
        }
    }

    /// <summary>A malformed line is usually a server exception written mid-stream.</summary>
    private static ClickHouseException Malformed(ReadOnlySpan<byte> line, Exception? inner = null)
    {
        var text = Encoding.UTF8.GetString(line.Length > 2000 ? line[..2000] : line);
        return new ClickHouseException("Unexpected ClickHouse response: " + text, 0, inner);
    }

    /// <summary>Splits a response stream into LF-terminated lines (pooled buffer, no per-line allocations).</summary>
    private sealed class LineReader(Stream stream) : IDisposable
    {
        private byte[] _buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        private int _start;
        private int _end;
        private bool _eof;

        public async ValueTask<ReadOnlyMemory<byte>?> ReadLineAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                var newline = _buffer.AsSpan(_start, _end - _start).IndexOf((byte)'\n');
                if (newline >= 0)
                {
                    var line = new ReadOnlyMemory<byte>(_buffer, _start, newline);
                    _start += newline + 1;
                    return line;
                }
                if (_eof)
                {
                    if (_start == _end) return null;
                    var rest = new ReadOnlyMemory<byte>(_buffer, _start, _end - _start);
                    _start = _end;
                    return rest;
                }
                if (_start > 0)
                {
                    Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                    _end -= _start;
                    _start = 0;
                }
                if (_end == _buffer.Length)
                {
                    var bigger = ArrayPool<byte>.Shared.Rent(_buffer.Length * 2);
                    Buffer.BlockCopy(_buffer, 0, bigger, 0, _end);
                    ArrayPool<byte>.Shared.Return(_buffer);
                    _buffer = bigger;
                }
                var read = await stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken);
                if (read == 0) _eof = true;
                _end += read;
            }
        }

        public void Dispose() => ArrayPool<byte>.Shared.Return(_buffer);
    }
}

using System.Globalization;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;

namespace Keel.Runtime.Json;

/// <summary>
/// Writes <see cref="TypedValue"/>s as JSON (shared by every executor so PostgreSQL and ClickHouse responses are identical):
/// String→string, Int32/Int64/Enum→number, Decimal→number (invariant, scale kept), Double→number (non-finite→null),
/// Boolean→true/false, Guid→"D" string, DateTime→ISO-8601 UTC string ending in "Z", Date→"yyyy-MM-dd", Json→raw JSON.
/// </summary>
public static class TypedValueJson
{
    public static void Write(Utf8JsonWriter writer, in TypedValue value)
    {
        if (value.IsNull)
        {
            writer.WriteNullValue();
            return;
        }
        switch (value.Type)
        {
            case DataType.String: writer.WriteStringValue(value.AsString); break;
            case DataType.Int32 or DataType.Enum: writer.WriteNumberValue(value.AsInt32); break;
            case DataType.Int64: writer.WriteNumberValue(value.AsInt64); break;
            case DataType.Decimal: writer.WriteNumberValue(value.AsDecimal); break;
            case DataType.Double:
                var d = value.AsDouble;
                if (double.IsFinite(d)) writer.WriteNumberValue(d); else writer.WriteNullValue();
                break;
            case DataType.Boolean: writer.WriteBooleanValue(value.AsBoolean); break;
            case DataType.Guid: writer.WriteStringValue(value.AsGuid); break;
            case DataType.DateTime: writer.WriteStringValue(value.AsDateTime.UtcDateTime); break;
            case DataType.Date:
                Span<char> date = stackalloc char[16];
                value.AsDate.TryFormat(date, out var written, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                writer.WriteStringValue(date[..written]);
                break;
            case DataType.Json: writer.WriteRawValue(value.AsString); break;
            default: throw new InvalidOperationException($"Unsupported data type {value.Type}.");
        }
    }
}

/// <summary>
/// Streams a row query result as <c>{"rows":[{..},..],"next":"cursor"|null}</c> following the executor contract of
/// <see cref="SqlCommandSpec"/>: rows beyond <see cref="KeysetPage.Take"/> are not written, the cursor is created from the
/// last written row, and <see cref="SqlColumn.IsInternal"/> columns are never written.
/// Without a <see cref="SqlCommandSpec.Page"/> every row is written and <c>next</c> is null.
/// </summary>
public sealed class RowPageWriter
{
    private readonly SqlCommandSpec _spec;
    private readonly Utf8JsonWriter _writer;
    private readonly TypedValue[]? _lastKeys;
    private int _ties;
    private bool _hasMore;

    public RowPageWriter(SqlCommandSpec spec, Utf8JsonWriter writer, string arrayName = "rows")
    {
        _spec = spec;
        _writer = writer;
        if (spec.Page is { } page) _lastKeys = new TypedValue[page.CursorColumns.Count];
        writer.WriteStartObject();
        writer.WriteStartArray(arrayName);
    }

    public int Count { get; private set; }

    /// <summary>Writes one row (values in <see cref="SqlCommandSpec.Columns"/> order). Returns false when the row is the
    /// look-ahead row of a page (not written): stop reading.</summary>
    public bool Add(ReadOnlySpan<TypedValue> row)
    {
        if (_spec.Page is { } page && Count >= page.Take)
        {
            _hasMore = true;
            return false;
        }
        WriteObject(_writer, _spec.Columns, row, _spec.Calculated);
        if (_lastKeys is not null)
        {
            // Tie tracking (pages without a unique key): how many trailing rows share the last row's key values.
            var same = Count > 0;
            for (var i = 0; i < _lastKeys.Length; i++)
            {
                var value = row[_spec.Page!.CursorColumns[i]];
                if (same && !value.Equals(_lastKeys[i])) same = false;
                _lastKeys[i] = value;
            }
            _ties = same ? _ties + 1 : 1;
        }
        Count++;
        return true;
    }

    /// <summary>Closes the document and returns the next cursor (null on the last page).</summary>
    public string? Complete()
    {
        _writer.WriteEndArray();
        var next = _hasMore && Count > 0 ? _spec.Page!.CreateCursor(_lastKeys!, _ties) : null;
        if (next is null) _writer.WriteNull("next"); else _writer.WriteString("next", next);
        _writer.WriteEndObject();
        return next;
    }

    /// <summary>Writes <c>{name: value, ..}</c> for the non-internal columns.</summary>
    public static void WriteObject(Utf8JsonWriter writer, IReadOnlyList<SqlColumn> columns, ReadOnlySpan<TypedValue> row,
        Security.EntityPermissions? calculated = null)
    {
        writer.WriteStartObject();
        for (var i = 0; i < columns.Count; i++)
        {
            if (columns[i].IsInternal) continue;
            writer.WritePropertyName(columns[i].Name);
            TypedValueJson.Write(writer, row[i]);
        }
        if (calculated is not null)
        {
            var entity = calculated.Entity;
            var values = new TypedValue[entity.Members.Count];
            for (var i = 0; i < columns.Count; i++)
                if (columns[i] is { Kind: SqlColumnKind.Member, Member: { } m } && ReferenceEquals(m, entity.Members[m.Index])) values[m.Index] = row[i];
            Data.ObjectJson.WriteCalculated(writer, entity, calculated, values);
        }
        writer.WriteEndObject();
    }
}

/// <summary>
/// Streams a grouped result as <c>{"groups":[{"key":v,"count":n,"aggregates":{"Sum(Price)":x}}],"truncated":bool}</c>
/// (no "key" for totals). More than <see cref="SqlCompilerOptions.MaxGroups"/> groups set <c>truncated</c>.
/// </summary>
public sealed class GroupResultWriter
{
    private readonly SqlCommandSpec _spec;
    private readonly Utf8JsonWriter _writer;
    private bool _truncated;

    public GroupResultWriter(SqlCommandSpec spec, Utf8JsonWriter writer)
    {
        _spec = spec;
        _writer = writer;
        writer.WriteStartObject();
        writer.WriteStartArray("groups");
    }

    public int Count { get; private set; }

    /// <summary>Writes one group. Returns false (not written) once the group limit is exceeded: stop reading.</summary>
    public bool Add(ReadOnlySpan<TypedValue> row)
    {
        if (Count >= SqlCompilerOptions.MaxGroups)
        {
            _truncated = true;
            return false;
        }
        _writer.WriteStartObject();
        var aggregates = false;
        for (var i = 0; i < _spec.Columns.Count; i++)
        {
            var c = _spec.Columns[i];
            switch (c.Kind)
            {
                case SqlColumnKind.GroupKey:
                    _writer.WritePropertyName("key");
                    break;
                case SqlColumnKind.Count:
                    _writer.WritePropertyName("count");
                    break;
                default:
                    if (!aggregates)
                    {
                        _writer.WriteStartObject("aggregates");
                        aggregates = true;
                    }
                    _writer.WritePropertyName(c.Name);
                    break;
            }
            TypedValueJson.Write(_writer, row[i]);
        }
        if (!aggregates) _writer.WriteStartObject("aggregates"); // always present (aggregate columns come last)
        _writer.WriteEndObject();
        _writer.WriteEndObject();
        Count++;
        return true;
    }

    public bool Complete()
    {
        _writer.WriteEndArray();
        _writer.WriteBoolean("truncated", _truncated);
        _writer.WriteEndObject();
        return _truncated;
    }
}

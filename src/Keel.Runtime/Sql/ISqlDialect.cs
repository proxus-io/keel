using System.Text;
using Keel.Metadata;
using Keel.Query;

namespace Keel.Runtime.Sql;

/// <summary>SQL dialect: quoting, placeholders, pattern matching, type names and capability flags.</summary>
public interface ISqlDialect
{
    string Name { get; }
    /// <summary>INSERT/UPDATE ... RETURNING is supported.</summary>
    bool SupportsReturning { get; }
    /// <summary>Row-level UPDATE/DELETE statements are supported (false for ClickHouse: telemetry is append-only).</summary>
    bool SupportsMutations { get; }

    /// <summary>Quotes an identifier (identifiers are already validated by the generator; quoting also guards reserved words).</summary>
    string Quote(string identifier);
    /// <summary>Quoted <c>schema.table</c>.</summary>
    string Table(EntityDescriptor entity) => Quote(entity.Schema) + "." + Quote(entity.Table);
    /// <summary>Parameter name used by the executor (<c>p1</c>, <c>p2</c>, ...).</summary>
    string ParameterName(int ordinal) => "p" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>Placeholder text for the 1-based parameter <paramref name="ordinal"/>.</summary>
    string Placeholder(int ordinal, DataType type, MemberDescriptor? member, bool nullable);
    string Literal(bool value);
    /// <summary>
    /// Case-insensitive LIKE with backslash escapes (pattern already escaped by <see cref="SqlText.EscapeLike"/>). Both dialects
    /// implement <see cref="Text.KeelText"/>'s fold (simple lowercase mapping on both sides): PostgreSQL with <c>lower(x COLLATE
    /// "pg_c_utf8")</c>, ClickHouse with <see cref="ClickHouseDialect.Fold"/>.
    /// </summary>
    string ILike(string expression, string pattern);
    string CastToText(string expression);
    /// <summary>A text expression compared under the named collation (user-facing sort); dialects without per-expression collations
    /// return it unchanged (ClickHouse sorts telemetry text in byte order).</summary>
    string Collate(string expression, string collation) => expression;
    /// <summary>Storage type of a member column (used by DDL emitters and placeholders).</summary>
    string ColumnType(MemberDescriptor member);
    /// <summary>Result data type of an aggregate over <paramref name="input"/>.</summary>
    DataType AggregateType(AggregateFunction function, DataType input);
    /// <summary>Statement suffix for SELECTs (e.g. ClickHouse SETTINGS); empty when none.</summary>
    string SelectSuffix(bool hasJoins);
}

public static class SqlText
{
    /// <summary>Escapes <c>\</c>, <c>%</c> and <c>_</c> with a backslash for LIKE/ILIKE patterns (both dialects).</summary>
    public static string EscapeLike(string value)
    {
        if (value.AsSpan().IndexOfAny('\\', '%', '_') < 0) return value;
        var sb = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            if (c is '\\' or '%' or '_') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }
}

/// <summary>
/// PostgreSQL 18: double-quoted identifiers, positional <c>$n</c> parameters, RETURNING. Case-insensitive patterns compile to
/// <c>lower(x COLLATE "pg_c_utf8") LIKE lower($n COLLATE "pg_c_utf8")</c>: ILIKE under the columns' <c>"C"</c> collation would
/// fold ASCII only, and under a libc/ICU locale it would depend on the server's locale data.
/// </summary>
public sealed class PostgresDialect : ISqlDialect
{
    public static readonly PostgresDialect Instance = new();

    public string Name => "PostgreSQL";
    public bool SupportsReturning => true;
    public bool SupportsMutations => true;

    public string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public string Placeholder(int ordinal, DataType type, MemberDescriptor? member, bool nullable) =>
        "$" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string Literal(bool value) => value ? "TRUE" : "FALSE";
    public string ILike(string expression, string pattern) =>
        "lower(" + expression + " COLLATE \"" + Text.KeelText.FoldCollation + "\") LIKE lower(" + pattern + " COLLATE \""
        + Text.KeelText.FoldCollation + "\")";
    public string CastToText(string expression) => "CAST(" + expression + " AS text)";
    public string Collate(string expression, string collation) => "(" + expression + " COLLATE " + Quote(collation) + ")";

    public string ColumnType(MemberDescriptor member) => member.DataType switch
    {
        DataType.String => member.MaxLength is { } n ? $"varchar({n})" : "text",
        DataType.Int32 or DataType.Enum => "integer",
        DataType.Int64 => "bigint",
        DataType.Decimal => $"numeric({member.Precision ?? 18},{member.Scale ?? 4})",
        DataType.Double => "double precision",
        DataType.Boolean => "boolean",
        DataType.Guid => "uuid",
        DataType.DateTime => "timestamptz",
        DataType.Date => "date",
        DataType.Json => "jsonb",
        _ => throw new ArgumentOutOfRangeException(nameof(member)),
    };

    public DataType AggregateType(AggregateFunction function, DataType input) => function switch
    {
        AggregateFunction.Count => DataType.Int64,
        AggregateFunction.Sum => input switch
        {
            DataType.Int32 => DataType.Int64,
            DataType.Int64 or DataType.Decimal => DataType.Decimal,
            _ => DataType.Double,
        },
        AggregateFunction.Avg => input == DataType.Double ? DataType.Double : DataType.Decimal,
        _ => input,
    };

    public string SelectSuffix(bool hasJoins) => "";
}

/// <summary>
/// ClickHouse 26.x: backtick identifiers, typed <c>{pN:Type}</c> parameters, Keel's text fold, no RETURNING, no row mutations.
/// Queries with joins run with <c>join_use_nulls = 1</c> so unmatched/unreadable references project NULL.
/// </summary>
public sealed class ClickHouseDialect : ISqlDialect
{
    public static readonly ClickHouseDialect Instance = new();

    public string Name => "ClickHouse";
    public bool SupportsReturning => false;
    public bool SupportsMutations => false;

    public string Quote(string identifier) =>
        "`" + identifier.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("`", "\\`", StringComparison.Ordinal) + "`";

    public string Placeholder(int ordinal, DataType type, MemberDescriptor? member, bool nullable)
    {
        var t = ScalarType(type, member);
        return "{p" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + (nullable ? $"Nullable({t})" : t) + "}";
    }

    public string Literal(bool value) => value ? "true" : "false";
    public string ILike(string expression, string pattern) => Fold(expression) + " LIKE " + Fold(pattern);

    /// <summary>
    /// <see cref="Text.KeelText.Fold(string)"/> in ClickHouse SQL. <c>lowerUTF8</c> applies ICU's full lowercase mapping, which differs
    /// from the simple mapping in exactly two places: <c>İ</c> (U+0130) becomes <c>i</c> + U+0307 and a word-final <c>Σ</c> becomes
    /// <c>ς</c>; both are replaced first (<c>İ</c> → <c>i</c>, <c>Σ</c> → <c>σ</c>). An exhaustive test compares every code point.
    /// </summary>
    public static string Fold(string expression) => "lowerUTF8(replaceAll(replaceAll(" + expression + ", 'İ', 'i'), 'Σ', 'σ'))";
    public string CastToText(string expression) => "toString(" + expression + ")";

    public string ColumnType(MemberDescriptor member)
    {
        var t = ScalarType(member.DataType, member);
        if (member.IsNullable) t = $"Nullable({t})";
        return member.LowCardinality && member.DataType == DataType.String ? $"LowCardinality({t})" : t;
    }

    private static string ScalarType(DataType type, MemberDescriptor? member) => type switch
    {
        DataType.String => "String",
        DataType.Int32 or DataType.Enum => "Int32",
        DataType.Int64 => "Int64",
        DataType.Decimal => $"Decimal({member?.Precision ?? 18}, {member?.Scale ?? 4})",
        DataType.Double => "Float64",
        DataType.Boolean => "Bool",
        DataType.Guid => "UUID",
        DataType.DateTime => "DateTime64(3, 'UTC')",
        DataType.Date => "Date32",
        DataType.Json => "String",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public DataType AggregateType(AggregateFunction function, DataType input) => function switch
    {
        AggregateFunction.Count => DataType.Int64,
        AggregateFunction.Sum => input is DataType.Int32 or DataType.Int64 ? DataType.Int64 : input,
        AggregateFunction.Avg => DataType.Double,
        _ => input,
    };

    public string SelectSuffix(bool hasJoins) => hasJoins ? " SETTINGS join_use_nulls = 1" : "";
}
